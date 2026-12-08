# azMUD on iPad and Android tablets: proof of concept

Branch `androidtab-ipad/testbuild`. November 2026 (updated on 30 November to add Android tablets).

## The question

Can azMUD, a C#/.NET 10 and Avalonia 12 successor to zMUD and cMUD, run as a tablet app on iPad and Android without
rewriting it?

**Yes, on both.**
- **iPad.** The engines run on iOS unchanged. The app builds for the simulator and for a real iPad, and it has been used
  on an iPad against a live MUD (DSL): output, prompts, captures, the status window, gauges and pane docking.
- **Android.** Once the iPad work was done, Android needed only its own small startup project. The Android code
  compiled on the first attempt, an `.apk` was built, and the app ran on an Android tablet emulator without errors.

What made it possible was already in the codebase: everything except `AzMud.App` and `AzMud.Mapper.UI` was UI-free, and
the libraries were marked `IsAotCompatible` (iOS compiles ahead of time and does not allow code generated at run time).
The whole touch app is one shared library, so the iPad and Android apps show and do the same things.

## How it is put together

| Project | What | New? |
|---------|------|------|
| `src/AzMud.Core`, `Client`, `ZScript`, `Lua`, `Mapper`, `Import` | Telnet and protocols, triggers, zScript, Lua, maps, cMUD import and export | Unchanged (one fix to Import, below) |
| `src/AzMud.Mobile` | The touch front-end: a plain `net10.0` library | New |
| `src/AzMud.iOS` | The iOS app (`net10.0-ios`): a thin head over AzMud.Mobile | New |
| `src/AzMud.Android` | The Android app (`net10.0-android`, tablets first): a thin head over AzMud.Mobile | New |
| `src/AzMud.Mobile.Desktop` | The same front-end in an iPad-sized window on the Mac (no Xcode, no iOS workload) | New |

AzMud.Mobile links a few of the desktop app's UI-free files instead of copying them: the session interface, the demo
and loopback MUDs, the script-thread dispatcher, the zScript bridge, the ANSI text block and the layout model. The
desktop app's own code is untouched apart from one file split (the layout model from its file store) and the XML fix.
`AzMud.iOS` and `AzMud.Android` are not in `AzMud.slnx`. iOS cannot build on Windows and Linux, where CI builds that.
Android could join it later, since it builds on every platform; for now it needs the Android workload and SDK.

Each platform head only starts the app and supplies the three things only it can do:

| | iPad (`AzMud.iOS`) | Android (`AzMud.Android`) |
|---|---|---|
| Keep Connection Alive | Silent audio (the `audio` background mode) | A foreground service with its own notification and a partial wake lock: Android's own way |
| Tell notifications and the bell | Local notifications; the tri-tone alert for the bell | Notifications on a high-importance channel; the notification sound for the bell |
| Where data lives | `Documents/azMUD`, shown in the Files app | The app's own storage, hidden from file managers: logs and settings go out through Save Log As… and Export |

## What the app does (iPad and Android)

- **Sessions.** Saved sessions in the desktop's own format (`sessions/<name>/session.azmud.json`), so a session folder
  works in both apps. There are two built-in test worlds: Demo World (fake) and Loopback MUD (the real engine with GMCP,
  zScript and Lua, in-process). Any host, port and TLS can be added.
- **Copying text.** Press and hold on the output (or a named window): the word held is selected right there, with a
  handle at each end to drag across as many lines as needed (near the top or bottom the view scrolls on). A bar offers
  Copy, Whole lines and ✕; a tap elsewhere ends it. While selecting, the view stops following, so new lines don't move
  the text (they show in the live part below).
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
  - These are local notifications, so they need Keep Connection Alive. iOS and Android 13 and later ask permission once.
