using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace LGLauncher.Components;

public sealed class MediaFileField : StackPanel
{
    private readonly string _defaultLabel;
    private readonly bool _hasCustomFile;
    private readonly string _customLabel;
    private readonly TextBlock _status;
    private readonly Button _reset;
    private string? _selectedLabel;

    public MediaFileField(string label, string defaultLabel, bool hasCustomFile, string? fileName, string? advice,
        Func<Task<string?>> browse, Func<MediaFileField, Task>? browseOnline = null, string onlineAction = "Browse SteamGridDB")
    {
        FileLabel = label;
        _defaultLabel = defaultLabel;
        _hasCustomFile = hasCustomFile;
        _customLabel = String.IsNullOrWhiteSpace(fileName) ? "Custom file" : fileName;
        Spacing = 5;
        var heading = new WrapPanel { ItemSpacing = 8, LineSpacing = 3 };
        heading.Children.Add(new TextBlock { Text = label, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (advice != null)
            heading.Children.Add(new TextBlock
            {
                Text = advice, Classes = { "lg-muted" }, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
            });
        Children.Add(heading);
        _status = new TextBlock
        {
            Classes = { "lg-muted" }, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var choose = new Button { Classes = { "lg" }, Content = browseOnline == null ? "Browse…" : "Choose local file" };
        _reset = new Button { Classes = { "lg", "quiet" }, Content = "Clear" };
        AutomationProperties.SetName(choose, "Browse for " + label.ToLowerInvariant());
        AutomationProperties.SetName(_reset, "Clear " + label.ToLowerInvariant());
        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 4 };
        actions.Children.Add(choose);
        if (browseOnline != null)
        {
            var online = new Button { Classes = { "lg" }, Content = onlineAction };
            AutomationProperties.SetName(online, onlineAction + " for " + label.ToLowerInvariant());
            actions.Children.Add(online);
            online.Click += async (_, _) => await browseOnline(this);
        }
        actions.Children.Add(_reset);
        if (browseOnline == null)
        {
            var row = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), ColumnSpacing = 8, Children = { _status, actions }
            };
            Grid.SetColumn(actions, 1);
            Children.Add(row);
        }
        else
        {
            Children.Add(_status);
            Children.Add(actions);
        }
        choose.Click += async (_, _) =>
        {
            choose.IsEnabled = false;
            try
            {
                if (await browse() is not { } path) return;
                SelectFile(path);
            }
            finally { choose.IsEnabled = true; }
        };
        _reset.Click += (_, _) =>
        {
            SelectedPath = null;
            ResetRequested = _hasCustomFile;
            if (_reset.IsFocused) choose.Focus();
            UpdateStatus();
        };
        UpdateStatus();
    }

    public string FileLabel { get; }
    public string? SelectedPath { get; private set; }
    public bool ResetRequested { get; private set; }

    public void SelectFile(string path, string? displayName = null)
    {
        SelectedPath = path;
        _selectedLabel = displayName;
        ResetRequested = false;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        _status.Text = SelectedPath != null ? _selectedLabel ?? Path.GetFileName(SelectedPath) :
            _hasCustomFile && !ResetRequested ? _customLabel : _defaultLabel;
        ToolTip.SetTip(_status, _status.Text);
        _reset.IsEnabled = SelectedPath != null || _hasCustomFile && !ResetRequested;
    }
}
