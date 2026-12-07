using Avalonia.Controls;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private sealed class ExecutableReferences
    {
        internal List<Game> Games { get; } = [];
        internal List<ModInstallationRecord> Installations { get; } = [];
    }

    private bool _missingExecutableCheckPending;
    private bool _checkingMissingExecutables;

    private async Task RemoveGameFromLibrary(Game game)
    {
        if (!CanRemoveLibraryEntries() || _playing.Contains(game.Id))
        {
            Status("Wait for the game or file operation to finish.");
            return;
        }
        var path = game.Path;
        var archive = game.Archive;
        var fileKept = archive == null
            ? "This also removes any matching managed-installation entry. Game and mod files stay on disk."
            : "Its archive will stay on disk.";
        if (!await Confirm("Remove game", $"Remove “{game.Title}” from your library? {fileKept}", "Remove game", destructive: true)) return;
        if (!CanRemoveLibraryEntries() || _playing.Contains(game.Id) || !_library.Games.Contains(game) ||
            game.Path != path || game.Archive != archive) return;

        try
        {
            var executable = ExecutablePath(path);
            var installations = archive == null && executable != null && !_library.Games.Any(other =>
                other != game && String.Equals(executable, ExecutablePath(other.Path), StringComparison.OrdinalIgnoreCase))
                ? ManagedExecutableReferences().Where(item => String.Equals(item.Path, executable, StringComparison.OrdinalIgnoreCase))
                    .Select(item => item.Record).ToArray()
                : [];
            if (RemoveLibraryEntries([game], installations, returnHome: true)) Status("Game removed.");
        }
        catch (Exception error) when (ModTransactions.ModFailure(error))
        {
            Status("Game could not be removed. " + error.Message);
        }
    }

    private bool CanRemoveLibraryEntries() => !_closed && !_allowClose && !_archiveOperation && !_archiveRecoveryPending &&
        !_modFileOperation && !_updateHandoff;

    private bool CanReviewMissingExecutables() => CanRemoveLibraryEntries() && IsVisible && WindowState != WindowState.Minimized &&
        !DialogHost.HasModal;

    private void TryReviewMissingExecutables()
    {
        if (!_missingExecutableCheckPending || _checkingMissingExecutables || !CanReviewMissingExecutables()) return;
        _ = ReviewMissingExecutables();
    }

    private async Task ReviewMissingExecutables()
    {
        _missingExecutableCheckPending = false;
        _checkingMissingExecutables = true;
        try
        {
            var references = ReadExecutableReferences();
            var token = _background.Token;
            var absentPaths = await Task.Run(() => references.Keys.Where(IsExecutableMissing).ToArray(), token);
            if (!CanReviewMissingExecutables())
            {
                _missingExecutableCheckPending = !_closed;
                return;
            }
            var missingPaths = absentPaths.Where(path => !_modTransactions.HasPending(path))
                .OrderBy(path => references[path].Games.FirstOrDefault()?.Title ?? Path.GetFileName(path), StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
            if (missingPaths.Length == 0) return;

            var dialog = new ModalDialog("Missing game executables", 620);
            dialog.Body.Children.Add(Label("Loosey Launcher could not find the executables below. Remove their listed entries?", muted: true));
            foreach (var path in missingPaths)
            {
                var entry = references[path];
                var names = entry.Games.Select(game => game.Title).Where(name => !String.IsNullOrWhiteSpace(name)).ToArray();
                var title = names.Length == 0 ? Path.GetFileName(path) : String.Join(" · ", names);
                if (entry.Installations.Count > 0) title += " · Managed installation";
                var row = new StackPanel { Spacing = 3 };
                row.Children.Add(Label(title));
                row.Children.Add(Label(path, muted: true));
                dialog.Body.Children.Add(row);
            }
            var remove = DialogActions(dialog, "Remove entries", () => dialog.Close(true), defaultAction: false);
            remove.Classes.Remove("primary");
            remove.Classes.Add("destructive");
            if (!await ShowModal(dialog) || !CanRemoveLibraryEntries()) return;

            // Intersect with the prompt snapshot so entries added or edited while it was open stay in place.
            var current = ReadExecutableReferences();
            var games = new List<Game>();
            var installations = new List<ModInstallationRecord>();
            foreach (var path in missingPaths)
            {
                if (!current.TryGetValue(path, out var entry) || !IsExecutableMissing(path) || _modTransactions.HasPending(path)) continue;
                var shown = references[path];
                var eligible = entry.Games.Where(game => shown.Games.Contains(game) && !_playing.Contains(game.Id)).ToArray();
                games.AddRange(eligible);
                if (_library.Games.Any(game => !eligible.Contains(game) &&
                    String.Equals(ExecutablePath(game.Path), path, StringComparison.OrdinalIgnoreCase))) continue;
                installations.AddRange(entry.Installations.Where(record =>
                    shown.Installations.Any(previous => previous.Id == record.Id && previous.Target == record.Target)));
            }
            if (games.Count + installations.Count > 0 && RemoveLibraryEntries(games, installations, returnHome: false))
                Status("Missing executable entries removed.");
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception error) when (ModTransactions.ModFailure(error))
        {
            if (!_closed) Status("Could not review missing executable entries. " + error.Message);
        }
        finally
        {
            _checkingMissingExecutables = false;
            if (!_closed) TryAutomaticUpdate();
        }
    }

    private Dictionary<string, ExecutableReferences> ReadExecutableReferences()
    {
        var references = new Dictionary<string, ExecutableReferences>(StringComparer.OrdinalIgnoreCase);
        var setupPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in _library.Games)
        {
            if (game.Archive != null || ExecutablePath(game.Path) is not { } path) continue;
            if (game.SetupTransferId != null) setupPaths.Add(path);
            else Entry(path).Games.Add(game);
        }
        foreach (var (path, record) in ManagedExecutableReferences())
        {
            if (!setupPaths.Contains(path)) Entry(path).Installations.Add(record);
        }
        return references;

        ExecutableReferences Entry(string path)
        {
            if (!references.TryGetValue(path, out var entry)) references.Add(path, entry = new());
            return entry;
        }
    }

    private IEnumerable<(string Path, ModInstallationRecord Record)> ManagedExecutableReferences()
    {
        var archived = _library.Games.Where(game => game.Archive != null).ToArray();
        var archiveIds = archived.Select(game => game.Archive.ModInstallationId).OfType<Guid>().ToHashSet();
        var archivePaths = archived.Select(game => ExecutablePath(game.Path)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var record in _modTransactions.FindInstallations())
        {
            if (archiveIds.Contains(record.Id) || record.Target == null) continue;
            string? path;
            try { path = ExecutablePath(record.Target.ExePath); }
            catch (Exception error) when (ModTransactions.ModFailure(error)) { continue; }
            if (path != null && !archivePaths.Contains(path)) yield return (path, record);
        }
    }

    private static string? ExecutablePath(string? path)
    {
        if (String.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        try { return Path.GetFullPath(path); }
        catch (Exception error) when (ModTransactions.ModFailure(error)) { return null; }
    }

    private static bool IsExecutableMissing(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.Directory) != 0; }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return Directory.Exists(Path.GetPathRoot(path)); }
        catch (Exception error) when (ModTransactions.ModFailure(error)) { return false; }
    }

    private bool RemoveLibraryEntries(IReadOnlyCollection<Game> games, IReadOnlyCollection<ModInstallationRecord> installations, bool returnHome)
    {
        if (!_modTransactions.ForgetInstallations(installations, SaveRemovals)) return false;

        foreach (var game in games)
        {
            _pendingMatches.Remove(game);
            _entries.Remove(game);
        }
        foreach (var record in installations)
        {
            _modInspections.Remove(record.Id);
            _modInspectionTasks.Remove(record.Id);
        }
        RefreshManagedGameStatus();
        if (returnHome || _game is { } selected && games.Contains(selected)) Navigate(Page.Home);
        else Render();
        if (games.Count > 0) Scan();
        return true;

        bool SaveRemovals()
        {
            if (games.Count == 0) return true;
            var previousGames = _library.Games.ToArray();
            var ignoredCount = _library.IgnoredPaths.Count;
            foreach (var game in games)
            {
                _library.Games.Remove(game);
                if (!String.IsNullOrWhiteSpace(game.Path) && !_library.IgnoredPaths.Contains(game.Path, StringComparer.OrdinalIgnoreCase))
                    _library.IgnoredPaths.Add(game.Path);
            }
            var saved = false;
            try
            {
                saved = Save();
                return saved;
            }
            finally
            {
                if (!saved)
                {
                    _library.Games.Clear();
                    _library.Games.AddRange(previousGames);
                    _library.IgnoredPaths.RemoveRange(ignoredCount, _library.IgnoredPaths.Count - ignoredCount);
                }
            }
        }
    }
}
