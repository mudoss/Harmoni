using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Harmoni.Core;

static class T
{
    public static int Fails, Total;
    public static void Check(string name, bool ok, string? detail = null)
    {
        Total++; if (!ok) Fails++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(!ok && detail != null ? "   -> " + detail : "")}");
    }
}

sealed class FakeAudio : IAudioBackend
{
    public List<AudioDevice> Play = new(), Rec = new();
    public string? PlayDef, RecDef, PlayComm;
    public Dictionary<string, int> Vol = new();
    public bool FailSetDefault;
    public int SetDefaultCalls;
    public event Action? DevicesChanged;
    public IReadOnlyList<AudioDevice> GetDevices(bool c) => c ? Rec : Play;
    public string? GetDefaultId(bool c, bool comm = false) => c ? RecDef : (comm ? (PlayComm ?? PlayDef) : PlayDef);
    public bool SetDefaultPlayback(string id, string? comm) { SetDefaultCalls++; if (FailSetDefault) return false; PlayDef = id; PlayComm = comm ?? id; return true; }
    public bool SetDefaultRecording(string id) { SetDefaultCalls++; if (FailSetDefault) return false; RecDef = id; return true; }
    public int? GetVolume(string id) => Vol.TryGetValue(id, out var v) ? v : 50;
    public bool SetVolume(string id, int p) { Vol[id] = p; return true; }
    public void Raise() => DevicesChanged?.Invoke();
}
sealed class FakeFx : IEffectsSink
{
    public Profile? Last; public bool LastFull; public int Writes; public string? LastError { get; set; }
    public bool Fail;
    public bool Write(Profile p, bool full) { if (Fail) { LastError = "disk full"; return false; } Last = p.Clone(); LastFull = full; Writes++; return true; }
}
sealed class FakeHotkeys : IHotkeyRegistrar
{
    public Dictionary<int, HotkeyBinding> Reg = new(); public HashSet<string> Blocked = new(); public int Reregistered;
    public Dictionary<int, int> Fail = new();
    public event Action<int>? Pressed;
    public IReadOnlyDictionary<int, int> Failures => Fail;
    public bool Register(int id, HotkeyBinding b) { if (Blocked.Contains(b.ToString())) { Fail[id] = 1409; return false; } Reg[id] = b; Fail.Remove(id); return true; }
    public void UnregisterAll() { Reg.Clear(); Fail.Clear(); }
    public void ReregisterAll() => Reregistered++;
    public int RetryFailed() { Blocked.Clear(); int n = Fail.Count; Fail.Clear(); return n; }
}

