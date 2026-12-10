using System;
using System.Threading;
using System.Threading.Tasks;
using LGLauncher;

internal static class ReviewSystemSpecsTests
{
    internal static async Task Run(Action<bool, string> check)
    {
        var windows = ReviewSystemSpecs.FormatWindows(
            """
            {"cpu":["  Example CPU   8-Core  ","Example CPU 8-Core"],"gpu":["Discrete GPU","Integrated GPU","Microsoft Remote Display Adapter"],"serial":"PRIVATE-VALUE"}
            """,
            32UL * 1024 * 1024, "Windows 10 Pro", "24H2", 26100, 420, "Microsoft Windows");
        check(windows == "OS: Windows 11 Pro 24H2 (build 26100.420)\nCPU: Example CPU 8-Core\nGPU: Discrete GPU; Integrated GPU\nRAM: 32 GiB",
            "Windows review specs use version, build, and only the reportable hardware fields");

        var linux = ReviewSystemSpecs.FormatLinux(
            """
            NAME="Fixture"
            VERSION_ID="42"
            PRETTY_NAME="Fixture GNU/Linux 42"
            MACHINE_ID=PRIVATE-VALUE
            """,
            "6.12.3-1-lts\n", "processor : 0\nmodel name : Test CPU\nmodel name : Test CPU\n",
            "MemAvailable: 10000 kB\nMemTotal: 16777216 kB\n",
            """
            Slot:   01:00.0
            Class:  VGA compatible controller
            Vendor: Fixture Vendor
            Device: Example Graphics

            Slot:   02:00.0
            Class:  Audio device
            Vendor: Fixture Vendor
            Device: Private Model
            """,
            "Linux fallback", "linux-lts\n");
        check(linux == "OS: Fixture GNU/Linux 42\nKernel: linux-lts 6.12.3-1-lts\nCPU: Test CPU\nGPU: Fixture Vendor Example Graphics\nRAM: 16 GiB",
            "Linux review specs contain distro, kernel, and dedicated hardware fields without PCI addresses");

        var flavour = ReviewSystemSpecs.FormatLinux(null, "6.18.1-2-cachyos-bore", null, null, null, "Fixture");
        check(flavour.Contains("Kernel: Linux 6.18.1-2-cachyos-bore (flavour from release: cachyos-bore)", StringComparison.Ordinal),
            "Linux kernel flavours inferred from the running release are qualified");
        var unknown = ReviewSystemSpecs.FormatLinux(null, "6.12.3-fixture", null, null, null, "Fixture", "../untrusted");
        check(unknown.Contains("Kernel: Linux 6.12.3-fixture (package flavour unavailable)", StringComparison.Ordinal),
            "Linux review specs retain the release while omitting unverified package labels");
        var fallback = ReviewSystemSpecs.FormatLinux("NAME='Fixture'\nVERSION_ID=41", null, null, null, null, "Linux fallback");
        check(fallback == "OS: Fixture 41\nGPU: Unavailable", "Unavailable Linux graphics and distro fallback have stable labels");
        var absent = ReviewSystemSpecs.FormatWindows("{broken", 0, null, null, 0, null, "Microsoft Windows");
        check(absent == "OS: Microsoft Windows\nGPU: Unavailable", "Malformed hardware output leaves a usable Windows preview");

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try
        {
            await ReviewSystemSpecs.DetectAsync(canceled.Token);
            check(false, "A canceled review hardware request did not run");
        }
        catch (OperationCanceledException)
        {
            check(true, "A canceled review hardware request did not run");
        }
    }
}
