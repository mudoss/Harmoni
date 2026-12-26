using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Harmoni.Core;

public enum NoticeKind { Device, Profile, Warning }
public sealed record Notice(string Title, string Text, NoticeKind Kind, ProfileIcon Icon = ProfileIcon.Speaker);

public sealed class ApplyResult
{
    public List<string> Warnings { get; } = new();
    public bool Ok => Warnings.Count == 0;
    internal void Warn(string m) { Warnings.Add(m); Log.Warn("Profile apply: " + m); }
}

/// <summary>
/// All behaviour of Harmoni that is not pixels: profiles, device cycling, effects publishing, hotkeys,
/// sleep/wake recovery. The UI only calls this and listens to <see cref="StateChanged"/> / <see cref="NoticeRaised"/>.
/// </summary>
public sealed class HarmoniEngine : IDisposable
{
    public const int HkCyclePlayback = 1, HkCycleRecording = 2, HkProfileBase = 100;

    private readonly IAudioBackend _audio;
    private readonly ConfigStore _store;
    private readonly IEffectsSink _fx;
    private readonly IHotkeyRegistrar? _hotkeys;
    private readonly AppRouting? _routing;
    private readonly SynchronizationContext? _ui;
    private readonly object _gate = new();
    private readonly Dictionary<int, Guid> _profileHotkeys = new();
    private Timer? _saveTimer, _fxTimer;
    private bool _disposed;

    public ConfigBundle Config { get; private set; }
    public AppSettings Settings => Config.Settings;
    public List<Profile> Profiles => Config.Profiles;
    public Profile Active => Profiles.First(p => p.Id == Settings.ActiveProfileId);
    public IAudioBackend Audio => _audio;
    public AppRouting? Routing => _routing;
    public int ResumeDelayMs { get; set; } = 2500;
    public Func<bool>? ApoActive { get; set; }
    /// <summary>Why the last attempt to hand EQ/effect settings to the audio processor failed (null = fine).</summary>
    public string? LastFxError { get; private set; }

    public event Action<Notice>? NoticeRaised;
    public event Action? StateChanged;

    public HarmoniEngine(IAudioBackend audio, ConfigStore store, IEffectsSink fx, IHotkeyRegistrar? hotkeys = null, AppRouting? routing = null, SynchronizationContext? uiContext = null)
    {
        _audio = audio; _store = store; _fx = fx; _hotkeys = hotkeys; _routing = routing;
        _ui = uiContext ?? SynchronizationContext.Current;
        Config = store.Load();
        Loc.Instance.SetLanguage(Settings.Language);
        _audio.DevicesChanged += () => RaiseState();
        if (_hotkeys != null) _hotkeys.Pressed += OnHotkey;
    }

    /// <summary>Call once after the UI exists. Restores the active profile's effects; devices are never changed at startup.</summary>
    public void Start()
    {
        PublishEffects();
        RegisterHotkeys();
    }

    // ---------------- events ----------------
    private void Post(Action a) { if (_ui != null) _ui.Post(_ => a(), null); else a(); }
    private void RaiseState() => Post(() => StateChanged?.Invoke());
    public void RaiseStateForUi() => RaiseState();

    private void Emit(string title, string text, NoticeKind kind, ProfileIcon? icon = null)
    {
        var n = Settings.Notifications;
        if (!n.Enabled) return;
        if (kind == NoticeKind.Device && !n.OnDeviceSwitch) return;
        if (kind == NoticeKind.Profile && !n.OnProfileSwitch) return;
        Post(() => NoticeRaised?.Invoke(new Notice(title, text, kind, icon ?? ProfileIcons.Guess(text))));
    }

    /// <summary>The icon chosen for the profile, or a guess from its name and playback device.</summary>
    public ProfileIcon IconFor(Profile p) =>
        p.Icon != ProfileIcon.Auto ? p.Icon
        : ProfileIcons.Guess(p.Name, _audio.GetDevices(false).FirstOrDefault(d => d.Id == p.PlaybackDeviceId)?.Name);

