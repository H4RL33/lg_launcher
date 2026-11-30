using System.Runtime.InteropServices;

namespace LGLauncher;

internal static class WindowsCaptureSound
{
    private static readonly Lazy<byte[]> Shutter = new(CreateShutter);

    internal static unsafe bool PlayShutter()
    {
        if (!OperatingSystem.IsWindows()) return false;
        const uint noDefault = 0x0002, memory = 0x0004, noStop = 0x0010, system = 0x00200000;
        // Synchronous playback keeps the buffer valid for the whole cue. The caller uses a worker thread.
        fixed (byte* wave = Shutter.Value)
            return PlaySound((nint)wave, 0, noDefault | memory | noStop | system);
    }

    private static byte[] CreateShutter()
    {
        const int rate = 24000;
        const int milliseconds = 110;
        const int samples = rate * milliseconds / 1000;
        const int dataSize = samples * sizeof(short);
        using var output = new MemoryStream(44 + dataSize);
        using var wave = new BinaryWriter(output);
        wave.Write("RIFF"u8);
        wave.Write(36 + dataSize);
        wave.Write("WAVEfmt "u8);
        wave.Write(16);
        wave.Write((short)1); // PCM
        wave.Write((short)1); // Mono
        wave.Write(rate);
        wave.Write(rate * sizeof(short));
        wave.Write((short)sizeof(short));
        wave.Write((short)16);
        wave.Write("data"u8);
        wave.Write(dataSize);

        var noise = new Random(4096);
        for (var index = 0; index < samples; index++)
        {
            var seconds = index / (double)rate;
            var grain = 2 * noise.NextDouble() - 1;
            var release = Click(seconds, grain, 1440, 0.008);
            var reset = Click(seconds - .038, grain, 940, .010);
            wave.Write((short)Math.Round(short.MaxValue * (.42 * release + .24 * reset)));
        }
        return output.ToArray();
    }

    private static double Click(double seconds, double noise, double resonance, double decay)
    {
        if (seconds <= 0) return 0;
        var envelope = Math.Min(seconds / .0007, 1) * Math.Exp(-seconds / decay);
        return envelope * (.58 * noise + .42 * Math.Sin(Math.Tau * resonance * seconds));
    }

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(nint sound, nint module, uint flags);
}
