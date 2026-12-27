# Screen Recorder App

A WPF desktop screen recorder for Windows, built with .NET 9 and [ScreenRecorderLib](https://github.com/sskodje/ScreenRecorderLib), styled with [MaterialDesignInXaml](https://github.com/MaterialDesignInXAML/MaterialDesignInXamlToolkit).

## Features

- **Screen capture to MP4** — Start, pause/resume and stop recording via [ScreenRecorderLib](https://github.com/sskodje/ScreenRecorderLib), with the output path chosen through a save-file dialog.
- **Multi-screen support** — pick which monitor to record from a list of all connected screens (resolution and main-screen marker shown); defaults to the main screen.
- **Area recording** — drag a rectangle over a frozen snapshot of any screen and record only that region; the size and position are shown, and the live preview crops to it.
- **App window recording** — pick any open app window (or launch an app or link) and record just that window, even when other windows cover it; optionally capture only that app's audio.
- **Auto-stop and cleanup** — stop after N minutes, stop when the recorded app closes, and optionally close an app the recorder launched once recording ends.
- **Web sessions** — paste a YouTube or session link and it opens in a built-in browser window (Microsoft Edge WebView2) that is recorded on its own. Sign-in, registration and "I'm not a robot" checks are done by you in that window; nothing is auto-filled, and the login is kept in a local profile for next time. Sites that block screen capture (DRM video) will record black.
- **Background recordings** — paste any number of links (YouTube, course lessons, …) and each one is recorded in the background, in isolation, while you keep using the PC. Up to N at a time (default 5), the rest wait in a queue, and a status window shows every job live. See [Background recordings](#background-recordings).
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

## Background recordings

Press the stacked-layers button in the header to open the **Background recordings** window, paste links (one per line) and press **ADD AND START**.

![Background recordings window: a failed job with its reason, three running jobs with progress bars, and a queued one](screenshots/background-recordings.png)

**How the isolation works.** Every link gets its own throw-away Microsoft Edge WebView2 browser (its own profile, so its own browser process, cookies and audio) in a window that sits off-screen and out of the taskbar, plus its own recorder. The window is captured directly, so nothing depends on what is on your screen, and only that browser's sound is recorded (not the speakers' mix). A page that crashes, stalls or plays loudly can't leak into the other recordings; I checked this with five jobs at once, each playing a different tone, and every file contained only its own.

**What each job does.** Opens the page, finds the main video (also inside embedded players), starts it, begins recording, and stops by itself when the video ends. It also stops at the *Max minutes* safety limit or when you press its Stop button; whatever was recorded is kept. The file begins at the start of the video, with about a second and a half of frozen opening while the recorder spins up.

**Status.** Each row shows Queued → Starting → Recording → Finishing → Completed / Stopped / Failed / Cancelled, a progress bar from the video's own position (not shown for live streams), elapsed time and live file size. A badge on the header button counts jobs still running or waiting. Failed rows say why (for example *No video started on this page*). Closing the status window leaves the jobs running; closing the app asks first and then saves what was recorded.

**Pages that list many videos.** Paste the address of the index page and press **FIND LINKS ON A PAGE…**. The app loads it in a hidden browser, scrolls to the bottom so lazily loaded lists appear, collects every link, and shows a checklist. Links that look like videos (YouTube/Vimeo and similar hosts, `.mp4`/`.m3u8` files, `/lesson`, `/watch`, `/video` paths…) are ticked; navigation, `mailto:` and file links are left out or unticked. If the page itself plays a video (detected from the page and its network traffic, much like a download manager does) it is offered as well. Untick what you don't want, press **ADD SELECTED**, then **ADD AND START**. It only reads the page; it never clicks anything, and it can only find links that are actually on the page once loaded.

**Pages that need you.** Use the eye button on a running row to bring that job's hidden browser on screen, accept a cookie banner or press Play yourself, then send it away again with the same button. For sites that need a login, sign in once through the **Web session** window and tick *Reuse the sign-in from the open Web session window*: the app copies those cookies (held in memory, never saved by the app itself) into each job's browser. That browser may keep them in its own throw-away profile, which is deleted when the job ends. Nothing is ever filled in for you.

**Good to know**
- Sound still plays through your speakers while it is recorded; turn them down if you like.
- Five at once is heavy for a laptop (about 93% CPU on an integrated-graphics machine, with video a little less smooth); the *At the same time* box lets you run fewer.
- Keep the PC awake and unlocked while jobs run; sleep or a locked screen can interrupt capture.
- Pre-roll ads are part of the page, so they are recorded too. DRM-protected video records black, and a page that needs a click, a captcha or a bot check will fail rather than wait forever (60 seconds).
- Files are fragmented MP4, so they stay playable even if the app or the PC dies mid-recording.

## Tech stack

- .NET 9 / WPF (`net9.0-windows`, x64)
- [ScreenRecorderLib](https://www.nuget.org/packages/ScreenRecorderLib) — screen capture engine
- [Microsoft Edge WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2) — the built-in browsers for web sessions and background recordings
- [MaterialDesignThemes](https://www.nuget.org/packages/MaterialDesignThemes) / MaterialDesignColors — Material Design theming
- `WindowChrome` + Windows 11 `DwmSetWindowAttribute` — frameless custom window chrome

## Install

Download `ScreenRecorder-<version>-x64.msi` from the [latest release](https://github.com/rao-technotes/ScreenRecorderApp/releases/latest) and double-click it. It installs to `Program Files\Screen Recorder` with Start Menu and Desktop shortcuts, and needs no separate .NET install (the app carries its own). Windows 10/11 x64 only. Web sessions and background recordings use the Microsoft Edge WebView2 Runtime, which is already part of Windows 11 and most Windows 10 machines.

The installer is built automatically by GitHub Actions ([workflow](.github/workflows/release.yml), free for public repositories): pushing a tag such as `v1.0.1` builds the MSI and attaches it to a new release. It can also be run by hand from the Actions tab, which leaves the MSI as a downloadable build artifact. The MSI isn't code-signed, so Windows SmartScreen may show "unknown publisher" the first time; choose *More info → Run anyway*.

## Running from source

```bash
dotnet run --project ScreenRecorderApp.csproj
```

Requires Windows 10/11 x64. The themed window border requires Windows 11 (build 22000+); on older Windows the app still runs with the default (untinted) frame.
