# azMUD on iPad and iPhone: proof of concept

Branch `ios/test-build`. November 2026 (updated on 30 November).

## The question

Can azMUD, a C#/.NET 10 and Avalonia 12 successor to zMUD and cMUD, run as an iPad/iPhone app without rewriting it?

**Yes.** The engines run on iOS unchanged. The app builds for the simulator and for a real iPad, and it has been used on
an iPad against a live MUD (DSL): output, prompts, captures, the status window, gauges and pane docking. What made it
possible was already in the codebase: everything except `AzMud.App` and `AzMud.Mapper.UI` was UI-free, and the
libraries were marked `IsAotCompatible` (iOS compiles ahead of time and does not allow code generated at run time).

## How it is put together

| Project | What | New? |
|---------|------|------|
| `src/AzMud.Core`, `Client`, `ZScript`, `Lua`, `Mapper`, `Import` | Telnet and protocols, triggers, zScript, Lua, maps, cMUD import and export | Unchanged (one fix to Import, below) |
| `src/AzMud.Mobile` | The touch front-end: a plain `net10.0` library | New |
| `src/AzMud.iOS` | The iOS app (`net10.0-ios`): a thin head over AzMud.Mobile | New |
| `src/AzMud.Mobile.Desktop` | The same front-end in an iPad-sized window on the Mac (no Xcode, no iOS workload) | New |

AzMud.Mobile links a few of the desktop app's UI-free files instead of copying them: the session interface, the demo
and loopback MUDs, the script-thread dispatcher, the zScript bridge, the ANSI text block and the layout model. The
desktop app's own code is untouched apart from one file split (the layout model from its file store) and the XML fix.
`AzMud.iOS` is not in `AzMud.slnx`, because CI builds that on Windows and Linux, where iOS cannot build.

## What the iPad app does

- **Sessions.** Saved sessions in the desktop's own format (`sessions/<name>/session.azmud.json`), so a session folder
  works in both apps. There are two built-in test worlds: Demo World (fake) and Loopback MUD (the real engine with GMCP,
  zScript and Lua, in-process). Any host, port and TLS can be added.
