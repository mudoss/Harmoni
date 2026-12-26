# Harmoni

A Windows 10/11 x64 audio control panel: SoundSwitch-style device / profile / hotkey switching **plus** its own
system-wide 10-band equalizer, Surround Virtualizer and Volume Leveler — implemented as a native Windows APO
(Audio Processing Object) inside the Windows audio engine, with no virtual audio devices.

| Home | Equalizer & effects |
| --- | --- |
| ![Home](docs/screenshots/home.jpg) | ![Equalizer and effects](docs/screenshots/equalizer.jpg) |

## Features

- Global hotkeys to cycle playback (`Ctrl+Alt+F11`) and recording (`Ctrl+Alt+F7`) devices
- Profiles store devices, volumes, EQ curve, effects and a hotkey; switched by hotkey, tray or window — never automatically
- Per-application audio routing, notification banner, tray menu, start with Windows, sleep/wake recovery
- 10-band equalizer (32 Hz – 16 kHz, ±12 dB), Surround Virtualizer, Volume Leveler, look-ahead limiter.
  Both effects are off by default
- "Test now", "Repair / re-attach", "Deep check (administrator)" and "Alternative method (GFX)" to verify and fix audio processing
- Light/dark theme and accent colour follow Windows; selectable Windows 10 / Windows 11 style
- English and Turkish interface; Diagnostics page and 7-day rolling logs

## Download

From the [Releases](https://github.com/mudoss/Harmoni/releases) page:

- **`Harmoni-Setup.exe`** — installer (administrator). The optional task *Enable system-wide EQ and effects* installs the audio processor and restarts the Windows Audio service; uninstalling removes it and restores the previous audio settings.
- **`Harmoni.zip`** — full source: C# app + core + self-tests, the C++ audio processor, Inno Setup script and `build.bat`.

## Notes

- An APO that is not signed by Microsoft only loads when Windows' *protected audio* setting is off — the installer handles that and restores it on removal.
- Some audio drivers re-register their own effects after a re-plug or driver update; use **Repair / re-attach** on the *Equalizer & effects* page.
- After installing the audio processor, restart Windows once if you do not hear the effects right away.

## Build

```bat
build.bat
```

needs internet the first time (.NET 8 SDK, Visual Studio Build Tools, Inno Setup — installed via `winget` if missing); produces `dist\Harmoni-Portable.exe` and `dist\Harmoni-Setup.exe`.

## License

[MIT](LICENSE)
