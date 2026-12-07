using System.IO.Enumeration;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private readonly List<Action<int>> _localPickerHistory = [];

    private Task<string?> PickWebDownloadFolder(bool torrent = false)
    {
        var profile = torrent ? LoadQbittorrentProfile() : null;
        var mapped = profile is { Enabled: true } ? profile.DefaultServer?.WindowsRoot : null;
        var start = String.IsNullOrEmpty(mapped) ? WebDownloadDirectory : mapped;
        return PickLocalPath("Choose download folder", start, fileType: null, downloadFolder: true);
    }

    private Task<string?> PickLocalPath(string accessibleName, string? directory, FilePickerFileType? fileType = null) =>
        PickLocalPath(accessibleName, directory, fileType, downloadFolder: false);

    private async Task<string?> PickLocalPath(string accessibleName, string? directory, FilePickerFileType? fileType, bool downloadFolder)
    {
        if (_closed) return null;

        var stagingRoot = WebDownloadDirectory;
        var fallback = downloadFolder ? DefaultWebDownloadDirectory : LocalPickerFallbackDirectory();
        var start = !String.IsNullOrEmpty(directory) && Path.IsPathFullyQualified(directory) ? directory : fallback;
        var folderMode = fileType == null;
        var history = new List<string>();
        var historyIndex = -1;
        string? folder = null;
        string? result = null;
        CancellationTokenSource? loading = null;
        var open = true;
        var accepting = false;
        var fieldName = folderMode ? "Selected folder" : "Selected file";
        var selectedPath = ModalTextField(null, fieldName);
        selectedPath.Name = downloadFolder ? "WebDownloadFolderPath" : "LocalPickerPath";
        selectedPath.IsReadOnly = true;
        selectedPath.PlaceholderText = fieldName;
        selectedPath.UseTextEditingMenu();

        // The view's callbacks are used after its controls and dialog have been constructed.
        WebFilesView view = null!;
        ModalDialog dialog = null!;
        Button choose = null!;
        var actions = new WebFileActions(() => folder, () => stagingRoot, IsActive,
            (location, direction) => _ = BrowseAsync(location, direction: direction),
            (files, location, selected) => _ = BrowseAsync(location, selected, rememberLocation: false),
            () => historyIndex > 0, () => MoveHistory(-1))
        {
            OperationChanged = UpdateSelection
        };
        view = CreateWebFilesView(actions, picking: true, chooseFile: folderMode ? null : ChooseFile, selectionChanged: UpdateSelection);

        var footer = new Border
        {
            Name = downloadFolder ? "WebDownloadFolderFooter" : "LocalPickerFooter",
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        footer.Bind(Border.BackgroundProperty, this.GetResourceObservable("LG.Sidebar"));
        footer.Bind(Border.BorderBrushProperty, this.GetResourceObservable("LG.Line"));
        var scale = EffectiveInterfaceScale;
        dialog = new ModalDialog("", Math.Max(1, Math.Min(850, ClientSize.Width / scale - 52)),
            footerLeading: selectedPath, content: view.Surface, footerPanel: footer)
        {
            Height = Math.Max(1, Math.Min(540, ClientSize.Height / scale - 52))
        };
        AutomationProperties.SetName(dialog, accessibleName);
        selectedPath.Margin = new Thickness(14, 10, 8, 10);
        dialog.Footer.Margin = new Thickness(0, 10, 14, 10);
        choose = DialogActions(dialog, folderMode ? "Use this folder" : "Use this file", () => _ = AcceptAsync(), defaultAction: false);
        choose.IsEnabled = false;

        _localPickerHistory.Add(MoveHistory);
        dialog.Closed += (_, _) =>
        {
            open = false;
            loading?.Cancel();
            CancelMotion(view.Listing);
            _webQuickAccessViews.Remove(view.QuickAccess);
            _localPickerHistory.Remove(MoveHistory);
        };

        var accepted = ShowModal(dialog);
        _ = BrowseAsync(start, initial: true);
        return await accepted ? result : null;

        bool IsActive() => !_closed && open && dialog.IsEnabled;

        bool CanAccept() => IsActive() && !view.Actions.OperationPending;

        void MoveHistory(int direction)
        {
            var index = historyIndex + direction;
            if (!IsActive() || index < 0 || index >= history.Count) return;

            historyIndex = index;
            _ = BrowseAsync(history[index], rememberLocation: false, direction: direction);
        }

        string? Selection()
        {
            if (!view.Actions.Readable || view.Actions.Loading) return null;
            if (folderMode) return folder;
            return view.Entries.SelectedItem is WebFileEntry { IsFolder: false } entry &&
                MatchesLocalPickerType(entry.Name, fileType) && !IsWebDownloadIncomplete(entry.FullPath) ? entry.FullPath : null;
        }

        void UpdateSelection()
        {
            if (!open) return;

            var selection = Selection();
            choose.IsEnabled = CanAccept() && !accepting && selection != null;
            selectedPath.Text = selection ?? "";
            selectedPath.CaretIndex = selection?.Length ?? 0;
            ToolTip.SetTip(selectedPath, selection);
        }

        void ChooseFile(WebFileEntry entry)
        {
            view.Entries.SelectedItem = entry;
            _ = AcceptAsync();
        }

        async Task AcceptAsync()
        {
            if (!CanAccept() || accepting || Selection() is not { } selected) return;

            accepting = true;
            UpdateSelection();
            var downloads = stagingRoot;
            try
            {
                var resolved = await Task.Run(() =>
                {
                    if (!folderMode && IsWebDownloadIncomplete(selected)) throw new WebFileInProgressException();
                    var path = ResolveWebFilePath(selected, downloads);
                    var isFolder = File.GetAttributes(path).HasFlag(FileAttributes.Directory);
                    if (isFolder != folderMode)
                    {
                        throw new IOException(folderMode ? "Choose an available folder." : "Choose an available file.");
                    }
                    if (!folderMode)
                    {
                        if (IsWebDownloadIncomplete(path)) throw new WebFileInProgressException();
                        if (!MatchesLocalPickerType(Path.GetFileName(path), fileType))
                        {
                            throw new IOException($"Choose a file of type {fileType!.Name}.");
                        }
                    }
                    return path;
                });
                if (!CanAccept() || !WebQuickAccessPathComparer.Equals(Selection(), selected)) return;
                result = resolved;
                dialog.Close(true);
            }
            catch (Exception error) when (IsWebQuickAccessFailure(error))
            {
                if (IsActive() && WebQuickAccessPathComparer.Equals(Selection(), selected))
                {
                    view.Message.Text = error is WebFileInProgressException ? "This download is still in progress." : error.Message;
                    view.Message.IsVisible = true;
                }
            }
            finally
            {
                accepting = false;
                if (open) UpdateSelection();
            }
        }

        async Task BrowseAsync(string location, string? selected = null, bool initial = false, bool rememberLocation = true,
            int direction = 0)
        {
            loading?.Cancel();
            using var request = new CancellationTokenSource();
            loading = request;
            BeginWebFileListing(view, location);
            UpdateSelection();
            var relativeTo = folder ?? fallback;
            var downloads = stagingRoot;
            try
            {
                var (listing, resolvedStagingRoot) = await Task.Run(() =>
                {
                    if (initial && downloadFolder) return StartWebFolderPicker(location, fallback, request.Token);

                    var current = ListWebFiles(location, relativeTo, downloads, selected, request.Token, requireFolder: folderMode || initial);
                    if (initial && !current.Readable && !WebQuickAccessPathComparer.Equals(location, fallback))
                    {
                        current = ListWebFiles(fallback, fallback, downloads, null, request.Token, requireFolder: true);
                    }
                    return (current, downloads);
                }, request.Token);
                if (_closed || request.IsCancellationRequested) return;

                stagingRoot = resolvedStagingRoot;
                var changedFolder = folder != null && listing.Readable && !WebQuickAccessPathComparer.Equals(folder, listing.Folder);
                if (listing.Readable && listing.Folder is { } currentFolder)
                {
                    folder = currentFolder;
                    if (rememberLocation && (historyIndex < 0 || !WebQuickAccessPathComparer.Equals(history[historyIndex], folder)))
                    {
                        history.RemoveRange(historyIndex + 1, history.Count - historyIndex - 1);
                        history.Add(folder);
                        if (history.Count > MaximumHistoryEntries) history.RemoveAt(0);
                        historyIndex = history.Count - 1;
                    }
                }

                if (fileType != null)
                {
                    var entries = listing.Entries.Where(entry => entry.IsFolder || MatchesLocalPickerType(entry.Name, fileType)).ToArray();
                    var message = listing.Message;
                    if (selected == null && listing.SelectedFile is { } entered &&
                        (!MatchesLocalPickerType(Path.GetFileName(TrimWebFilePathInput(location)), fileType) ||
                        !MatchesLocalPickerType(Path.GetFileName(entered), fileType)))
                    {
                        listing = listing with { SelectedFile = null };
                        message = $"Choose a file of type {fileType.Name}.";
                    }
                    else if (entries.Length == 0 && listing.Entries.Length != 0)
                    {
                        message = $"No files of type {fileType.Name} in this folder.";
                    }
                    listing = listing with { Entries = entries, Message = message };
                }
                ShowWebFileListing(view, listing, location, selectEntry: true, direction: changedFolder ? direction : 0);
                if (!folderMode && selected == null && view.Path.IsFocused &&
                    view.Entries.SelectedItem is WebFileEntry { IsFolder: false })
                {
                    view.Entries.Focus();
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
            }
            finally
            {
                if (ReferenceEquals(loading, request))
                {
                    loading = null;
                    view.Actions.Loading = false;
                    view.NewDirectory.IsEnabled = view.Actions.CanModifyFolder;
                    if (open) UpdateSelection();
                }
            }
        }
    }

    private static bool MatchesLocalPickerType(string name, FilePickerFileType? fileType) =>
        fileType?.Patterns is not { Count: > 0 } patterns ||
        patterns.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: OperatingSystem.IsWindows()));

    private static string LocalPickerFallbackDirectory()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (Directory.Exists(documents)) return documents;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Directory.Exists(profile) ? profile : AppContext.BaseDirectory;
    }

    private static (WebFileListing Listing, string StagingRoot) StartWebFolderPicker(string downloads, string defaultDownloads,
        CancellationToken cancellation)
    {
        if (!WebQuickAccessPathComparer.Equals(downloads, defaultDownloads))
        {
            var current = ListWebFiles(downloads, downloads, downloads, null, cancellation, requireFolder: true);
            if (current.Readable) return (current, downloads);
        }

        cancellation.ThrowIfCancellationRequested();
        try
        {
            Directory.CreateDirectory(defaultDownloads);
        }
        catch (Exception error) when (IsWebQuickAccessFailure(error))
        {
            // The normal folder read reports the access or availability problem in the picker.
        }
        return (ListWebFiles(defaultDownloads, defaultDownloads, defaultDownloads, null, cancellation, requireFolder: true),
            defaultDownloads);
    }
}
