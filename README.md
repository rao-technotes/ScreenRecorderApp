# Screen Recorder App

A WPF desktop screen recorder for Windows, built with .NET 9 and [ScreenRecorderLib](https://github.com/sskodje/ScreenRecorderLib), styled with [MaterialDesignInXaml](https://github.com/MaterialDesignInXAML/MaterialDesignInXamlToolkit).

## Features

- **Screen capture to MP4** — Start, pause/resume and stop recording via [ScreenRecorderLib](https://github.com/sskodje/ScreenRecorderLib), with the output path chosen through a save-file dialog.
- **Multi-screen support** — pick which monitor to record from a list of all connected screens (resolution and main-screen marker shown); defaults to the main screen.
- **Area recording** — drag a rectangle over a frozen snapshot of any screen and record only that region; the size and position are shown, and the live preview crops to it.
- **App window recording** — pick any open app window (or launch an app or link) and record just that window, even when other windows cover it; optionally capture only that app's audio.
- **Auto-stop and cleanup** — stop after N minutes, stop when the recorded app closes, and optionally close an app the recorder launched once recording ends.
- **Web sessions** — paste a YouTube or session link and it opens in a built-in browser window (Microsoft Edge WebView2) that is recorded on its own. Sign-in, registration and "I'm not a robot" checks are done by you in that window; nothing is auto-filled, and the login is kept in a local profile for next time. Sites that block screen capture (DRM video) will record black.
- **Live preview** — a thumbnail of the selected screen updates before and during recording; while recording, the recorder window is hidden from capture so it never appears in the video (screenshots of it work normally the rest of the time).
- **Audio capture** — record system audio (default playback device) and/or the microphone, muxed into the MP4 as AAC. If the Windows default playback or microphone device changes (e.g. plugging in headphones), the app follows it, even mid-recording.
- **Live audio level meters** — a level bar per enabled audio source moves in real time (before and during recording), so you can confirm sound is actually being picked up.
- **Live recording status** — a status dot and elapsed-time readout reflect the recorder's current state (idle, recording, paused).
- **Material Design theming** — eight accent-color swatches (Deep Purple, Indigo, Blue, Teal, Green, Orange, Pink, Red) and a light/dark toggle, tucked into a palette popover in the header, restyle the entire UI instantly at runtime.
- **Themed window frame** — a single custom header (no duplicate OS title bar) with its own minimize/maximize/restore/close buttons, matching the selected Material accent color; the window border is also tinted to match via the Windows 11 DWM API.
- **Custom app icon** — a red "record dot" icon used both in the header and as the window/taskbar icon.

## Screenshots

| Light theme | Dark theme |
|---|---|
| ![Light theme, Deep Purple accent](screenshots/light-theme.png) | ![Dark theme, Teal accent](screenshots/dark-theme.png) |

## Tech stack

- .NET 9 / WPF (`net9.0-windows`, x64)
- [ScreenRecorderLib](https://www.nuget.org/packages/ScreenRecorderLib) — screen capture engine
- [MaterialDesignThemes](https://www.nuget.org/packages/MaterialDesignThemes) / MaterialDesignColors — Material Design theming
- `WindowChrome` + Windows 11 `DwmSetWindowAttribute` — frameless custom window chrome

## Running

```bash
dotnet run --project ScreenRecorderApp.csproj
```

Requires Windows 10/11 x64. The themed window border requires Windows 11 (build 22000+); on older Windows the app still runs with the default (untinted) frame.
