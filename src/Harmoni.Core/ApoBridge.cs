using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Harmoni.Core;

public interface IEffectsSink
{
    /// <summary>Publishes EQ/effect settings to the audio processor. Returns false (with LastError) if it could not be written.</summary>
    bool Write(Profile profile, bool fullProtection);
    string? LastError { get; }
}

/// <summary>Binary layout shared with native/ParamsFile.h (68 bytes, little-endian, CRC32-protected).</summary>
public static class ApoParams
{
    // Fixed strengths: the two effects are simply on or off.
    private const float LevelerStrength = 0.5f;     // about +4 dB on loud material, up to +11 dB on quiet
    private const float SurroundStrength = 0.4f;    // about +5 dB on the stereo side signal

    public const uint Magic = 0x4E4D5248, Version = 1;
    public const int Size = 68, CrcOffset = 64;

    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint c = 0xFFFFFFFFu;
        foreach (var b in data) { c ^= b; for (int k = 0; k < 8; k++) c = (c >> 1) ^ (0xEDB88320u & (0u - (c & 1u))); }
        return ~c;
    }

    public static byte[] Build(Profile p, bool fullProtection, uint sequence)
    {
        var buf = new byte[Size];
        using (var ms = new MemoryStream(buf))
        using (var w = new BinaryWriter(ms))
        {
            uint flags = (p.Eq.Enabled ? 1u : 0) | (p.Leveler.Enabled ? 2u : 0) | (p.Surround.Enabled ? 4u : 0) | (fullProtection ? 8u : 0);
            w.Write(Magic); w.Write(Version); w.Write(sequence); w.Write(flags);
            for (int i = 0; i < 10; i++) w.Write((float)Math.Clamp(p.Eq.Gains[i], -12.0, 12.0));
            w.Write(LevelerStrength);
            w.Write(SurroundStrength);
        }
        BitConverter.TryWriteBytes(new Span<byte>(buf, CrcOffset, 4), Crc32(new ReadOnlySpan<byte>(buf, 0, CrcOffset)));
        return buf;
    }

    public static bool Validate(byte[] b)
    {
        if (b.Length != Size) return false;
        if (BitConverter.ToUInt32(b, 0) != Magic || BitConverter.ToUInt32(b, 4) != Version) return false;
        if (BitConverter.ToUInt32(b, CrcOffset) != Crc32(new ReadOnlySpan<byte>(b, 0, CrcOffset))) return false;
        for (int i = 0; i < 10; i++) { float g = BitConverter.ToSingle(b, 16 + 4 * i); if (!float.IsFinite(g) || g < -12.001f || g > 12.001f) return false; }
        return true;
    }
}

public sealed class ApoParamsWriter : IEffectsSink
{
    public static string DefaultPath => Path.Combine(Environment.GetEnvironmentVariable("ProgramData") ?? @"C:\ProgramData", "Harmoni", "params.bin");
    private readonly string _path; private uint _seq;
    public string? LastError { get; private set; }
    public ApoParamsWriter(string? path = null) { _path = path ?? DefaultPath; }

    public bool Write(Profile p, bool fullProtection)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllBytes(tmp, ApoParams.Build(p, fullProtection, ++_seq));
            File.Move(tmp, _path, true);            // atomic: the audio engine never reads a half-written file
            LastError = null; return true;
        }
        catch (Exception e) { LastError = e.Message; Log.Error("Writing audio processor parameters", e); return false; }
    }
}

public sealed record ApoStatus(bool ToolFound, bool Registered, bool ProtectionDisabled, int Devices, int Attached, string? Error = null)
{
    /// <summary>True only when everything the processor needs is in place.</summary>
    public bool Active => ToolFound && Registered && ProtectionDisabled && Devices > 0 && Attached > 0;
    public static ApoStatus Parse(string output)
    {
        bool reg = false, prot = false; int dev = 0, att = 0;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("apo_registered=")) reg = line.EndsWith("=1");
            else if (line.StartsWith("protected_audiodg_disabled=")) prot = line.EndsWith("=1");
            else if (line.StartsWith("playback_devices="))
            {
                foreach (var part in line.Split(' '))
                {
                    var kv = part.Split('=');
                    if (kv.Length == 2 && int.TryParse(kv[1], out var n)) { if (kv[0] == "playback_devices") dev = n; else if (kv[0] == "attached") att = n; }
                }
            }
        }
        return new ApoStatus(true, reg, prot, dev, att);
    }
}

/// <summary>Runs HarmoniApoSetup.exe. Install/uninstall need administrator rights, so they go through a UAC prompt.</summary>
public sealed class ApoInstaller
{
    private readonly Func<(string tool, string dll)?> _locate;
    public ApoInstaller(Func<(string tool, string dll)?> locate) { _locate = locate; }

    public ApoStatus Status()
    {
        var loc = _locate();
        if (loc == null || !File.Exists(loc.Value.tool)) return new ApoStatus(false, false, false, 0, 0, "setup tool not found");
        try
        {
            var psi = new ProcessStartInfo(loc.Value.tool, "status") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
            using var p = Process.Start(psi)!;
            var text = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return new ApoStatus(true, false, false, 0, 0, "status timed out"); }
            return ApoStatus.Parse(text);
        }
        catch (Exception e) { Log.Error("APO status", e); return new ApoStatus(true, false, false, 0, 0, e.Message); }
    }

    /// <summary>Returns (success, message). A cancelled UAC prompt is reported, never treated as success.</summary>
    public (bool ok, string message) Run(bool install, bool legacyGfx = false)
    {
        var loc = _locate();
        if (loc == null || !File.Exists(loc.Value.tool)) return (false, "setup tool not found");
        try
        {
            var args = install ? $"install --dll \"{loc.Value.dll}\"" + (legacyGfx ? " --slot gfx" : "") : "uninstall";
            var psi = new ProcessStartInfo(loc.Value.tool, args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            using var p = Process.Start(psi)!;
            if (!p.WaitForExit(180000)) return (false, "timed out");
            Log.Info($"APO {(install ? "install" : "uninstall")} exit code {p.ExitCode}");
            return (p.ExitCode == 0, p.ExitCode == 0 ? "ok" : $"exit code {p.ExitCode} (see %ProgramData%\\Harmoni\\setup.log)");
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return (false, "cancelled"); }
        catch (Exception e) { Log.Error("APO run", e); return (false, e.Message); }
    }

    /// <summary>Runs the elevated deep check and returns its report (the tool writes it to %ProgramData%\Harmoni\probe.txt).</summary>
    public (bool ok, string text) RunProbe()
    {
        var loc = _locate();
        if (loc == null || !File.Exists(loc.Value.tool)) return (false, "setup tool not found");
        var report = Path.Combine(Environment.GetEnvironmentVariable("ProgramData") ?? @"C:\ProgramData", "Harmoni", "probe.txt");
        try { if (File.Exists(report)) File.Delete(report); } catch { /* an old report is overwritten by the tool anyway */ }
        try
        {
            var psi = new ProcessStartInfo(loc.Value.tool, "probe") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            using var p = Process.Start(psi)!;
            if (!p.WaitForExit(90000)) return (false, "timed out");
            return File.Exists(report) ? (true, File.ReadAllText(report)) : (false, $"no report (exit code {p.ExitCode})");
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return (false, "cancelled"); }
        catch (Exception e) { Log.Error("APO probe", e); return (false, e.Message); }
    }
}