    // ---------------- persistence ----------------
    public void SaveSoon()
    {
        lock (_gate) { if (_disposed) return; _saveTimer?.Dispose(); _saveTimer = new Timer(_ => SaveNow(), null, 400, Timeout.Infinite); }
    }
    public void SaveNow()
    {
        lock (_gate) { try { _store.Save(Config); } catch (Exception e) { Log.Error("Saving configuration", e); } }
    }

    // ---------------- effects ----------------
    private void PublishEffects()
    {
        bool changed;
        lock (_gate)
        {
            bool ok = _fx.Write(Active, Settings.FullProtection);
            var err = ok ? null : (_fx.LastError ?? "unknown error");
            changed = err != LastFxError; LastFxError = err;
            if (!ok) Log.Warn("Effects not published: " + err);
        }
        if (changed) RaiseState();
    }

    /// <summary>Edits the ACTIVE profile (EQ, effects, volumes...), publishes to the audio processor (coalesced) and saves.</summary>
    public void UpdateActive(Action<Profile> mutate, bool effectsChanged = true)
    {
        lock (_gate)
        {
            mutate(Active); Active.Sanitize();
            if (effectsChanged)
            {
                _fxTimer?.Dispose();
                _fxTimer = new Timer(_ => PublishEffects(), null, 40, Timeout.Infinite);   // smooth dragging without flooding the file
            }
        }
        SaveSoon();
    }

    public void SetFullProtection(bool full) { lock (_gate) Settings.FullProtection = full; PublishEffects(); SaveSoon(); RaiseState(); }

    /// <summary>Writes pending changes immediately (tests and shutdown).</summary>
    public void Flush() { lock (_gate) { _fxTimer?.Dispose(); _fxTimer = null; _saveTimer?.Dispose(); _saveTimer = null; } PublishEffects(); SaveNow(); }

    // ---------------- profiles ----------------
    public ApplyResult SwitchProfile(Guid id, bool announce = true)
    {
        ApplyResult res; Profile p;
        lock (_gate)
        {
            p = Profiles.FirstOrDefault(x => x.Id == id) ?? throw new ArgumentException("unknown profile");
            Settings.ActiveProfileId = id;
            res = ApplyProfile(p);
        }
        SaveSoon(); RaiseState();
        if (announce)
        {
            if (res.Ok) Emit(p.Name, p.Name, NoticeKind.Profile, IconFor(p));
            else Emit(p.Name, p.Name + "\n" + res.Warnings[0], NoticeKind.Warning, IconFor(p));
        }
        return res;
    }


    private ApplyResult ApplyProfile(Profile p)
    {
        var res = new ApplyResult();
        var play = _audio.GetDevices(false); var rec = _audio.GetDevices(true);

        string? playId = null;
        if (p.PlaybackDeviceId != null || p.CommunicationDeviceId != null)
        {
            string? main = p.PlaybackDeviceId;
            if (main != null && play.All(d => d.Id != main)) { res.Warn(Loc.F("warn.device.missing", Loc.T("word.playback"))); main = null; }
            string? comm = p.CommunicationDeviceId;
            if (comm != null && play.All(d => d.Id != comm)) { res.Warn(Loc.F("warn.device.missing", Loc.T("word.communication"))); comm = null; }
            main ??= comm != null ? _audio.GetDefaultId(false) : null;
            if (main != null)
            {
                if (_audio.SetDefaultPlayback(main, comm)) playId = main; else res.Warn(Loc.F("warn.set.failed", Loc.T("word.playback")));
            }
        }

        string? recId = null;
        if (p.RecordingDeviceId != null)
        {
            if (rec.Any(d => d.Id == p.RecordingDeviceId))
            {
                if (_audio.SetDefaultRecording(p.RecordingDeviceId)) recId = p.RecordingDeviceId; else res.Warn(Loc.F("warn.set.failed", Loc.T("word.recording")));
            }
            else res.Warn(Loc.F("warn.device.missing", Loc.T("word.recording")));
        }

        playId ??= _audio.GetDefaultId(false);
        recId ??= _audio.GetDefaultId(true);
        if (playId != null && !_audio.SetVolume(playId, p.PlaybackVolume)) res.Warn(Loc.F("warn.set.failed", Loc.T("word.volume")));
        if (recId != null && !_audio.SetVolume(recId, p.MicVolume)) res.Warn(Loc.F("warn.set.failed", Loc.T("word.micvolume")));

        if (!_fx.Write(p, Settings.FullProtection)) res.Warn(Loc.F("warn.fx.write", _fx.LastError ?? "?"));
        else if ((p.Eq.Enabled || p.Surround.Enabled || p.Leveler.Enabled) && ApoActive != null && !ApoActive()) res.Warn(Loc.T("warn.fx.inactive"));

        if (p.AppRoutes.Count > 0)
        {
            if (_routing == null || !_routing.Supported) res.Warn(Loc.T("warn.routing.unsupported"));
            else _routing.Apply(p.AppRoutes);
        }
        return res;
    }

