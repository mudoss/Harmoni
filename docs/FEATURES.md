# Harmoni - SoundSwitch checklist and honest status

Reference inspected: https://github.com/Belphemur/SoundSwitch (README, audio interop sources, docs on sleep/resume and hotkeys).
Harmoni is an independent implementation; no SoundSwitch code was copied.

| SoundSwitch capability | Harmoni | Notes |
|---|---|---|
| Cycle playback devices (hotkey) | Yes | Default Ctrl+Alt+F11. Choose which devices take part. |
| Cycle recording devices (hotkey) | Yes | Default Ctrl+Alt+F7. |
| Tray icon double-click action | Yes | Next device / next profile / open window (configurable). |
| Tray menu: devices, profiles | Yes | Rebuilt from live data each time it opens. |
| Default communication device | Yes | Profiles store a playback "communication" device. Recording uses one device for all roles. |
| Only enabled / connected devices listed | Yes | Disabled, unplugged and not-present devices are hidden. |
| Profiles with hotkeys | Yes | Create, rename, duplicate, delete, import, export. |
| Per-profile volume / mic volume | Yes | |
| Per-application audio routing | Yes, where Windows allows | Uses Windows' per-app device preference. If this Windows build is not recognised the page says so and nothing is attempted. |
| Banner notification (configurable) | Yes | Position, size, opacity, duration, per-event switches. |
| Start with Windows | Yes | Per-user Run entry, optional hidden start. |
| Import / export configuration | Yes | Whole configuration or single profiles; files are validated and clamped. |
| Device disconnect / reconnect | Yes | Missing devices are reported as warnings, never as success. |
| Sleep / wake reliability | Yes | After resume and unlock: hotkeys re-registered, device enumerator reconnected, optional restore of the active profile's devices. Blocked hotkeys are retried every 30 s. |
| Diagnostics and logs | Yes | Diagnostics page, rolling log files (7 days), setup log. |
| Turkish / English, follows Windows language | Yes | |
| Windows 10 and 11 | Yes | Selectable Windows 10 / Windows 11 look, light/dark follows Windows, accent colour follows Windows. |

## Deliberately NOT included

* **Automatic triggers** (application, window, Steam, UWP, startup, "device changed" forcing): your requirement is manual-only profile switching.
* Command line interface, auto-updater, notification sounds, Windows toast notifications, separate "recording communication" device: not requested, not implemented.

## Harmoni's own audio processing

* **Deep check (administrator)** (Diagnostics page): plays a quiet sound and inspects the Windows audio engine process to say definitively whether Harmoni's processor is loaded there.
* **Alternative method (GFX)** (Equalizer page): registers the processor in Windows' older global-effect slot instead of the stream-effect slot, for devices where Windows skips the default one.
* **Test now** (Equalizer page): plays a very quiet tone and reads what the processor reports from inside the Windows audio engine, then tells you in plain words whether it is really processing audio, and if not, why.

* 10-band EQ (32 Hz - 16 kHz, -12..+12 dB), Surround Virtualizer, Volume Leveler (both off by default), look-ahead limiter.
* Implemented as a native Windows APO (Audio Processing Object) inside the Windows audio engine: no virtual audio devices, no external software.
* **Windows requirement:** an APO that is not signed by Microsoft only loads when Windows' "protected audio" setting is off. The installer step turns it off (administrator, one time), attaches Harmoni to your playback devices, and restarts the Windows Audio service. Every changed value is backed up and restored on removal.
* Some audio drivers re-register their own effects when a device is re-plugged or the driver is updated; use "Repair / re-attach" on the Equalizer page if that happens.