static class Program
{
    static string Tmp() { var d = Path.Combine(Path.GetTempPath(), "harmoni-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }

    static (HarmoniEngine e, FakeAudio a, FakeFx fx, FakeHotkeys hk, string dir) Make(Action<ConfigBundle>? tweak = null)
    {
        var a = new FakeAudio();
        a.Play = new() { new("p1", "Speakers", false), new("p2", "Headphones", false), new("p3", "HDMI TV", false) };
        a.Rec = new() { new("r1", "Desk Mic", true), new("r2", "Headset Mic", true) };
        a.PlayDef = "p1"; a.RecDef = "r1";
        var dir = Tmp(); var store = new ConfigStore(dir);
        if (tweak != null) { var b = ConfigStore.Defaults(); tweak(b); store.Save(b); }
        var fx = new FakeFx(); var hk = new FakeHotkeys();
        var e = new HarmoniEngine(a, store, fx, hk) { ResumeDelayMs = 10 };
        Loc.Instance.SetLanguage("en");
        return (e, a, fx, hk, dir);
    }

    static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--write-params")   // used by the cross-language check against the native header
        {
            var p = new Profile(); p.Eq.Enabled = true; p.Eq.Gains[0] = -12; p.Eq.Gains[5] = 7.5; p.Eq.Gains[9] = 12; p.Surround.Enabled = true; p.Leveler.Enabled = true;
            File.WriteAllBytes(args[1], ApoParams.Build(p, true, 42)); return 0;
        }
        Log.Init(Path.Combine(Path.GetTempPath(), "harmoni-test-logs"));

        // ---- hotkeys ----
        T.Check("Hotkey formats Ctrl+Alt+F9", new HotkeyBinding(HotkeyBinding.Ctrl | HotkeyBinding.Alt, 0x78).ToString() == "Ctrl+Alt+F9");
        T.Check("Hotkey parses back", HotkeyBinding.TryParse("ctrl + shift + m", out var hb) && hb!.Modifiers == (HotkeyBinding.Ctrl | HotkeyBinding.Shift) && hb.Vk == 'M');
        T.Check("Plain F9 is a valid hotkey", HotkeyBinding.TryParse("F9", out var f9) && f9!.IsValid);
        T.Check("Plain letter is rejected", !HotkeyBinding.TryParse("M", out _));
        T.Check("Garbage is rejected", !HotkeyBinding.TryParse("Ctrl+Banana", out _) && !HotkeyBinding.TryParse("Ctrl+", out _) && !HotkeyBinding.TryParse("", out _));

        // ---- sanitize / store ----
        var bad = new Profile { Name = "  ", PlaybackVolume = 500, MicVolume = -5 }; bad.Eq.Gains = new double[] { 99, -99, double.NaN, 1 };
        bad.Sanitize();
        T.Check("Sanitize clamps gains/volumes", bad.Eq.Gains.Length == 10 && bad.Eq.Gains[0] == 12 && bad.Eq.Gains[1] == -12 && bad.Eq.Gains[2] == 0 && bad.PlaybackVolume == 100 && bad.MicVolume == 0&& bad.Name == "Profile");
        T.Check("New profile: effects OFF by default", !new Profile().Surround.Enabled && !new Profile().Leveler.Enabled && !new Profile().Eq.Enabled);

        { var dir = Tmp(); var s = new ConfigStore(dir); var b = ConfigStore.Defaults(); b.Profiles[0].Name = "Headphones"; b.Profiles[0].Hotkey = new(0, 0x78); b.Profiles[0].Eq.Gains[3] = 4.5;
          s.Save(b); var l = s.Load();
          T.Check("Config round-trips (name, hotkey, EQ)", l.Profiles[0].Name == "Headphones" && l.Profiles[0].Hotkey == new HotkeyBinding(0, 0x78) && l.Profiles[0].Eq.Gains[3] == 4.5);
          File.WriteAllText(s.ConfigPath, "{ this is not json");
          var rec = s.Load();
          T.Check("Corrupt config recovers with defaults and keeps a .bad copy", rec.Profiles.Count == 1 && File.Exists(s.ConfigPath + ".bad")); }

        { var dir = Tmp(); var path = Path.Combine(dir, "x.json");
          var b = ConfigStore.Defaults(); b.Profiles[0].Name = "A"; b.Profiles[0].Eq.Gains[0] = 50; ConfigStore.ExportConfig(b, path);
          var imp = ConfigStore.ImportConfig(path);
          T.Check("Import sanitizes out-of-range values", imp.Profiles[0].Eq.Gains[0] == 12);
          File.WriteAllText(path, "{\"App\":\"Other\"}");
          bool threw = false; try { ConfigStore.ImportConfig(path); } catch (InvalidDataException) { threw = true; }
          T.Check("Import rejects foreign files", threw);
          File.WriteAllText(path, "{\"App\":\"Harmoni\",\"Version\":99}");
          threw = false; try { ConfigStore.ImportConfig(path); } catch (InvalidDataException) { threw = true; }
          T.Check("Import rejects files from a newer version", threw);
          var ex = new Profile { Name = "Game" }; ConfigStore.ExportProfile(ex, path);
          var list = ConfigStore.ImportProfiles(path, new[] { new Profile { Name = "Game" } });
          T.Check("Imported profile gets new id and unique name", list.Count == 1 && list[0].Id != ex.Id && list[0].Name == "Game (2)"); }

        // ---- APO params ----
        { var p = new Profile(); p.Eq.Enabled = true; p.Eq.Gains[5] = 6; p.Leveler.Enabled = true;
          var bytes = ApoParams.Build(p, false, 1);
          T.Check("Params blob is 68 bytes and valid", bytes.Length == 68 && ApoParams.Validate(bytes));
          bytes[20] ^= 0xFF; T.Check("Params blob: tampering detected", !ApoParams.Validate(bytes));
          var w = new ApoParamsWriter(Path.Combine(Tmp(), "sub", "params.bin")); T.Check("Params writer creates folder and file", w.Write(p, true)); }

        { var ip = new Profile { Icon = (ProfileIcon)99 }; ip.Sanitize(); T.Check("Unknown icon value falls back to Auto", ip.Icon == ProfileIcon.Auto); }
        T.Check("Icon guess: Dark on speakers", ProfileIcons.Guess("Dark", "Speakers (Realtek)") == ProfileIcon.Speaker);
        T.Check("Icon guess: Razer is a headset", ProfileIcons.Guess("Razer", "Speakers (USB Audio)") == ProfileIcon.Headset);

        // ---- engine: profile switch ----
        { var (e, a, fx, hk, _) = Make(b => { b.Profiles.Add(new Profile { Name = "Headphones", PlaybackDeviceId = "p2", RecordingDeviceId = "r2", CommunicationDeviceId = "p3", PlaybackVolume = 35, MicVolume = 80, Eq = { Enabled = true } }); });
          var hp = e.Profiles.First(x => x.Name == "Headphones");
          var r = e.SwitchProfile(hp.Id);
          T.Check("Switch applies playback/recording/communications devices", a.PlayDef == "p2" && a.RecDef == "r2" && a.PlayComm == "p3");
          T.Check("Switch applies volumes", a.Vol["p2"] == 35 && a.Vol["r2"] == 80);
          T.Check("Switch publishes that profile's effects", fx.Last != null && fx.Last.Name == "Headphones" && fx.Last.Eq.Enabled);
          T.Check("Active profile updated, result Ok", e.Active.Id == hp.Id && r.Ok, string.Join("; ", r.Warnings)); }

        { var (e, a, fx, hk, _) = Make(b => { b.Profiles.Add(new Profile { Name = "Gone", PlaybackDeviceId = "unplugged", RecordingDeviceId = "r2", PlaybackVolume = 20 }); });
          var p = e.Profiles.First(x => x.Name == "Gone"); var notices = new List<Notice>(); e.NoticeRaised += notices.Add;
          var r = e.SwitchProfile(p.Id);
          T.Check("Missing device: reported as warning (no fake success)", !r.Ok && r.Warnings.Count == 1);
          T.Check("Missing device: playback default untouched, other parts still applied", a.PlayDef == "p1" && a.RecDef == "r2" && a.Vol["p1"] == 20);
          T.Check("Missing device: user sees a warning notice", notices.Count == 1 && notices[0].Kind == NoticeKind.Warning); }

        { var (e, a, fx, hk, _) = Make(); a.FailSetDefault = true;
          var p = e.AddProfile("X", false); p.PlaybackDeviceId = "p2";
          var r = e.SwitchProfile(p.Id);
          T.Check("Failed default-device change is reported", !r.Ok && a.PlayDef == "p1"); }

        { var (e, a, fx, hk, _) = Make(); fx.Fail = true;
          var p = e.AddProfile("X", false); var r = e.SwitchProfile(p.Id);
          T.Check("Effects write failure is reported", !r.Ok); }

        { var (e, a, fx, hk, _) = Make(); e.ApoActive = () => false;
          var p = e.AddProfile("EQ", false); p.Eq.Enabled = true; var r = e.SwitchProfile(p.Id);
          T.Check("EQ on while processor not installed -> honest warning", !r.Ok);
          var q = e.AddProfile("Plain", false); T.Check("No effects -> no processor warning", e.SwitchProfile(q.Id).Ok); }

        // ---- engine: cycling ----
        { var (e, a, _, _, _) = Make();
          e.CycleDevices(false); T.Check("Cycle playback p1->p2", a.PlayDef == "p2");
          e.CycleDevices(false); e.CycleDevices(false); T.Check("Cycle wraps around", a.PlayDef == "p1");
          e.Settings.CyclePlaybackIds = new() { "p1", "p3", "ghost" };
          e.CycleDevices(false); T.Check("Cycle uses only selected devices and ignores unavailable ones", a.PlayDef == "p3");
          a.PlayDef = "p2"; e.CycleDevices(false); T.Check("Current device outside the list -> first of the list", a.PlayDef == "p1");
          e.CycleDevices(true); T.Check("Cycle recording r1->r2", a.RecDef == "r2");
          a.Play.RemoveAll(d => d.Id == "p3"); e.Settings.CyclePlaybackIds = new() { "p3" }; a.PlayDef = "p1";
          var n = new List<Notice>(); e.NoticeRaised += n.Add; e.CycleDevices(false);
          T.Check("Nothing to cycle -> warning, no change", a.PlayDef == "p1" && n.Count == 1 && n[0].Kind == NoticeKind.Warning); }

        // ---- engine: volume / notifications ----
        { var (e, a, _, _, _) = Make();
          T.Check("Playback volume set and stored in active profile", e.SetPlaybackVolume(33) && a.Vol["p1"] == 33 && e.Active.PlaybackVolume == 33);
          T.Check("Mic volume set and stored in active profile", e.SetMicVolume(61) && a.Vol["r1"] == 61 && e.Active.MicVolume == 61);
          var n = new List<Notice>(); e.NoticeRaised += n.Add;
          e.Settings.Notifications.OnDeviceSwitch = false; e.CycleDevices(false);
          T.Check("Notification categories can be turned off", n.Count == 0);
          e.Settings.Notifications.OnDeviceSwitch = true; e.Settings.Notifications.Enabled = false; e.CycleDevices(false);
          T.Check("Notifications can be turned off entirely", n.Count == 0);
          e.Settings.Notifications.Enabled = true; e.CycleDevices(false); T.Check("Notification delivered when enabled", n.Count == 1 && n[0].Kind == NoticeKind.Device); }

        // ---- engine: effects live editing ----
        { var (e, a, fx, _, _) = Make();
          e.UpdateActive(p => { p.Eq.Enabled = true; p.Eq.Gains[4] = 99; p.Surround.Enabled = true; });
          e.Flush();
          T.Check("Effects edits are clamped and published", fx.Last != null && fx.Last.Eq.Gains[4] == 12 && fx.Last.Surround.Enabled && !fx.Last.Leveler.Enabled);
          e.SetFullProtection(true); T.Check("Full-protection mode is passed to the processor", fx.LastFull); }

        // ---- engine: profiles CRUD ----
        { var (e, a, _, _, _) = Make();
          var p = e.AddProfile("Speakers", true);
          T.Check("New profile from current state captures devices/volume", p.PlaybackDeviceId == "p1" && p.RecordingDeviceId == "r1");
          T.Check("Duplicate names are made unique", e.AddProfile("Speakers", false).Name == "Speakers (2)");
          var d = e.DuplicateProfile(p.Id); T.Check("Duplicate keeps settings, clears hotkey", d.Id != p.Id && d.Hotkey == null);
          e.RenameProfile(p.Id, "Desk"); T.Check("Rename works", e.Profiles.Any(x => x.Name == "Desk"));
          int before = e.Profiles.Count; T.Check("Delete works", e.DeleteProfile(d.Id) && e.Profiles.Count == before - 1);
          var only = ConfigStore.Defaults(); var (e2, _, _, _, _) = Make();
          T.Check("Last remaining profile cannot be deleted", !e2.DeleteProfile(e2.Profiles[0].Id));
          e.SwitchProfile(p.Id); T.Check("Deleting the active profile falls back to another", e.DeleteProfile(p.Id) && e.Profiles.Any(x => x.Id == e.Active.Id)); }

        // ---- engine: hotkeys ----
        { var (e, a, _, hk, _) = Make(b => {
              b.Profiles[0].Name = "Headphones"; b.Profiles[0].Hotkey = new(0, 0x78);                    // F9
              b.Profiles.Add(new Profile { Name = "Speakers", Hotkey = new(0, 0x79), PlaybackDeviceId = "p1" });   // F10
              b.Profiles.Add(new Profile { Name = "Clash", Hotkey = new(0, 0x78) }); });                  // duplicate F9
          e.Start();
          T.Check("Profile hotkeys registered (F9/F10) plus device hotkeys", hk.Reg.Values.Any(x => x.ToString() == "F9") && hk.Reg.Values.Any(x => x.ToString() == "F10") && hk.Reg.ContainsKey(HarmoniEngine.HkCyclePlayback));
          T.Check("Duplicate hotkey is refused and reported", e.HotkeyProblems.Count == 1 && e.HotkeyProblems[0].Contains("F9"));
          var spk = e.Profiles.First(x => x.Name == "Speakers"); a.PlayDef = "p2";
          int id = hk.Reg.First(kv => kv.Value.ToString() == "F10").Key; e.PressHotkeyForTest(id);
          T.Check("Pressing a profile hotkey switches immediately", e.Active.Id == spk.Id && a.PlayDef == "p1");
          hk.Blocked.Add("Ctrl+Alt+F11"); e.RegisterHotkeys();
          T.Check("Hotkey taken by another program is reported", e.HotkeyProblems.Any(x => x.Contains("Ctrl+Alt+F11")));
          e.MaintenanceTick(); T.Check("Maintenance retries blocked hotkeys", hk.Fail.Count == 0); }

        // ---- engine: sleep/wake ----
        { var (e, a, fx, hk, _) = Make(b => { b.Profiles[0].PlaybackDeviceId = "p2"; });
          e.Start(); a.PlayDef = "p3";   // Windows picked another device after wake
          e.OnSystemResumed(); System.Threading.Thread.Sleep(400);
          T.Check("Resume re-registers hotkeys", hk.Reregistered >= 1);
          T.Check("Resume restores the active profile's device", a.PlayDef == "p2");
          e.Settings.ReapplyAfterWake = false; a.PlayDef = "p3"; e.OnSystemResumed(); System.Threading.Thread.Sleep(400);
          T.Check("Re-apply after wake can be turned off", a.PlayDef == "p3");
          int r0 = hk.Reregistered; e.OnSessionUnlocked(); T.Check("Unlock re-registers hotkeys", hk.Reregistered == r0 + 1); }

        // ---- startup restores effects but never touches devices ----
        { var (e, a, fx, _, _) = Make(b => { b.Profiles[0].PlaybackDeviceId = "p2"; b.Profiles[0].Eq.Enabled = true; });
          e.Start(); T.Check("Startup publishes effects but does not change devices", fx.Writes >= 1 && fx.Last!.Eq.Enabled && a.PlayDef == "p1" && a.SetDefaultCalls == 0); }

        // ---- ApoStatus parsing ----
        { var s = ApoStatus.Parse("apo_registered=1\r\nprotected_audiodg_disabled=1\r\nplayback_devices=3 attached=3\r\n");
          T.Check("APO status parsed", s.Registered && s.ProtectionDisabled && s.Devices == 3 && s.Attached == 3 && s.Active);
          T.Check("APO status: not attached -> not active", !ApoStatus.Parse("apo_registered=1\nprotected_audiodg_disabled=1\nplayback_devices=2 attached=0\n").Active); }

        // ---- processor heartbeat / verdicts ----
        { byte[] Blob(int magic, int instances, int locks, int lockFail, int fmtRej, int blocks, int applied, int seq, int flags, int perr)
          { var b = new byte[64]; void W(int slot, int v) => BitConverter.GetBytes(v).CopyTo(b, slot * 4);
            W(0, magic); W(1, 1); W(2, instances); W(3, locks > 0 ? 1 : 0); W(4, locks); W(5, lockFail); W(6, fmtRej); W(7, blocks); W(8, applied); W(9, seq); W(10, flags); W(11, perr); W(12, 48000); W(13, 2); W(14, 1234); return b; }
          T.Check("Heartbeat with wrong magic = not loaded", ApoRuntime.Parse(Blob(0x1234, 1, 1, 0, 0, 5, 1, 1, 1, 0)).Verdict == ApoVerdict.NotLoaded);
          T.Check("Short heartbeat = not loaded", ApoRuntime.Parse(new byte[10]).Verdict == ApoVerdict.NotLoaded);
          T.Check("Loaded, locked, processing, settings received = Working", ApoRuntime.Parse(Blob(ApoRuntime.Magic, 1, 1, 0, 0, 500, 2, 7, 1, 0)).Verdict == ApoVerdict.Working);
          T.Check("Fields parsed at the right offsets", ApoRuntime.Parse(Blob(ApoRuntime.Magic, 3, 4, 0, 0, 500, 2, 7, 5, 0)) is { Instances: 3, TotalLocks: 4, ProcessBlocks: 500, ParamsApplied: 2, ParamsSeq: 7, ParamsFlags: 5, SampleRate: 48000, Channels: 2, Pid: 1234 });
          T.Check("Locked but no audio yet", ApoRuntime.Parse(Blob(ApoRuntime.Magic, 1, 1, 0, 0, 0, 0, 0, 0, 0)).Verdict == ApoVerdict.NoAudioYet);
          T.Check("Lock refused = LockFailed", ApoRuntime.Parse(Blob(ApoRuntime.Magic, 1, 0, 2, 0, 0, 0, 0, 0, 0)).Verdict == ApoVerdict.LockFailed);
          T.Check("Formats refused = FormatRejected", ApoRuntime.Parse(Blob(ApoRuntime.Magic, 1, 0, 0, 3, 0, 0, 0, 0, 0)).Verdict == ApoVerdict.FormatRejected);
          T.Check("Processing but settings file unreadable", ApoRuntime.Parse(Blob(ApoRuntime.Magic, 1, 1, 0, 0, 90, 0, 0, 0, 5)).Verdict == ApoVerdict.SettingsUnreadable);
          T.Check("Processing but nothing received (no error)", ApoRuntime.Parse(Blob(ApoRuntime.Magic, 1, 1, 0, 0, 90, 0, 0, 0, 0)).Verdict == ApoVerdict.SettingsNotReceived); }

        // ---- device names ----
        T.Check("Device name: description + adapter", AudioDeviceManager.ComposeName("Speakers", "Realtek Audio") == "Speakers (Realtek Audio)");
        T.Check("Device name: only description", AudioDeviceManager.ComposeName("Headphones", null) == "Headphones" && AudioDeviceManager.ComposeName("Headphones", " ") == "Headphones");
        T.Check("Device name: nothing known -> null (caller shows id)", AudioDeviceManager.ComposeName(null, null) == null);

        // ---- settings hand-off failure is surfaced ----
        { var (e, a, fx, hk, _) = Make(); fx.Fail = true; e.Flush();
          T.Check("Failed settings hand-off is recorded for the UI", e.LastFxError == "disk full");
          fx.Fail = false; e.Flush(); T.Check("Recovered hand-off clears the error", e.LastFxError == null); }

        // ---- every string has both languages (re-check after additions) ----
        // ---- deep-check report parsing ----
        { var d = DeepCheck.Parse("== Harmoni deep check ==\r\nCOM=ok\r\naudiodg pid 4: 80 modules, HarmoniApo.dll IS LOADED\r\nRESULT=loaded\r\n");
          T.Check("Deep check: loaded + COM ok", d.Result == "loaded" && d.ComOk);
          var n = DeepCheck.Parse("COM=ok\nRESULT=notloaded\n"); T.Check("Deep check: engine running but processor not loaded", n.Result == "notloaded" && n.ComOk);
          var f = DeepCheck.Parse("COM=fail:LoadLibrary error 126\nRESULT=noaudiodg\n"); T.Check("Deep check: COM failure carries its reason", !f.ComOk && f.ComDetail == "LoadLibrary error 126" && f.Result == "noaudiodg");
          T.Check("Deep check: garbage -> unknown, not a false success", DeepCheck.Parse("hello").Result == "unknown" && !DeepCheck.Parse("hello").ComOk); }
        // ---- text shown for objects in selection boxes ----
        T.Check("Device and profile objects display as their name (not a record dump)", new AudioDevice("id1", "Speakers", false).ToString() == "Speakers" && new Profile { Name = "Game" }.ToString() == "Game");

        // ---- localization completeness ----
        { var missing = Strings.All.Where(kv => string.IsNullOrWhiteSpace(kv.Value.En) || string.IsNullOrWhiteSpace(kv.Value.Tr)).Select(kv => kv.Key).ToList();
          T.Check("Every string exists in English AND Turkish", missing.Count == 0, string.Join(",", missing));
          var fmtBad = Strings.All.Where(kv => System.Text.RegularExpressions.Regex.Matches(kv.Value.En, @"\{\d\}").Count != System.Text.RegularExpressions.Regex.Matches(kv.Value.Tr, @"\{\d\}").Count).Select(kv => kv.Key).ToList();
          T.Check("Placeholders match between languages", fmtBad.Count == 0, string.Join(",", fmtBad)); }

        Console.WriteLine($"\n{T.Total - T.Fails}/{T.Total} passed");
        return T.Fails == 0 ? 0 : 1;
    }
}
