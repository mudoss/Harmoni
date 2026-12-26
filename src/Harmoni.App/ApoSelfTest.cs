using System;
using System.IO;
using System.Media;
using System.Threading;
using Harmoni.Core;

namespace Harmoni.App;

/// <summary>
/// End-to-end check of the system-wide processor: plays a very quiet tone through the default device (which makes Windows
/// start its audio effects chain) and reads what Harmoni's processor reports from inside the audio engine while it plays.
/// </summary>
public static class ApoSelfTest
{
    public static ApoRuntime Run()
    {
        using var wav = new MemoryStream(MakeWav(1.8));
        using var player = new SoundPlayer(wav);
        player.Load();
        player.Play();                                    // returns immediately; sound keeps playing
        var best = ApoRuntime.NotFound;
        for (int i = 0; i < 6; i++)
        {
            Thread.Sleep(250);
            var r = ApoRuntime.Read();
            if (r.Found && (!best.Found || r.ProcessBlocks > best.ProcessBlocks)) best = r;
        }
        try { player.Stop(); } catch { }
        return best;
    }

    /// <summary>
    /// Administrator deep check: keeps a very quiet tone playing (so the Windows audio engine process exists), then asks the
    /// setup tool to list what is really loaded inside that process.
    /// </summary>
    public static (bool ok, string text) RunDeepCheck()
    {
        using var wav = new MemoryStream(MakeWav(2.0));
        using var player = new SoundPlayer(wav);
        player.Load();
        player.PlayLooping();
        Thread.Sleep(700);
        try { return App.Installer.RunProbe(); }
        finally { try { player.Stop(); } catch { } }
    }

    // 44.1 kHz mono 16-bit, 440 Hz at about -53 dBFS with short fades: present for Windows, practically inaudible.
    private static byte[] MakeWav(double seconds)
    {
        const int rate = 44100; int n = (int)(rate * seconds); const double amp = 70;
        var ms = new MemoryStream(); var w = new BinaryWriter(ms);
        w.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' }); w.Write(36 + n * 2);
        w.Write(new[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E', (byte)'f', (byte)'m', (byte)'t', (byte)' ' });
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write(new[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' }); w.Write(n * 2);
        int fade = rate / 20;
        for (int i = 0; i < n; i++)
        {
            double env = Math.Min(1.0, Math.Min(i, n - 1 - i) / (double)fade);
            w.Write((short)Math.Round(amp * env * Math.Sin(2 * Math.PI * 440 * i / rate)));
        }
        w.Flush(); return ms.ToArray();
    }
}
