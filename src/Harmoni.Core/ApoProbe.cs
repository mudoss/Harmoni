using System;
using System.IO;
using System.IO.MemoryMappedFiles;

namespace Harmoni.Core;

public enum ApoVerdict { NotLoaded, LockFailed, FormatRejected, NoAudioYet, SettingsUnreadable, SettingsNotReceived, Working }

/// <summary>
/// What Harmoni's processor reports about itself from inside the Windows audio engine (shared memory published by the APO).
/// Layout (16 x int32) mirrors native/ApoState.h.
/// </summary>
public sealed record ApoRuntime(bool Found, int Instances, int ActiveLocks, int TotalLocks, int LockFailures, int FormatRejects,
    int ProcessBlocks, int ParamsApplied, int ParamsSeq, int ParamsFlags, int ParamsError, int SampleRate, int Channels, int Pid)
{
    public const string MapName = "Global\\HarmoniApoState";
    public const int Size = 64, Magic = 0x53504148;
    public static readonly ApoRuntime NotFound = new(false, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    public static ApoRuntime Parse(byte[] b)
    {
        if (b.Length < Size || BitConverter.ToInt32(b, 0) != Magic) return NotFound;
        int I(int slot) => BitConverter.ToInt32(b, slot * 4);
        return new ApoRuntime(true, I(2), I(3), I(4), I(5), I(6), I(7), I(8), I(9), I(10), I(11), I(12), I(13), I(14));
    }

    /// <summary>Reads the APO's heartbeat. Returns NotFound when the audio engine has not loaded the processor (the mapping only exists while it is loaded).</summary>
    public static ApoRuntime Read()
    {
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
            using var va = mmf.CreateViewAccessor(0, Size, MemoryMappedFileAccess.Read);
            var buf = new byte[Size]; va.ReadArray(0, buf, 0, Size);
            return Parse(buf);
        }
        catch (FileNotFoundException) { return NotFound; }
        catch (Exception e) { Log.Warn("Reading processor state: " + e.Message); return NotFound; }
    }

    public ApoVerdict Verdict =>
        !Found ? ApoVerdict.NotLoaded
        : TotalLocks == 0 && LockFailures > 0 ? ApoVerdict.LockFailed
        : TotalLocks == 0 && FormatRejects > 0 ? ApoVerdict.FormatRejected
        : TotalLocks == 0 || ProcessBlocks == 0 ? ApoVerdict.NoAudioYet
        : ParamsApplied == 0 && ParamsError != 0 ? ApoVerdict.SettingsUnreadable
        : ParamsApplied == 0 ? ApoVerdict.SettingsNotReceived
        : ApoVerdict.Working;

    public string Describe() => !Found ? "no heartbeat (the audio engine only keeps the processor loaded while audio is playing, or Windows is not loading it)" :
        $"loaded (pid {Pid}); instances={Instances} locks={TotalLocks} (active {ActiveLocks}) lockFailures={LockFailures} formatRejects={FormatRejects} " +
        $"blocks={ProcessBlocks} settingsApplied={ParamsApplied} lastSeq={ParamsSeq} flags={ParamsFlags} settingsFileError=0x{ParamsError:X} format={SampleRate}Hz/{Channels}ch";
}

/// <summary>Result of the administrator deep check (HarmoniApoSetup probe): is the processor really inside the Windows audio engine?</summary>
public sealed record DeepCheck(string Result, bool ComOk, string ComDetail, string Text)
{
    /// <summary>Result: loaded | notloaded | protected | noaudiodg | unknown</summary>
    public static DeepCheck Parse(string text)
    {
        string result = "unknown", com = "", comOk = "";
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("RESULT=")) result = line.Substring(7);
            else if (line.StartsWith("COM=")) { comOk = line.Substring(4); }
        }
        bool ok = comOk == "ok";
        if (!ok && comOk.StartsWith("fail:")) com = comOk.Substring(5); else if (!ok) com = "no result";
        return new DeepCheck(result, ok, com, text);
    }
}
