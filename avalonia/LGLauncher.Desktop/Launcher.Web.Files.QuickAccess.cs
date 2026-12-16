using System.ComponentModel;
using System.Security;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private const string WebQuickAccessFileName = "quick-access.json";
    private static readonly StringComparer WebQuickAccessPathComparer = StringComparer.OrdinalIgnoreCase;

    private string[]? _webQuickAccessPaths;
    private readonly List<WebQuickAccessView> _webQuickAccessViews = [];

    private sealed record WebQuickAccessView(StackPanel Rows, WebFileActions Actions, bool IncludeDrives);

    private Border BuildWebQuickAccess(WebFileActions actions, bool includeDrives, out WebQuickAccessView quickAccess)
    {
        try
        {
            _webQuickAccessPaths = ReadWebQuickAccessPaths();
        }
        catch (Exception error) when (IsWebQuickAccessFailure(error))
        {
            Status($"Could not load Quick Access. {error.Message}");
        }

        var heading = WebTableCell("Quick Access");
        heading.Classes.Add("sidebar-heading");
        heading.Margin = new Thickness(4, 0, 4, 0);
        var rows = new StackPanel { Spacing = 2 };
        quickAccess = new WebQuickAccessView(rows, actions, includeDrives);
        _webQuickAccessViews.Add(quickAccess);
        RefreshWebQuickAccessRows(quickAccess);
        var shortcuts = new ScrollViewer
        {
            Content = rows,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(shortcuts, 1);
        var content = new Grid
        {
            RowDefinitions = new RowDefinitions("24,*"),
            Margin = new Thickness(6, 4),
            Children = { heading, shortcuts }
        };
        var panel = WebChromePanel(content, "LG.Surface", new Thickness(0, 0, 1, 0));
        panel.Name = "WebFilesQuickAccess";
        return panel;
    }

    private void ApplyWebDownloadDirectory(string previous)
    {
        if (WebQuickAccessPathComparer.Equals(previous, WebDownloadDirectory)) return;

        RefreshWebQuickAccessRows();
        if (WebQuickAccessPathComparer.Equals(previous, _webFilesRequestedLocation ?? _webFilesLocation))
        {
            SetWebFileLocation(null);
        }
    }

    private void RefreshWebQuickAccessRows()
    {
        foreach (var view in _webQuickAccessViews) RefreshWebQuickAccessRows(view);
    }

    private void RefreshWebQuickAccessRows(WebQuickAccessView view)
    {
        var rows = view.Rows;
        rows.Children.Clear();
        var downloads = WebDownloadDirectory;
        rows.Children.Add(WebQuickAccessButton(downloads, "Downloads", Navigate, isDefault: true, editable: false));
        foreach (var path in _webQuickAccessPaths ?? [])
        {
            if (WebQuickAccessPathComparer.Equals(path, downloads)) continue;
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            rows.Children.Add(WebQuickAccessButton(path, String.IsNullOrEmpty(name) ? path : name, Navigate, isDefault: false, editable: true));
        }

        if (view.IncludeDrives)
        {
            foreach (var library in _library.Libraries)
            {
                if (rows.Children.OfType<Button>().Any(button => WebQuickAccessPathComparer.Equals(button.Tag as string, library.Path)))
                    continue;
                var name = library.Nickname ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(library.Path));
                var shortcut = WebQuickAccessButton(library.Path, string.IsNullOrEmpty(name) ? library.Path : name,
                    Navigate, isDefault: false, editable: false);
                shortcut.Name = "LibraryDirectoryShortcut";
                rows.Children.Add(shortcut);
            }
            foreach (var drive in DriveInfo.GetDrives())
            {
                rows.Children.Add(WebQuickAccessButton(drive.Name, drive.Name, Navigate, isDefault: false, editable: false));
            }
        }
        UpdateWebQuickAccessSelection(view);

        void Navigate(string path) => view.Actions.Navigate(path, 1);
    }

    private Button WebQuickAccessButton(string path, string label, Action<string> navigate, bool isDefault, bool editable)
    {
        var button = ActionButton(label, () => navigate(path), "quiet");
        button.Name = isDefault ? "WebFilesQuickAccessDownloads" : "WebFilesQuickAccessPin";
        button.Tag = path;
        button.Classes.Add("nav");
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new Thickness(3, 0);
        button.MinHeight = 32;
        var content = WebTableName(Symbol(isDefault ? "LG.Icon.Download" : "LG.Icon.FolderOpen", 16), WebTableCell(label, muted: false));
        content.ColumnSpacing = 4;
        button.Content = content;
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, path);
        if (editable && !isDefault)
        {
            var menu = LauncherMenus.Create();
            menu.AddAction("Remove from Quick Access", () => RemoveWebQuickAccessPath(path), "LG.Icon.Close");
            button.ContextMenu = menu;
        }
        return button;
    }

    private static void UpdateWebQuickAccessSelection(WebQuickAccessView view)
    {
        var folder = view.Actions.Directory();
        foreach (var button in view.Rows.Children.OfType<Button>())
        {
            button.Classes.Set("selected", WebQuickAccessPathComparer.Equals(button.Tag as string, folder));
        }
    }

    private void AddWebFolderQuickAccessAction(ContextMenu menu, string path)
    {
        var add = menu.AddAction("Add to Quick Access", () => _ = AddWebQuickAccessPath(path), "LG.Icon.Plus");
        menu.Opening += (_, _) =>
        {
            add.IsEnabled = !WebTransfers.IsIncompletePath(path) &&
                !WebQuickAccessPathComparer.Equals(path, WebDownloadDirectory) &&
                !(_webQuickAccessPaths ?? []).Contains(path, WebQuickAccessPathComparer);
        };
    }

    private async Task AddWebQuickAccessPath(string path)
    {
        var downloads = WebDownloadDirectory;
        try
        {
            var folder = await Task.Run(() =>
            {
                var resolved = ResolveWebFilePath(path, downloads);
                if (!File.GetAttributes(resolved).HasFlag(FileAttributes.Directory))
                {
                    throw new DirectoryNotFoundException("Choose an available folder.");
                }
                var defaultFolder = Directory.Exists(downloads) ? ResolveWebFilePath(downloads, downloads) : downloads;
                return WebQuickAccessPathComparer.Equals(resolved, defaultFolder) ? null : resolved;
            });
            if (_closed || folder == null || WebQuickAccessPathComparer.Equals(folder, WebDownloadDirectory)) return;

            var pins = _webQuickAccessPaths ?? ReadWebQuickAccessPaths();
            if (pins.Contains(folder, WebQuickAccessPathComparer)) return;
            SaveWebQuickAccessPaths([.. pins, folder]);
        }
        catch (Exception error) when (IsWebQuickAccessFailure(error))
        {
            if (!_closed) await Notice("Could not add to Quick Access", error is WebFileInProgressException
                ? "This download is still in progress."
                : error.Message);
        }
    }

    private void RemoveWebQuickAccessPath(string path)
    {
        try
        {
            if (_webQuickAccessPaths is not { } pins) return;
            SaveWebQuickAccessPaths(pins.Where(pin => !WebQuickAccessPathComparer.Equals(pin, path)).ToArray());
        }
        catch (Exception error) when (IsWebQuickAccessFailure(error))
        {
            _ = Notice("Could not remove from Quick Access", error.Message);
        }
    }

    private string[] ReadWebQuickAccessPaths()
    {
        try
        {
            var json = File.ReadAllText(Path.Combine(WebDataDirectory, WebQuickAccessFileName));
            return (JsonSerializer.Deserialize<string?[]>(json) ?? [])
                .OfType<string>()
                .Where(path => Path.IsPathFullyQualified(path) && !IsWebFileStagingPath(path) &&
                    !WebTransfers.IsIncompletePath(path))
                .Distinct(WebQuickAccessPathComparer)
                .ToArray();
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    private void SaveWebQuickAccessPaths(string[] pins)
    {
        Directory.CreateDirectory(WebDataDirectory);
        var destination = Path.Combine(WebDataDirectory, WebQuickAccessFileName);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(pins));
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }

        _webQuickAccessPaths = pins;
        RefreshWebQuickAccessRows();
    }

    private static bool IsWebQuickAccessFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or
            JsonException or Win32Exception or SecurityException;
}