    /// <summary>Adds the ready-made EQ profiles once. Devices stay unchanged; volumes are taken from the current system state.</summary>
    public void AddBuiltInProfiles()
    {
        lock (_gate)
        {
            if (Settings.BuiltInProfilesAdded) return;
            Add("Razer", true, 4.5, 4.5, 4, 4, 4, 4.5, 5, 9.5, 12, 10);
            Add("Dark Realtek", false, -6, -5.5, 4.5, 4.5, 0, 4.5, 3.5, 6.5, 10, 8);
            Settings.BuiltInProfilesAdded = true;
        }
        SaveSoon(); RaiseState();

        void Add(string name, bool surround, params double[] gains)
        {
            if (Profiles.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))) return;
            var p = new Profile { Name = name };
            CaptureInto(p);
            p.PlaybackDeviceId = p.RecordingDeviceId = p.CommunicationDeviceId = null;
            p.Eq.Enabled = true; p.Eq.Gains = gains;
            p.Surround.Enabled = surround; p.Leveler.Enabled = true;
            Profiles.Add(p);
        }
    }

    public Profile AddProfile(string name, bool fromCurrentState)
    {
        lock (_gate)
        {
            var p = new Profile { Name = UniqueName(name) };
            if (fromCurrentState) CaptureInto(p);
            Profiles.Add(p); p.Sanitize();
            SaveSoon(); RaiseState(); return p;
        }
    }

    /// <summary>Edits any profile (not only the active one). Re-registers hotkeys when asked.</summary>
    public void EditProfile(Guid id, Action<Profile> mutate, bool hotkeysChanged = false, bool raiseState = true)
    {
        lock (_gate) { var p = Profiles.First(x => x.Id == id); mutate(p); p.Sanitize(); }
        if (hotkeysChanged) RegisterHotkeys();
        SaveSoon(); if (raiseState) RaiseState();
    }

    /// <summary>Edits application settings, saves, and optionally re-registers hotkeys / refreshes the UI.</summary>
    public void EditSettings(Action<AppSettings> mutate, bool hotkeysChanged = false, bool raiseState = true)
    {
        lock (_gate) { mutate(Settings); Settings.Sanitize(); }
        if (hotkeysChanged) RegisterHotkeys();
        SaveSoon(); if (raiseState) RaiseState();
    }

    /// <summary>Shows a sample notification using the current notification settings (ignores the per-category switches).</summary>
    public void TestNotification() => Post(() => NoticeRaised?.Invoke(new Notice(Active.Name, Active.Name, NoticeKind.Profile, IconFor(Active))));

    public Profile DuplicateProfile(Guid id)
    {
        lock (_gate)
        {
            var src = Profiles.First(x => x.Id == id); var c = src.Clone();
            c.Id = Guid.NewGuid(); c.Name = UniqueName(src.Name); c.Hotkey = null;   // never two profiles on one hotkey
            Profiles.Add(c); SaveSoon(); RaiseState(); return c;
        }
    }

    public void RenameProfile(Guid id, string name)
    {
        lock (_gate) { var p = Profiles.First(x => x.Id == id); p.Name = name; p.Sanitize(); }
        SaveSoon(); RaiseState();
    }

    /// <summary>Deletes a profile. The last remaining profile cannot be deleted.</summary>
    public bool DeleteProfile(Guid id)
    {
        lock (_gate)
        {
            if (Profiles.Count <= 1) return false;
            Profiles.RemoveAll(x => x.Id == id);
            if (Settings.ActiveProfileId == id) Settings.ActiveProfileId = Profiles[0].Id;
        }
        PublishEffects(); RegisterHotkeys(); SaveSoon(); RaiseState(); return true;
    }

    /// <summary>Snapshots the current system state (default devices, volumes) into the profile.</summary>
    public void CaptureInto(Profile p)
    {
        var play = _audio.GetDefaultId(false); var rec = _audio.GetDefaultId(true);
        p.PlaybackDeviceId = play; p.RecordingDeviceId = rec;
        p.CommunicationDeviceId = _audio.GetDefaultId(false, true) is { } c && c != play ? c : null;
        if (play != null && _audio.GetVolume(play) is { } v) p.PlaybackVolume = v;
        if (rec != null && _audio.GetVolume(rec) is { } mv) p.MicVolume = mv;
    }

    public void UpdateProfileFromCurrent(Guid id) { lock (_gate) CaptureInto(Profiles.First(x => x.Id == id)); SaveSoon(); RaiseState(); }

    public List<Profile> ImportProfiles(string path)
    {
        var imported = ConfigStore.ImportProfiles(path, Profiles);
        lock (_gate) Profiles.AddRange(imported);
        SaveSoon(); RegisterHotkeys(); RaiseState(); return imported;
    }

    public void ReplaceConfig(ConfigBundle b)
    {
        lock (_gate) { Config = ConfigStore.Normalize(b); }
        Loc.Instance.SetLanguage(Settings.Language);
        PublishEffects(); RegisterHotkeys(); SaveNow(); RaiseState();
    }

    private string UniqueName(string name)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Profile" : name.Trim();
        var baseName = name; int n = 2;
        while (Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))) name = $"{baseName} ({n++})";
        return name;
    }

    // ---------------- device cycling ----------------
    public void CycleDevices(bool capture)
    {
        string? newName = null;
        lock (_gate)
        {
            var all = _audio.GetDevices(capture);
            var wanted = capture ? Settings.CycleRecordingIds : Settings.CyclePlaybackIds;
            var list = wanted.Count == 0 ? all.ToList() : all.Where(d => wanted.Contains(d.Id)).ToList();
            if (list.Count == 0) { Emit("Harmoni", Loc.F("notice.nodevices", Loc.T(capture ? "word.recording" : "word.playback")), NoticeKind.Warning); return; }
            var cur = _audio.GetDefaultId(capture);
            int idx = list.FindIndex(d => d.Id == cur);
            var next = list[(idx + 1) % list.Count];                 // idx == -1 (current not in list) -> first device
            if (list.Count == 1 && next.Id == cur) { Emit("Harmoni", Loc.F("notice.nodevices", Loc.T(capture ? "word.recording" : "word.playback")), NoticeKind.Warning); return; }
            bool ok = capture ? _audio.SetDefaultRecording(next.Id) : _audio.SetDefaultPlayback(next.Id, null);
            if (!ok) { Emit("Harmoni", Loc.F("warn.set.failed", next.Name), NoticeKind.Warning); return; }
            newName = next.Name;
        }
        RaiseState();
        Emit(Loc.T(capture ? "word.recording" : "word.playback"), newName!, NoticeKind.Device);
    }

    public bool SetDefaultFromUi(bool capture, string id)
    {
        bool ok;
        lock (_gate)
        {
            var comm = !capture ? Active.CommunicationDeviceId : null;
            ok = capture ? _audio.SetDefaultRecording(id) : _audio.SetDefaultPlayback(id, comm);
            if (ok) { if (capture) Active.RecordingDeviceId = id; else Active.PlaybackDeviceId = id; }
        }
        if (ok) { SaveSoon(); RaiseState(); }
        return ok;
    }

    // ---------------- volume & microphone ----------------
    public bool SetPlaybackVolume(int percent)
    {
        string? id = _audio.GetDefaultId(false);
        if (id == null || !_audio.SetVolume(id, percent)) return false;
        UpdateActive(p => p.PlaybackVolume = Math.Clamp(percent, 0, 100), false); return true;
    }

    public bool SetMicVolume(int percent)
    {
        string? id = _audio.GetDefaultId(true);
        if (id == null || !_audio.SetVolume(id, percent)) return false;
        UpdateActive(p => p.MicVolume = Math.Clamp(percent, 0, 100), false); return true;
    }

    // ---------------- hotkeys ----------------
    public readonly List<string> HotkeyProblems = new();

    public void RegisterHotkeys()
    {
        if (_hotkeys == null) return;
        lock (_gate)
        {
            _hotkeys.UnregisterAll(); _profileHotkeys.Clear(); HotkeyProblems.Clear();
            var used = new Dictionary<string, string>();
            void Reg(int id, HotkeyBinding? b, string what)
            {
                if (b == null) return;
                var key = b.ToString();
                if (used.TryGetValue(key, out var other)) { HotkeyProblems.Add($"{key}: used by both \"{other}\" and \"{what}\" (second one disabled)"); return; }
                used[key] = what;
                if (!_hotkeys.Register(id, b)) HotkeyProblems.Add($"{key} ({what}): could not be registered, probably used by another program");
            }
            Reg(HkCyclePlayback, Settings.HotkeyCyclePlayback, "Cycle playback devices");
            Reg(HkCycleRecording, Settings.HotkeyCycleRecording, "Cycle recording devices");
            for (int i = 0; i < Profiles.Count; i++)
            {
                _profileHotkeys[HkProfileBase + i] = Profiles[i].Id;
                Reg(HkProfileBase + i, Profiles[i].Hotkey, "Profile " + Profiles[i].Name);
            }
        }
    }

    private void OnHotkey(int id)
    {
        // Hotkeys fire on the UI thread; audio work runs on the pool so a slow driver never freezes the window.
        Task.Run(() =>
        {
            try
            {
                if (id == HkCyclePlayback) CycleDevices(false);
                else if (id == HkCycleRecording) CycleDevices(true);
                else if (TryProfileForHotkey(id, out var pid)) SwitchProfile(pid);
            }
            catch (Exception e) { Log.Error($"Hotkey {id}", e); }
        });
    }

    /// <summary>For tests: simulate a hotkey press synchronously.</summary>
    public void PressHotkeyForTest(int id)
    {
        if (id == HkCyclePlayback) CycleDevices(false);
        else if (id == HkCycleRecording) CycleDevices(true);
        else if (TryProfileForHotkey(id, out var pid)) SwitchProfile(pid);
    }

    // the table is rebuilt on the UI thread while hotkeys arrive on pool threads
    private bool TryProfileForHotkey(int id, out Guid pid) { lock (_gate) return _profileHotkeys.TryGetValue(id, out pid); }

    // ---------------- sleep / wake ----------------
    public void OnSystemResumed()
    {
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(ResumeDelayMs);                       // let devices (Bluetooth, USB, HDMI) come back first
                Log.Info("Resume: refreshing audio, hotkeys and profile");
                (_audio as AudioDeviceManager)?.Reconnect();
                if (_hotkeys != null) Post(() => _hotkeys.ReregisterAll());   // RegisterHotKey must run on the window's own thread
                if (Settings.ReapplyAfterWake)
                {
                    lock (_gate)
                    {
                        var p = Active;
                        var play = _audio.GetDevices(false); var rec = _audio.GetDevices(true);
                        if (p.PlaybackDeviceId != null && play.Any(d => d.Id == p.PlaybackDeviceId) && _audio.GetDefaultId(false) != p.PlaybackDeviceId) _audio.SetDefaultPlayback(p.PlaybackDeviceId, p.CommunicationDeviceId);
                        if (p.RecordingDeviceId != null && rec.Any(d => d.Id == p.RecordingDeviceId) && _audio.GetDefaultId(true) != p.RecordingDeviceId) _audio.SetDefaultRecording(p.RecordingDeviceId);
                        _fx.Write(p, Settings.FullProtection);
                    }
                }
                RaiseState();
            }
            catch (Exception e) { Log.Error("Resume handling", e); }
        });
    }

    public void OnSessionUnlocked() { try { if (_hotkeys != null) Post(() => _hotkeys.ReregisterAll()); Log.Info("Session unlocked: hotkeys re-registered"); } catch (Exception e) { Log.Error("Unlock handling", e); } }

    /// <summary>Called by a slow timer: retries hotkeys that were blocked at registration time.</summary>
    public void MaintenanceTick() { try { if (_hotkeys != null && _hotkeys.Failures.Count > 0 && _hotkeys.RetryFailed() > 0) { Log.Info("Hotkeys recovered"); RaiseState(); } } catch (Exception e) { Log.Error("Maintenance", e); } }

    // ---------------- diagnostics ----------------
    public string BuildDiagnostics(ApoStatus? apo, ApoRuntime? runtime = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Harmoni diagnostics  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Windows {Environment.OSVersion.Version}  64-bit={Environment.Is64BitProcess}  language={Loc.Instance.Language}");
        sb.AppendLine(apo == null ? "Audio processor: (not checked)" :
            $"Audio processor: tool={apo.ToolFound} registered={apo.Registered} protectedAudioDG-disabled={apo.ProtectionDisabled} devices={apo.Devices} attached={apo.Attached} active={apo.Active}" + (apo.Error != null ? " error=" + apo.Error : ""));
        sb.AppendLine("Processor runtime: " + (runtime == null ? "(not checked; use 'Test now' on the Equalizer page while audio plays)" : runtime.Describe()));
        sb.AppendLine("Settings hand-off: " + (LastFxError == null ? "ok" : "FAILED - " + LastFxError));
        sb.AppendLine($"Per-app routing: {(_routing == null ? "n/a" : _routing.Supported ? "supported" : "unsupported - " + _routing.UnsupportedReason)}");
        foreach (var cap in new[] { false, true })
        {
            sb.AppendLine(cap ? "Recording devices:" : "Playback devices:");
            var def = _audio.GetDefaultId(cap);
            foreach (var d in _audio.GetDevices(cap)) sb.AppendLine($"  {(d.Id == def ? "*" : " ")} {d.Name}  [{d.Id}]");
        }
        sb.AppendLine($"Active profile: {Active.Name}   Profiles: {Profiles.Count}");
        sb.AppendLine("Hotkey problems: " + (HotkeyProblems.Count == 0 ? "none" : ""));
        foreach (var p in HotkeyProblems) sb.AppendLine("  " + p);
        if (_hotkeys != null) foreach (var f in _hotkeys.Failures) sb.AppendLine($"  failed id {f.Key}: Win32 error {f.Value}");
        sb.AppendLine("Recent log:");
        foreach (var l in Log.Recent(60)) sb.AppendLine("  " + l);
        return sb.ToString();
    }

    public void Dispose()
    {
        lock (_gate) { _disposed = true; _saveTimer?.Dispose(); _fxTimer?.Dispose(); }
        try { _store.Save(Config); } catch { }
        _hotkeys?.UnregisterAll();
    }
}
