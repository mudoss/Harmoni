using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Harmoni.Core;

public sealed class EqSettings
{
    public bool Enabled { get; set; }
    public double[] Gains { get; set; } = new double[10];
    public EqSettings Clone() => new() { Enabled = Enabled, Gains = (double[])Gains.Clone() };
}

public sealed class EffectSettings
{
    public bool Enabled { get; set; }
    public EffectSettings Clone() => new() { Enabled = Enabled };
}

public sealed class AppRoute
{
    public string Process { get; set; } = "";        // e.g. "spotify" (no .exe)
    public string? PlaybackDeviceId { get; set; }
    public string? RecordingDeviceId { get; set; }
    public AppRoute Clone() => new() { Process = Process, PlaybackDeviceId = PlaybackDeviceId, RecordingDeviceId = RecordingDeviceId };
}

/// <summary>Picture shown for a profile. Auto picks one from the profile and device names.</summary>
public enum ProfileIcon { Auto = 0, Speaker = 1, Headphones = 2, Headset = 3 }

public static class ProfileIcons
{
    /// <summary>The first name that contains a known word wins (profile name before device name); otherwise a speaker.</summary>
    public static ProfileIcon Guess(params string?[] names)
    {
        foreach (var name in names)
        {
            if (name == null) continue;
            bool Has(string w) => name.Contains(w, StringComparison.OrdinalIgnoreCase);
            if (Has("headset") || Has("razer")) return ProfileIcon.Headset;
            if (Has("headphone") || Has("kulakl")) return ProfileIcon.Headphones;
            if (Has("speaker") || Has("hoparl")) return ProfileIcon.Speaker;
        }
        return ProfileIcon.Speaker;
    }
}

public sealed class Profile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Profile";
    public string? PlaybackDeviceId { get; set; }          // null = leave unchanged
    public string? RecordingDeviceId { get; set; }
    public string? CommunicationDeviceId { get; set; }     // playback device for the "communications" role
    public int PlaybackVolume { get; set; } = 50;          // 0..100
    public int MicVolume { get; set; } = 100;
    public EqSettings Eq { get; set; } = new();
    public EffectSettings Surround { get; set; } = new();  // OFF by default
    public EffectSettings Leveler { get; set; } = new();   // OFF by default
    public HotkeyBinding? Hotkey { get; set; }
    public ProfileIcon Icon { get; set; } = ProfileIcon.Auto;
    public List<AppRoute> AppRoutes { get; set; } = new();

    public override string ToString() => Name;

    public Profile Clone() => new()
    {
        Id = Id, Name = Name, PlaybackDeviceId = PlaybackDeviceId, RecordingDeviceId = RecordingDeviceId,
        CommunicationDeviceId = CommunicationDeviceId, PlaybackVolume = PlaybackVolume, MicVolume = MicVolume,
        Eq = Eq.Clone(), Surround = Surround.Clone(), Leveler = Leveler.Clone(), Hotkey = Hotkey, Icon = Icon,
        AppRoutes = AppRoutes.Select(r => r.Clone()).ToList()
    };

    /// <summary>Clamp everything into valid ranges (used after load/import so bad files can never produce bad audio).</summary>
    public void Sanitize()
    {
        if (string.IsNullOrWhiteSpace(Name)) Name = "Profile";
        if (Name.Length > 60) Name = Name.Substring(0, 60);
        PlaybackVolume = Math.Clamp(PlaybackVolume, 0, 100);
        MicVolume = Math.Clamp(MicVolume, 0, 100);
        Eq ??= new EqSettings(); Surround ??= new EffectSettings(); Leveler ??= new EffectSettings(); AppRoutes ??= new();
        var g = new double[10];
        for (int i = 0; i < 10 && Eq.Gains != null && i < Eq.Gains.Length; i++)
            g[i] = double.IsFinite(Eq.Gains[i]) ? Math.Clamp(Eq.Gains[i], -12.0, 12.0) : 0.0;
        Eq.Gains = g;
        if (Hotkey != null && !Hotkey.IsValid) Hotkey = null;
        if (!Enum.IsDefined(Icon)) Icon = ProfileIcon.Auto;      // a hand-edited or newer file must not break the icon list
        AppRoutes = AppRoutes.Where(r => !string.IsNullOrWhiteSpace(r.Process)).ToList();
    }
}