- **Session screen, laid out like the desktop.**
  - A toolbar with the desktop's icons: Sessions; Settings, Aliases, Variables, Triggers, Paths, Macros, Buttons;
    Prefs, Windows; Connect; and More. A floating pill hides and shows the toolbar.
  - A status bar: the connection, #STATUS items in their colours, a LOG mark while logging, fading messages, and the
    window size sent with NAWS.
  - The output with movement buttons and the command line: history, password mode, no autocorrect, and it stays above
    the on-screen keyboard.
  - After Return, the last command stays on the command line, selected (cMUD's default): typing replaces it, Return
    repeats it. Prefs can clear it instead (the desktop's `AutoClear`).
- **Output.**
  - Split scrollback: while you read back, the bottom part shows the live output. It closes at the bottom or when
    tapped, and its height can be dragged.
  - Only your own scrolling stops it following new output.
  - Lines are added in batches, once per frame, and trimmed in one step (5,000 lines kept, up to 20,000 while reading
    back).
- **Dockable panes**, using the same docking library as the desktop (Dock). The output is in the centre; around it are
  the gauges, the Status Window (#STWIN), every named window (#CAPTURE, #WINDOW, MXP DEST), the package editor and
  Prefs. Panes can be dragged, tabbed together, resized and closed. A session copied from the desktop starts from its
  `layout.json`. The Windows menu has:
  - a checkbox for each pane;
  - Save Layout, Save Layout As…, Load Layout and Save as Default Layout (the desktop's layout files);
  - Export Layout to File… and Import Layout from File… (any file, the desktop's included);
  - Reset Layout;
  - Keep Connection Alive in Background.
- **Package editor.** Every setting by kind, with the class folders as a tree:
  - Filter by kind and by class, sort by class, name or kind, and search names and scripts.
  - Create classes, aliases, triggers, variables, events, functions, paths, macros and buttons.
  - Edit, enable, disable, move and delete any setting.
  - Turning a class off turns off everything in it.
  - Changes apply to the running session at once.
- **Packages in and out** through the iOS file picker: cMUD XML, `.pkg`, text scripts, zMUD and azMUD files in; cMUD
  XML or `.pkg` out. More › Remove All Packages… clears every setting after asking; the connection, preferences and
  layout stay.
- **Logs.** More › Start/Stop Log and Save Log As…, plus #LOG and #WRITELOG. Logs are plain text, ANSI or HTML, with
  timestamps if wanted, and can start on connect. They are kept in the session's `logs` folder, which the Files app
  shows under On My iPad › azMUD.
- **Bell and notifications.**
  - While azMUD is in front, the MUD's bell and #BEEP play iOS's tri-tone alert.
  - In the background, a tell becomes a notification with the system chime. A tell is `^\S+ tells you`, and by
    default only counts when the MUD's bell comes with it; the patterns can be edited.
  - These are local notifications, so they need Keep Connection Alive.
- **Prefs:** font, size, word wrap (#WRAP too), command line, logging, bell and notifications, and cMUD's anti-spam,
  stored under the desktop's preference keys where it has them.
- **Keep Connection Alive in Background:** silent audio, so iOS does not suspend the app and drop the connection.
- **Errors** that nothing else catches are logged to `crash/` and shown once (repeats are counted), and no longer end
  the app.
- **The icon** is the classic Zuggsoft Z on its gold tile, drawn by the desktop's icon tool (`IconRender --ios`).

## Problems found on the way

| Problem | Cause | Fix |
|---------|-------|-----|
| `MT7199` at build | Apps built with the iOS 27 SDK must use the UIKit scene life cycle (Apple TN3187) | A scene manifest in Info.plist; Avalonia 12 supplies the scene delegate |
| Simulator link error, `liblua54` "built for iOS" | KeraLua 1.4.9's Lua framework is device-only, and it is packed inside KeraLua's iOS assembly | The simulator uses KeraLua's plain assembly and runs without Lua; devices keep it. The choice is made when the build runs, because `dotnet run --device` picks simulator or device after the project is read |
| `-t:Run` "must be built before…" | In .NET 10's iOS SDK the Run target no longer builds first | Use `dotnet run` |
| Desktop crash on Export Settings: "0x1B is an invalid character" | ESC (ANSI colour) in scripts, which XML 1.0 forbids | Control characters are written as `&#x1B;` and read in either form. **This affected the desktop app too.** |
| Raw ANSI codes in the status bar | #STWIN and #STATUS text was shown as plain text | Parsed with the desktop's ANSI parser; the Status Window became a pane |
| Jumbled status bar | #STATUS drawn twice and not clipped | One source, clipped columns |
| Dragging panes on the iPad: `NotSupportedException` on every touch move | Dock's drag preview is a window, which iOS cannot create | Dock's managed windows, which draw the preview inside the app |
| The output and the command line vanished after docking panes around them | Dock asked for a pane's single view again and kept it in a host it then discarded | The view returns to its host still on screen |
| Moved panes could not be resized | Splits without shares, and missing splitters | Every split is tidied after a move |
| The output seemed to hang, needing a manual scroll | Following stopped on any upward move of the scroll position, which trimming old lines and measuring wrapped lines also cause, and one scroll could stop short of the virtualized list's real end | Only the user's own drag, flick or wheel stops following; the scroll repeats until it reaches the end; lines are added per frame |
| A tell's beep was silent on the iPad | The bell was only used to pair with background notifications, which were also off by default | The bell and #BEEP play the system alert in front; notifications are on by default |
| Release build: `CS0128` | A pattern variable named like a later local | Renamed |

## What has been checked, and what has not

Checked on a real iPad (Debug build), connected to DSL:
- MUD output in colour, prompts, local echo and a capture window.
- The Status Window in colour and the gauges.
- Pane dragging and docking, after the fixes in the table above.
- The app icon.

Checked in the Mac preview:
- The status bar and the gauges.

Reported and fixed, but the fix not yet seen working:
- Output that stopped following.
- A tell's beep being silent.

Not yet checked (written since the last build that was tried):
- Lua on a device (it is off in the simulator).
- Keep-alive and tell notifications in the background.
- Logs, split scrollback, keeping the last command, Remove All Packages, and layout files.
- Import and export on the iPad, Prefs, the class tree, and Paths, Macros and Buttons in the editor.
- A **Release** build: trimmed and fully AOT-compiled, it can behave differently from Debug. The first attempt stopped
  at a compile error, which is fixed.
- iPhone layouts.

## Not done yet

- The mapper (the map view is Avalonia code that should come across).
- A Buttons pane to tap buttons (they can be created and edited, not yet shown).
- Saved passwords (Keychain) and automatic login.
- Copying a whole desktop session folder in one step.
- MSP sounds.
- Auto-reconnect.
- The Claude assistant: it runs Claude Code as a separate program, which iOS does not allow.

## Building

```sh
dotnet run --project src/AzMud.Mobile.Desktop                         # the iPad UI in a window on the Mac
cd src/AzMud.iOS && dotnet run                                         # the simulator
cd src/AzMud.iOS && dotnet run -r ios-arm64 --device <UDID>            # a connected iPad or iPhone
dotnet publish src/AzMud.iOS -c Release -r ios-arm64 -p:ArchiveOnBuild=true \
  -p:CodesignKey="<certificate>" -p:CodesignProvision="<profile>"      # an .ipa
dotnet run --project build/icon/IconRender -- --ios                    # redraw the app icon
```

You need Xcode, the .NET 10 SDK from Microsoft (Homebrew's .NET cannot install workloads) and
`sudo dotnet workload install ios`. Change `ApplicationId` in `AzMud.iOS.csproj` before signing with another team.
Details are in [`src/AzMud.Mobile/README.md`](../src/AzMud.Mobile/README.md).

## App Store notes

- **Keep-alive:** App Store review rejects background audio used only to keep an app running (guideline 2.5.4). It is
  fine for personal and TestFlight builds; a store release needs another way, such as a server-side proxy holding the
  MUD connection.
- **Export compliance:** `ITSAppUsesNonExemptEncryption` is false, because the app uses only the system's TLS.
- **Notifications** are local, posted by the app while it runs in the background. Real push notifications, with the
  app closed, would need a server holding the MUD connection; the same server would replace the keep-alive.
