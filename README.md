# Harmoni

**Harmoni** is a Windows 10/11 x64 audio control panel: SoundSwitch-style device / profile / hotkey management
**plus** its own system-wide 10-band equalizer, Surround Virtualizer and Volume Leveler, implemented as a
**native Windows APO** (Audio Processing Object) running inside the Windows audio engine — no virtual audio devices,
no third-party DSP, no background service.

![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D4)
![.NET](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4)
![C++](https://img.shields.io/badge/native-C%2B%2B%20APO-00599C)
![License](https://img.shields.io/badge/license-MIT-green)

## Screenshots

| Home | Equalizer & effects |
| --- | --- |
| ![Home](docs/screenshots/home.jpg) | ![Equalizer and effects](docs/screenshots/equalizer.jpg) |

## Features

### Devices, profiles and hotkeys

- **Switch playback / recording devices** with global hotkeys — default `Ctrl+Alt+F11` (playback) and `Ctrl+Alt+F7` (recording); choose which devices take part.
- **Profiles** remember the playback device, recording device, communication device, playback and microphone volume, the equalizer curve, both effects and a hotkey.
  Profiles only change when **you** switch them — by hotkey, from the tray or in the window. Never automatically.
- Create, rename, duplicate, delete, **import and export** profiles; save the current settings into a profile.
- **Per-application audio routing** where Windows allows it (Windows' own per-app device preference).
- **Tray icon** with a device and profile menu rebuilt from live data; double-click action is configurable (next device / next profile / open window).
- **Notification banner** on switch — position, size, opacity, duration and per-event switches.
- **Start with Windows** (per-user Run entry), optionally hidden in the tray.
- **Sleep / wake reliability** — hotkeys are re-registered and the device enumerator reconnects after resume and unlock; the active profile's devices can be restored; blocked hotkeys are retried every 30 s.
- Only **enabled and connected** devices are listed; unplugged devices are reported as warnings, never as success.

### Equalizer and effects (Harmoni's own audio processing)

- **10-band equalizer**, 32 Hz – 16 kHz, −12 … +12 dB per band, with a look-ahead limiter and optional full clipping protection.
- **Surround Virtualizer** and **Volume Leveler** (both off by default).
- Implemented as a **native Windows APO** (`HarmoniApo.dll`, C++) loaded by the Windows audio engine — no virtual sound card, no extra software.
- **Test now** plays a very quiet tone and reads back what the processor itself reports from inside the audio engine, then tells you in plain words whether it is processing audio — and if not, why.
- **Repair / re-attach** for when an audio driver re-registers its own effects after a re-plug or driver update.
- **Deep check (administrator)** on the Diagnostics page inspects the Windows audio engine process to say definitively whether the processor is loaded there.
- **Alternative method (GFX)** registers the processor in Windows' older global-effect slot for devices where Windows skips the default one.

### Look, language, data

- Light / dark theme following Windows, accent colour following Windows, selectable **Windows 10 / Windows 11** window style.
- **English and Turkish**, automatically following the Windows display language (switchable in Settings).
- **Diagnostics page** and rolling **log files** (7 days) in `%LOCALAPPDATA%\Harmoni\logs`.
- Configuration in `%APPDATA%\Harmoni\config.json` — written atomically; a corrupt file is moved aside to `config.json.bad` and defaults are used.

## Requirements

- Windows 10 or Windows 11, **x64**
- For the equalizer and effects: administrator rights once — the installer attaches the audio processor to your playback devices, turns off Windows' *protected audio* setting (required for audio processors not signed by Microsoft), and restarts the Windows Audio service. **Every changed value is backed up and restored on removal.**
- No .NET runtime needed: the app is published as a self-contained single-file EXE.

## Download

Grab the latest **`Harmoni-Setup.exe`** or the **`Harmoni.zip`** source package from the [Releases](https://github.com/mudoss/Harmoni/releases) page.

### Installer (`Harmoni-Setup.exe`)

- Installs to `C:\Program Files\Harmoni` (administrator), adds a Start menu shortcut and an optional desktop shortcut, and registers a clean uninstaller in *Apps & features*.
- Optional task **"Enable system-wide EQ and effects"** — installs the audio processor and restarts the Windows Audio service.
- Uninstalling removes the audio processor and restores the previous audio settings.

### Build the executables yourself

```bat
build.bat
```

`build.bat` needs internet the first time. It installs whatever is missing (.NET 8 SDK, Visual Studio Build Tools C++, Inno Setup) with `winget`, builds the native audio processor, runs the C++ and C# self-tests, and writes:

* `dist\Harmoni-Portable.exe` — single self-contained EXE, no .NET needed
* `dist\Harmoni-Setup.exe` — the installer

If a step fails, the script stops and shows the failing step. The same steps run on every push in GitHub Actions (`.github/workflows/build.yml`), which uploads `Harmoni-Portable.exe`, `Harmoni-Setup.exe` and the native binaries as artifacts.

## Usage

| Action | How |
| --- | --- |
| Cycle playback device | `Ctrl+Alt+F11` (configurable, *Hotkeys & devices* page) |
| Cycle recording device | `Ctrl+Alt+F7` (configurable) |
| Switch profile | Its own hotkey, the tray menu or the *Profiles* page |
| Equalizer and effects | *Equalizer & effects* page — sliders, effect toggles, *Test now*, *Repair / re-attach* |
| Start hidden | `Harmoni.exe --background` |
| Device / profile menu | Right-click the tray icon |

## Notes and limitations

- Harmoni is an independent implementation; the feature checklist against [SoundSwitch](https://github.com/Belphemur/SoundSwitch) is in [docs/FEATURES.md](docs/FEATURES.md). No SoundSwitch code was copied.
- **Not included on purpose:** automatic profile triggers (by application, window, Steam, startup …), command-line interface, auto-updater, notification sounds and Windows toast notifications.
- An APO that is not signed by Microsoft only loads when Windows' *protected audio* setting is off; the installer handles that and restores it on removal.
- Some audio drivers re-register their own effects when a device is re-plugged or the driver is updated — use **Repair / re-attach** on the *Equalizer & effects* page if the effects stop applying.
- After installing the audio processor, restart Windows once if you do not hear the effects right away.

## Project layout

| Path | Purpose |
| --- | --- |
| `native/` | The audio processor (`HarmoniApo.cpp`), its installer helper (`HarmoniApoSetup.cpp`), the DSP (`HarmoniDsp.h`), parameter file and tests; `build_native.bat` |
| `src/Harmoni.Core/` | Engine: devices, profiles, hotkeys, effects publishing, APO bridge, config store, logs, strings (unit-tested) |
| `src/Harmoni.App/` | WPF user interface, tray, toast banner, pages (Home, Equalizer, Profiles, Hotkeys & devices, Settings, Diagnostics) |
| `src/Harmoni.Tests/` | Self-tests for the core (run automatically by `build.bat` and CI) |
| `installer/Harmoni.iss` | Inno Setup 6 script |
| `docs/FEATURES.md` | SoundSwitch capability checklist and honest status |

## Credits

- [SoundSwitch](https://github.com/Belphemur/SoundSwitch) — feature reference only, no code reused.

## License

[MIT](LICENSE) — free to use, modify and redistribute.
