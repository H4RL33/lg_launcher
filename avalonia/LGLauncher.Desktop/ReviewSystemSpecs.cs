#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace LGLauncher;

internal static class ReviewSystemSpecs
{
    private const int MaximumModelBytes = 160;
    private const int MaximumModels = 4;
    private const string WindowsVersionKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    private const string WindowsModels =
        """
        $ErrorActionPreference = 'SilentlyContinue'
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        $cpu = @(Get-CimInstance Win32_Processor -Property Name -OperationTimeoutSec 2 | ForEach-Object { $_.Name })
        $gpu = @(Get-CimInstance Win32_VideoController -Property Name -OperationTimeoutSec 2 | ForEach-Object { $_.Name })
        @{ cpu = $cpu; gpu = $gpu } | ConvertTo-Json -Compress
        """;

    internal static async Task<string?> DetectAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        var workToken = deadline.Token;
        var detection = Task.Run(async () =>
        {
            if (OperatingSystem.IsWindows()) return await DetectWindows(workToken).ConfigureAwait(false);
            if (OperatingSystem.IsLinux()) return await DetectLinux(workToken).ConfigureAwait(false);
            return null;
        }, workToken);
        try
        {
            return await detection.WaitAsync(workToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static async Task<string> DetectWindows(CancellationToken token)
    {
        var memory = GetPhysicallyInstalledSystemMemory(out var installed) ? installed : 0;
        var build = Environment.OSVersion.Version.Build;
        string? product = null;
        string? displayVersion = null;
        int? revision = null;
        try
        {
            using var version = Registry.LocalMachine.OpenSubKey(WindowsVersionKey);
            product = version?.GetValue("ProductName") as string;
            displayVersion = version?.GetValue("DisplayVersion") as string ?? version?.GetValue("ReleaseId") as string;
            revision = version?.GetValue("UBR") as int?;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            // The runtime description is available when the product registry values are inaccessible.
        }

        var executable = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var models = await ReadProcess(executable, ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", WindowsModels],
            8192, TimeSpan.FromSeconds(4), token).ConfigureAwait(false);
        return FormatWindows(models, memory, product, displayVersion, build, revision, RuntimeInformation.OSDescription);
    }

    private static async Task<string> DetectLinux(CancellationToken token)
    {
        var osRelease = ReadFile("/etc/os-release", 8192) ?? ReadFile("/usr/lib/os-release", 8192);
        var kernel = ReadFile("/proc/sys/kernel/osrelease", 256)?.Trim();
        var kernelPackage = ReadKernelPackage(kernel);
        var cpu = ReadFile("/proc/cpuinfo", 2 * 1024 * 1024);
        var memory = ReadFile("/proc/meminfo", 8192);
        var pci = await ReadProcess("/usr/bin/lspci", ["-vmm"], 65_536, TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
        return FormatLinux(osRelease, kernel, cpu, memory, pci, RuntimeInformation.OSDescription, kernelPackage);
    }

    internal static string FormatWindows(string? models, ulong memoryKiB, string? product, string? displayVersion,
        int build, int? revision, string fallback)
    {
        product = CleanLabel(product);
        var os = CleanLabel(fallback) ?? "Windows";
        if (product != null)
        {
            if (build >= 22000 && product.StartsWith("Windows 10", StringComparison.Ordinal))
                product = "Windows 11" + product["Windows 10".Length..];
            var version = CleanLabel(displayVersion);
            os = version == null ? product : product + " " + version;
            if (build > 0)
            {
                var buildLabel = build.ToString(CultureInfo.InvariantCulture);
                if (revision is >= 0) buildLabel += "." + revision.Value.ToString(CultureInfo.InvariantCulture);
                os += $" (build {buildLabel})";
            }
        }

        string?[] cpu = [];
        string?[] gpu = [];
        try
        {
            using var data = JsonDocument.Parse(models ?? "{}");
            cpu = ReadNames(data.RootElement, "cpu");
            gpu = ReadNames(data.RootElement, "gpu");
        }
        catch (JsonException)
        {
            // Keep the OS and installed-memory rows if the model provider fails.
        }
        return Format(os, null, cpu, gpu, memoryKiB);
    }

    internal static string FormatLinux(string? osRelease, string? kernel, string? cpu, string? memory, string? pci,
        string fallback, string? kernelPackage = null)
    {
        string? os = null;
        string? name = null;
        string? version = null;
        string? versionId = null;
        foreach (var (key, value) in ReadFields(osRelease, '='))
        {
            switch (key)
            {
                case "PRETTY_NAME": os = CleanLabel(UnquoteReleaseValue(value)); break;
                case "NAME": name = CleanLabel(UnquoteReleaseValue(value)); break;
                case "VERSION": version = CleanLabel(UnquoteReleaseValue(value)); break;
                case "VERSION_ID": versionId = CleanLabel(UnquoteReleaseValue(value)); break;
            }
        }
        os ??= name == null ? CleanLabel(fallback) ?? "Linux" : string.Join(' ', new[] { name, version ?? versionId }.OfType<string>());
        var memoryValue = ReadFields(memory, ':').FirstOrDefault(field => field.Key == "MemTotal").Value;
        ulong memoryKiB = 0;
        if (memoryValue?.EndsWith(" kB", StringComparison.Ordinal) == true)
            _ = ulong.TryParse(memoryValue[..^3].AsSpan().Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out memoryKiB);
        var processors = ReadFields(cpu, ':').Where(field => field.Key is "model name" or "Processor").Select(field => field.Value);
        return Format(os, FormatKernel(kernel, kernelPackage), processors, LinuxGraphics(pci), memoryKiB);
    }

    private static string? ReadKernelPackage(string? kernel)
    {
        if (!KernelToken(kernel)) return null;
        return ReadFile($"/usr/lib/modules/{kernel}/pkgbase", 256) ?? ReadFile($"/lib/modules/{kernel}/pkgbase", 256);
    }

    private static string? FormatKernel(string? release, string? package)
    {
        release = release?.Trim();
        if (!KernelToken(release)) return null;
        package = package?.Trim();
        if (KernelToken(package)) return $"{package} {release}";

        var flavour = Regex.Match(release!,
            @"(?:^|[-.])(cachyos(?:-[a-z][a-z0-9]*)*|lts|zen|hardened|generic|lowlatency|azure|aws|oracle|gcp|oem|pve|rt|virt)(?=$|[-.+])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        return flavour.Success
            ? $"Linux {release} (flavour from release: {flavour.Groups[1].Value})"
            : $"Linux {release} (package flavour unavailable)";
    }

    private static bool KernelToken(string? value) =>
        value is { Length: > 0 and <= MaximumModelBytes } &&
        Regex.IsMatch(value, @"\A[a-zA-Z0-9][a-zA-Z0-9._+-]*\z", RegexOptions.CultureInvariant);

    private static string Format(string os, string? kernel, IEnumerable<string?> cpu, IEnumerable<string?> gpu, ulong memoryKiB)
    {
        var lines = new List<string> { "OS: " + os };
        if (kernel != null) lines.Add("Kernel: " + kernel);
        var processors = FormatModels(cpu);
        if (processors.Length > 0) lines.Add("CPU: " + processors);
        var graphics = FormatModels(gpu.Where(name => name?.Trim() is not
            ("Microsoft Basic Display Adapter" or "Microsoft Basic Render Driver" or "Microsoft Remote Display Adapter")));
        lines.Add(graphics.Length > 0 ? "GPU: " + graphics : "GPU: Unavailable");
        if (memoryKiB > 0)
        {
            var gib = (memoryKiB / (1024m * 1024)).ToString("0.#", CultureInfo.InvariantCulture);
            lines.Add($"RAM: {gib} GiB");
        }
        return string.Join('\n', lines);
    }

    private static string FormatModels(IEnumerable<string?> models) => string.Join("; ", models.Select(CleanLabel).OfType<string>()
        .Order(StringComparer.Ordinal).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaximumModels));

    private static string? CleanLabel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029'))
            return null;
        var label = Regex.Replace(value.Trim(), @"\s+", " ");
        return Encoding.UTF8.GetByteCount(label) <= MaximumModelBytes ? label : null;
    }

    private static string?[] ReadNames(JsonElement report, string property) =>
        report.ValueKind == JsonValueKind.Object && report.TryGetProperty(property, out var names) && names.ValueKind == JsonValueKind.Array
            ? names.EnumerateArray().Where(name => name.ValueKind == JsonValueKind.String).Select(name => name.GetString()).ToArray()
            : [];

    private static IEnumerable<(string Key, string Value)> ReadFields(string? text, char separator)
    {
        using var reader = new StringReader(text ?? "");
        while (reader.ReadLine() is { } line)
        {
            var index = line.IndexOf(separator);
            if (index > 0) yield return (line[..index].Trim(), line[(index + 1)..].Trim());
        }
    }

    private static string UnquoteReleaseValue(string value)
    {
        if (value.Length < 2 || value[0] is not ('"' or '\'') || value[^1] != value[0]) return value;
        var unquoted = value[1..^1];
        return value[0] == '"' ? Regex.Replace(unquoted, """\\([\\"$`])""", "$1") : unquoted;
    }

    private static IEnumerable<string> LinuxGraphics(string? pci)
    {
        foreach (var device in (pci ?? "").Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = ReadFields(device, ':').ToArray();
            var deviceClass = fields.FirstOrDefault(field => field.Key == "Class").Value;
            if (deviceClass is not ("VGA compatible controller" or "3D controller" or "Display controller")) continue;
            var vendor = fields.FirstOrDefault(field => field.Key == "Vendor").Value;
            var model = fields.FirstOrDefault(field => field.Key == "Device").Value;
            if (string.IsNullOrEmpty(model) || model.StartsWith("Device ", StringComparison.Ordinal) ||
                model.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase)) continue;
            yield return string.IsNullOrEmpty(vendor) || model.StartsWith(vendor, StringComparison.OrdinalIgnoreCase)
                ? model : vendor + " " + model;
        }
    }

    private static string? ReadFile(string path, int limit)
    {
        try
        {
            using var reader = new StreamReader(path, Encoding.UTF8);
            var buffer = new char[limit + 1];
            var read = reader.ReadBlock(buffer);
            return read <= limit ? new string(buffer, 0, read) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<string?> ReadProcess(string executable, string[] arguments, int limit, TimeSpan timeout,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(executable)) return null;
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        if (OperatingSystem.IsLinux()) start.Environment["LC_ALL"] = "C";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        using var process = new Process { StartInfo = start };
        var started = false;
        try
        {
            started = process.Start();
            if (!started) return null;
            var buffer = new char[limit + 1];
            var count = await process.StandardOutput.ReadBlockAsync(buffer.AsMemory(), deadline.Token).ConfigureAwait(false);
            if (count > limit) return null;
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            return process.ExitCode == 0 ? new string(buffer, 0, count) : null;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            if (started)
            {
                try
                {
                    if (!process.HasExited) process.Kill();
                }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            }
        }
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);
}
