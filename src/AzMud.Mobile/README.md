# AzMud.Mobile (iPad and iPhone)

The touch front-end. It reuses the engine projects unchanged (Core, Client, ZScript, Lua, Mapper) and a few UI-free
files of the desktop app (linked in `AzMud.Mobile.csproj`), and has its own small UI:

- **Sessions**: open sessions, saved sessions (Demo World and Loopback MUD first) and a form for a new one. Sessions
  are saved as `sessions/<name>/session.azmud.json`, the desktop app's format.
- **A session**, laid out like the desktop app: a toolbar with the desktop's icons (Sessions; Settings, Aliases,
  Variables, Triggers; Prefs, Windows; Connect, and More: Events, Functions, Import, Export, text size, movement
  buttons, Stop All Scripts, Close Session), the status bar along the bottom
  (connection, #STATUS items, messages), and a dock layout between them (Dock, as on the desktop): the output and
  command line in the centre, and panes around it (the gauges, named windows from #CAPTURE, #WINDOW and MXP <DEST>, the
  package editor) that can be dragged to other docks or into each other's tabs, resized and closed. Toolbar › Windows
  shows and hides each pane, saves the layout (Save Layout, Save Layout As…, Load Layout, Save as Default Layout, Reset
  Layout; named layouts in `sessions/<name>/layouts/`, the default in `layouts/default.json`, as on the desktop), and turns Keep Connection Alive in Background on and off (iOS: silent
  audio; fine for personal and TestFlight builds, not for the App Store). The layout is saved as
  `sessions/<name>/layout.ipad.json`; a session folder copied from the desktop starts from its `layout.json` (floating
  windows docked on the right, panes the iPad lacks left out).
- **Prefs** (a pane): the output's font and size, word wrap (at the window's width or a column; #WRAP changes it for
  the session) and cMUD's anti-spam, stored under the desktop's keys (`pref.OutputFontName`, `pref.WordWrap`,
  `pref.SpamLimit`…), so they travel with the session.
- **Package editor** (in the right-hand panel): the settings by kind, searchable; new aliases, triggers, variables,
  events and functions; editing, enabling and deleting any setting. Saving applies to the running session and saves it.

Sessions stay open and connected while the list is shown. Data goes to `Documents/azMUD` on iOS (visible in the Files
app) and to `~/.azMUD-mobile-preview` elsewhere.

| Project | What |
|---------|------|
| `src/AzMud.Mobile` | The UI and the session setup (net10.0, runs anywhere) |
| `src/AzMud.iOS` | The iOS app: a thin head (net10.0-ios). Not in `AzMud.slnx`, which CI builds on Windows and Linux |
| `src/AzMud.Android` | The Android app (tablets first): a thin head (net10.0-android). Not in `AzMud.slnx` yet |
| `src/AzMud.Mobile.Desktop` | The same UI in an iPad-sized window on the Mac, without Xcode or the iOS workload |

## Running

```sh
dotnet run --project src/AzMud.Mobile.Desktop          # the touch UI in a window on the Mac
dotnet run --project src/AzMud.iOS                     # the iOS simulator (needs Xcode and the iOS workload)
```

The iOS build needs:

1. **Xcode**, from the App Store, opened once (it installs its components), with a simulator runtime (Xcode ›
   Settings › Components), then `sudo xcode-select -s /Applications/Xcode.app`.
2. **The .NET 10 SDK from Microsoft** (dotnet.microsoft.com), not Homebrew's: Homebrew's .NET cannot install workloads.
3. **The iOS workload**: `sudo dotnet workload install ios`.

To pick a simulator: `xcrun simctl list devices available`, then
`dotnet run --project src/AzMud.iOS -p:_DeviceName=:v2:udid=<UDID>`. (`dotnet build -t:Run` alone no longer
builds first in .NET 10's iOS SDK; `dotnet build src/AzMud.iOS "-t:Build;Run"` does both.)

## Android

```sh
dotnet run --project src/AzMud.Android                 # a connected tablet (USB debugging on) or a running emulator
```

Needs the Android workload (`sudo dotnet workload install android`) and the Android SDK and a JDK (Android Studio
installs both; set `ANDROID_HOME` if dotnet cannot find the SDK). What differs from iOS:

- Keep Connection Alive is a foreground service with its own notification, Android's own way (no silent audio).
- Tells are Android notifications; the bell plays the notification sound. Android 13 and later ask for permission.
- Data is in the app's own storage, which file managers cannot see: logs and settings go out through Save Log As… and
  Export.
- Lua works in the emulator too (KeraLua ships Android libraries for every architecture).

## Not yet

The mapper, named windows and the status bar; saved sessions, passwords (Keychain) and cMUD import; the settings
editor; sounds; the Claude assistant (it runs Claude Code as a separate program, which iOS does not allow). iOS
suspends network connections a short while after the app goes to the background, so a session drops then; auto-reconnect
is the answer to that.