- **Prefs:** font, size, word wrap (#WRAP too), command line, logging, bell and notifications, and cMUD's anti-spam,
  stored under the desktop's preference keys where it has them.
- **Keep Connection Alive in Background**, so the system does not suspend the app and drop the connection (see the
  table above for how each platform does it).
- **Errors** that nothing else catches are logged to `crash/` and shown once (repeats are counted), and no longer end
  the app.
- **The icon** is the classic Zuggsoft Z on its gold tile on both platforms, drawn by the desktop's icon tool
  (`IconRender --ios`).

### Phones

On a phone (a screen whose shorter side is under 600 points) a session is laid out differently from a tablet: a header
(connection, session name, log indicator), one page at a time, and a tab bar along the bottom (Output, Chat, Scripts, More):

- **Output**: the game, movement buttons and command line, under the panes the layout pins along the top (the Vitals
  bar) and the gauges. The shield button in the header opens and closes the affects (the status window, #STWIN) as a
  panel floating over the top of the output, so the game text never moves; it stays as it was left.
  The compass button left of the command line pops up a movement pad over the output (the eight directions round
  look, with up, down and scan), so every direction is in reach without scrolling; it stays open while you walk. Drag the handle along its
  top to move it anywhere over the output (it stays there, next time too); double-tap the handle to put it back.
- **Chat**: every captured window (#CAPTURE, #WINDOW). **All** interleaves them, each line tagged with its
  window's name; a filter button for each window (cap, clan, gossip, OOC…), in one row dragged sideways, shows that window alone. Each filter counts
  what is new, and the tab shows the total. Press and hold a filter to hide that window from Chat; press and hold
  **All** to bring hidden ones back (DSLMUD starts with XPs hidden).
  With a window chosen, a reply box along the bottom sends on its channel (DSL's commands: Gossip `gossip`, Clan
  `clan`, Kingdom `king` (tap its chip to switch to `oking` and back; on Gossip, to `cgossip`; on Ask/Answer, between `ask` and `answer`), Auction `auction`, OCLAN `oclan`, OOC `ooc`…); Tells sends `tell <name>` to whoever told you something last
  (the name can be changed). Press and hold a filter › Set reply command… for any other window (empty: no box).
- **Scripts**: the package editor, a page at a time. The list shows the classes as folders (each with an on/off
  switch; a class that is off says so) and the settings in the class you are in, with kind chips (All, Triggers,
  Aliases… with counts), a search and a path back up. Every row has its own switch; press and hold one for Turn
  off, Duplicate, Move to class, Test against a line and Delete. Tapping a setting opens it full screen: Save at the
  top (a dot while there are unsaved changes; going back asks), the fields for its kind, the class picked from the
  class tree, and for a trigger a box to paste a line from the game and see whether it matches and what %1, %2… are.
  On a tablet (iPad, Android) the same editor floats over the session in a window: drag its bar to move it, its
  bottom-right corner to resize it, ⤢ (or a double-tap on the bar) to fill the screen and back, ✕ to close it (it
  opens again as it was left, where it was left). From 720 points wide the list and the setting sit side by side;
  narrower, it goes a page at a time.
- **Preferences** look and work the same way: a list of sections (Text, Word wrap, Command line, Logging, Bell and
  notifications, Anti-spam), each saying how it is set, and a section's settings on their own page with switches. On a
  tablet they float in their own window (side by side when wide); on a phone, a page at a time.
- **More**: Sessions, Connect, Preferences, keep-alive, Windows (show or hide each), then the session menu.

The phone keeps its own `layout.phone.json` (and `layouts/default.phone.json`), so it never changes the tablet's
`layout.ipad.json`. To try it on the Mac: `AZMUD_PHONE=1 dotnet run --project src/AzMud.Mobile.Desktop`.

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
| iPad Release build killed (signal 9) while scrolling | Both parts of the split scrolled whenever the list re-estimated its length, which it does each time it measures new lines: a loop that kept the app busy until iOS ended it | Scrolling follows only new lines, a few tries at most |
| Android: "SDK directory could not be found", then JDK 25 "not supported", then "android.jar for API level 36" missing | Setting up the Mac for Android (none of it was azMUD's code) | Android Studio for the SDK; Java 21 for .NET's Android tools; `InstallAndroidDependencies` for API 36 |
| Android: "No devices are available" | No emulator running and no tablet connected | A Pixel Tablet emulator |

## What has been checked, and what has not

Checked on a real iPad (Debug build), connected to DSL:
- MUD output in colour, prompts, local echo and a capture window.
- The Status Window in colour and the gauges.
- Pane dragging and docking, after the fixes in the table above.
- The app icon.

Checked on Android:
- The Android code compiled first time, and a Release `.apk` was built.
- The app installed and ran on a Pixel Tablet emulator for several minutes, keyboard included, with no errors.

Checked in the Mac preview:
- The status bar and the gauges.

Reported and fixed, but the fix not yet seen working:
- Output that stopped following.
- A tell's beep being silent.
- The iPad Release build being killed while scrolling the output. The Release build itself (trimmed and fully
  AOT-compiled) built and ran; only the scrolling ended it.

Not yet checked on Android: everything beyond starting up (a MUD session, panes, the editor, import, Lua, keep-alive,
notifications), and a real Android tablet.

Not yet checked on the iPad (written since the last build that was tried):
- Lua on a device (it is off in the simulator).
- Keep-alive and tell notifications in the background.
- Logs, split scrollback, keeping the last command, Remove All Packages, and layout files.
- Import and export on the iPad, Prefs, the class tree, and Paths, Macros and Buttons in the editor.
- iPhone and Android phone layouts.

## Not done yet

- The mapper (the map view is Avalonia code that should come across).
- A Buttons pane to tap buttons (they can be created and edited, not yet shown).
- Saved passwords (Keychain) and automatic login.
- Copying a whole desktop session folder in one step.
- MSP sounds.
- Auto-reconnect.
- The Claude assistant: it runs Claude Code as a separate program, which iOS does not allow.

## Updates (Android)

The Android app checks the fork's GitHub releases (`AppUpdates.Repository`) at start and from More › Check for
Updates…: the newest release whose tag's version (`v0.1.2-test` → 0.1.2) is above the installed version name and that
has an `.apk` attached. It downloads it into the app's cache and hands it to Android's installer through a FileProvider
(`REQUEST_INSTALL_PACKAGES`; Android asks the user once to allow it). For an update to install, publish with
`ANDROID_VERSION` matching the tag and a higher `ANDROID_BUILD`, signed with the same key as before.

## Building

All of these are in one script, [`build/mobile.sh`](../build/mobile.sh): `build/mobile.sh ios-run`, `ios-build`,
`ios-publish`, `android-run`, `android-build`, `android-publish`, `mac-phone`, `mac-tablet` and `pull`. Each keeps its
output in `artifacts/<command>.log` and ends with the errors, if any. The iPhone or iPad it installs on is the identifier
in `build/mobile.local` (one line, not in git) or `IOS_DEVICE`.

```sh
dotnet run --project src/AzMud.Mobile.Desktop                         # the iPad UI in a window on the Mac
cd src/AzMud.iOS && dotnet run                                         # the simulator
cd src/AzMud.iOS && dotnet run -r ios-arm64 --device <UDID>            # a connected iPad or iPhone
dotnet publish src/AzMud.iOS -c Release -r ios-arm64 -p:ArchiveOnBuild=true \
  -p:CodesignKey="<certificate>" -p:CodesignProvision="<profile>"      # an .ipa
dotnet run --project src/AzMud.Android                                 # an Android emulator or connected tablet
dotnet publish src/AzMud.Android -c Release -f net10.0-android          # an .apk (in bin/Release/net10.0-android/publish)
dotnet run --project build/icon/IconRender -- --ios                    # redraw the app icon
```

- **iPad:** Xcode, the .NET 10 SDK from Microsoft (Homebrew's .NET cannot install workloads) and
  `sudo dotnet workload install ios`. Change `ApplicationId` in `AzMud.iOS.csproj` before signing with another team.
- **Android:** `sudo dotnet workload install android`; Android Studio for the SDK and an emulator; **Java 21**
  (`JAVA_HOME`), because .NET's Android tools do not accept newer ones; `ANDROID_HOME` set to `~/Library/Android/sdk`;
  and API 36, via `dotnet build src/AzMud.Android -t:InstallAndroidDependencies -f net10.0-android
  "-p:AndroidSdkDirectory=$HOME/Library/Android/sdk" -p:AcceptAndroidSDKLicenses=True`. The `.apk` is signed with a
  debug key; sharing it or Google Play needs a keystore of your own (never committed), and Play wants an `.aab`.
Details are in [`src/AzMud.Mobile/README.md`](../src/AzMud.Mobile/README.md).

## App Store and Google Play notes

- **Keep-alive on the iPad:** App Store review rejects background audio used only to keep an app running (guideline 2.5.4). It is
  fine for personal and TestFlight builds; a store release needs another way, such as a server-side proxy holding the
  MUD connection.
- **Export compliance:** `ITSAppUsesNonExemptEncryption` is false, because the app uses only the system's TLS.
- **Keep-alive on Android** is a foreground service of the "special use" type: Google Play asks what it is for (a MUD's
  live connection) when the app is submitted.
- **Notifications** are local on both platforms, posted by the app while it runs in the background. Real push notifications, with the
  app closed, would need a server holding the MUD connection; the same server would replace the keep-alive.