public sealed class NotificationSettings
{
    public bool Enabled { get; set; } = true;
    public int DurationMs { get; set; } = 1800;                 // 800..6000
    public string Position { get; set; } = "BottomCenter";      // TopLeft TopCenter TopRight BottomLeft BottomCenter BottomRight
    public double Opacity { get; set; } = 0.95;                 // 0.3..1
    public double Scale { get; set; } = 1.0;                    // 0.8..1.6
    public bool OnDeviceSwitch { get; set; } = true;
    public bool OnProfileSwitch { get; set; } = true;
}

public sealed class AppSettings
{
    public int Version { get; set; } = 1;
    public string Language { get; set; } = "auto";              // auto | tr | en
    public string Theme { get; set; } = "system";               // system | light | dark
    public string Style { get; set; } = "auto";                 // auto | win10 | win11
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; } = true;            // only matters when launched at logon (--background)
    public NotificationSettings Notifications { get; set; } = new();
    public HotkeyBinding? HotkeyCyclePlayback { get; set; } = new(HotkeyBinding.Ctrl | HotkeyBinding.Alt, 0x7A);   // Ctrl+Alt+F11
    public HotkeyBinding? HotkeyCycleRecording { get; set; } = new(HotkeyBinding.Ctrl | HotkeyBinding.Alt, 0x76);  // Ctrl+Alt+F7
    public List<string> CyclePlaybackIds { get; set; } = new();  // empty = all active devices
    public List<string> CycleRecordingIds { get; set; } = new();
    public Guid? ActiveProfileId { get; set; }
    public bool BuiltInProfilesAdded { get; set; }                // seeded once, so deleted presets stay deleted
    public bool FullProtection { get; set; }                     // false = "higher volume" EQ mode, true = full headroom
    public bool ReapplyAfterWake { get; set; } = true;

    public void Sanitize()
    {
        Notifications ??= new();
        Notifications.DurationMs = Math.Clamp(Notifications.DurationMs, 800, 6000);
        Notifications.Opacity = double.IsFinite(Notifications.Opacity) ? Math.Clamp(Notifications.Opacity, 0.3, 1.0) : 0.95;
        Notifications.Scale = double.IsFinite(Notifications.Scale) ? Math.Clamp(Notifications.Scale, 0.8, 1.6) : 1.0;
        var pos = new[] { "TopLeft", "TopCenter", "TopRight", "BottomLeft", "BottomCenter", "BottomRight" };
        if (!pos.Contains(Notifications.Position)) Notifications.Position = "BottomCenter";
        if (!new[] { "auto", "tr", "en" }.Contains(Language)) Language = "auto";
        if (!new[] { "system", "light", "dark" }.Contains(Theme)) Theme = "system";
        if (!new[] { "auto", "win10", "win11" }.Contains(Style)) Style = "auto";
        CyclePlaybackIds ??= new(); CycleRecordingIds ??= new();
        if (HotkeyCyclePlayback != null && !HotkeyCyclePlayback.IsValid) HotkeyCyclePlayback = null;
        if (HotkeyCycleRecording != null && !HotkeyCycleRecording.IsValid) HotkeyCycleRecording = null;
    }
}

public sealed class ConfigBundle
{
    public int Version { get; set; } = 1;
    public string App { get; set; } = "Harmoni";
    public AppSettings Settings { get; set; } = new();
    public List<Profile> Profiles { get; set; } = new();
}

public sealed record AudioDevice(string Id, string Name, bool IsCapture)
{
    /// <summary>Anything that shows the object as text (for example a ComboBox's selected item) shows the name, never the record dump.</summary>
    public override string ToString() => Name;
}
