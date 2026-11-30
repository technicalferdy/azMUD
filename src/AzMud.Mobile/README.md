# AzMud.Mobile (iPad and iPhone)

The touch front-end. It reuses the engine projects unchanged (Core, Client, ZScript, Lua, Mapper) and a few UI-free
files of the desktop app (linked in `AzMud.Mobile.csproj`), and has its own small UI:

- **Sessions**: the open sessions, Demo World (fake, no network), Loopback MUD (the real engine with zScript and Lua
  against an in-process MUD with GMCP) and a host/port/TLS form for any MUD.
- **A session**: a bar (back, name and status, Connect/Disconnect, Close), the output (ANSI colours, MXP links you can
  tap, the prompt line, the last 5000 lines), a row of movement buttons and the command line (Return sends; with a
  hardware keyboard Up/Down go through the history; password mode when the MUD asks for one). The output's size is
  sent with NAWS, and the command line stays above the on-screen keyboard.

Sessions stay open and connected while the list is shown. Data goes to `Documents/azMUD` on iOS (visible in the Files
app) and to `~/.azMUD-mobile-preview` elsewhere.

| Project | What |
|---------|------|
| `src/AzMud.Mobile` | The UI and the session setup (net10.0, runs anywhere) |
| `src/AzMud.iOS` | The iOS app: a thin head (net10.0-ios). Not in `AzMud.slnx`, which CI builds on Windows and Linux |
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

## Not yet

The mapper, named windows and the status bar; saved sessions, passwords (Keychain) and cMUD import; the settings
editor; sounds; the Claude assistant (it runs Claude Code as a separate program, which iOS does not allow). iOS
suspends network connections a short while after the app goes to the background, so a session drops then; auto-reconnect
is the answer to that.
