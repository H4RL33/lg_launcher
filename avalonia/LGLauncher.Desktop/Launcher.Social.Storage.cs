using Avalonia.Automation;
using Avalonia.Controls;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private (Control View, Action Refresh) BuildAccountStorage(SocialAccountsClient client, SocialSession session,
        CancellationToken token, bool compact = false)
    {
        var prefix = compact ? "Account storage · " : "";
        var usage = Label(prefix + "1 GB total · Checking usage…", muted: true);
        AutomationProperties.SetLiveSetting(usage, AutomationLiveSetting.Polite);
        var bar = new ProgressBar
        {
            Classes = { "lg-progress" },
            Maximum = SocialAccountsClient.AccountStorageLimitBytes,
            IsVisible = false
        };
        AutomationProperties.SetName(bar, "Account storage usage");
        var panel = new StackPanel { Spacing = 6, Children = { usage, bar } };
        Control storageView = compact ? panel : Section("Account storage", panel);
        var revision = 0;
        storageView.Loaded += (_, _) => Refresh();
        return (storageView, Refresh);

        void Refresh() => _ = RefreshUsage(++revision);

        async Task RefreshUsage(int version)
        {
            if (!IsCurrent(version)) return;
            usage.Text = prefix + "1 GB total · Checking usage…";
            ToolTip.SetTip(usage, null);
            bar.IsVisible = false;
            try
            {
                var storage = await client.GetStorageUsage(session, token);
                if (!IsCurrent(version)) return;
                usage.Text = $"{prefix}{FormatAccountBytes(storage.UsedBytes)} of 1 GB used";
                ToolTip.SetTip(usage, $"{storage.UsedBytes:N0} of {storage.LimitBytes:N0} bytes");
                bar.Value = Math.Min(storage.UsedBytes, storage.LimitBytes);
                bar.IsVisible = true;
            }
            catch (Exception error) when (IsFriendsError(error))
            {
                if (IsCurrent(version)) usage.Text = prefix + "1 GB total · Usage unavailable";
            }
        }

        bool IsCurrent(int version) => version == revision && !token.IsCancellationRequested && ReferenceEquals(session, _socialSession);
    }

    private static string FormatAccountBytes(long bytes) => bytes switch
    {
        >= 1_000_000_000 => $"{bytes / 1_000_000_000m:0.###} GB",
        >= 1_000_000 => $"{bytes / 1_000_000m:0.###} MB",
        >= 1_000 => $"{bytes / 1_000m:0.###} KB",
        _ => $"{bytes:N0} bytes"
    };
}
