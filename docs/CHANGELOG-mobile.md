# azMUD touch app: changelog

The iPad, iPhone and Android (phone and tablet) app, built from the `cross-platform` branch.

## v0.3.7.5 (1 January 2027)

**For every platform.** iPhone and iPad stay on 0.3.7 (build 28).

### Level Up and Fast Walk
- **They stay open in front of the game (desktop).** Click back into the game and keep typing: the window no longer blocks the game or disappears behind it. It only stays in front of azMUD, not your other apps.
- **Fast Walk stays open after you walk (desktop and tablet),** ready for the next one. On desktop the keyboard goes straight back to the command line.

## v0.3.7.4 "If you build it, they will comme.." (30 December 2026)

**For every platform.** iPhone and iPad stay on 0.3.7 (build 27).

### Level Up
- **Speed:** 0.5×, 1×, 1.5×, 2× or 3×, on the Level Up page or by tapping the speed during a run. It still waits for each room to appear.
- **Floating buttons:** play/pause, stop and speed appear while a run is going, on phones, tablets and desktop. Drag them anywhere; they remember where you put them.
- **Walks to the start first.** With that switch on, some areas (Ghost Lake, Sinkhole and others) still began right where you stood. Level Up now walks to the start and begins once you're there. Pause and stop work on the way, and it stops and tells you if it can't get there.
- The map can't place the start of Bloodshackle Fortress, Dwarven Kingdom, Yaenni Refuge or Blazing Aurora yet. Walk there yourself, then start.

### Sessions (desktop)
- **Import cMUD Sessions… no longer fills your list with MUDs you've never played.** If the file holds cMUD's list of MUDs, azMUD says so and lets you bring over only the sessions you've used.

### Split scrollback (desktop)
- **The split stays open when you send a command,** as in cMUD. **Ctrl+Z** closes it (the Control key on a Mac too). With no split open, Ctrl+Z freezes the output, and pressing it again lets it go. On Windows and Linux, Ctrl+Z no longer undoes typing in the command line.
- **Select across the split:** start in the bottom pane and drag up into the top one. Everything between the two points is selected, including lines that aren't on screen.
- Want the old way back? Turn on Preferences › User Interface › Command line › **Scroll to the end when sending a command**.

### Fast walk
- **Fast Walk window:** the runner button between Map and Level Up, on every platform, or Ctrl+S on desktop (the Control key on a Mac too, or ⌘S). Pick a path or type directions, then walk.
- **Reverse:** tick it to walk the way back (Ctrl+R on desktop). You see the directions before you go and can change them.
- **Directions were added.**
- **Paths written with semicolons** (`se;s;give 10 gold troll;e`) now walk and reverse correctly. Before, `se` was sent as south and then east, and reversing split commands into letters.

### Package editor
- **Alphabetical on every platform:** folders and the settings inside them are listed A to Z. Anything that isn't in a folder comes after the folders. Only the list changes, not the order your scripts run in. On desktop, View › Sort by Name turns it off, and your choice is now remembered.
- **Folders stay collapsed.** Before, with a search or a kind filter on, or a package selected, a folder you closed opened again as soon as a script changed anything.

### Triggers
- **Testing a trigger on the phone or tablet:** patterns that use a list, like `{@Q_Master}`, always said "No match". The tester now looks up the names, and it tells you when the trigger or its class is off.
- **Lists in patterns:** a trigger that uses a list from a class that was off could stay broken after the class was turned on. It now picks the list up right away.
- **Quest scripts stay on (phone and tablet).** Turning a class on or off with a command, like `InvestigateOn`, is now saved within seconds. Before, it was only saved when you left the app, so a crash could turn it back off.

### New for DSLMUD
Already have DSLMUD? You'll be offered the new scripts as a PNP Update.

- **`InvestigateOn` picks the right character.** It now turns on the folder for the character you're playing and turns off the others. Before, that only happened at login, so another character's hand-in script could run instead of yours.

Thank you to **Trollolol** for his input!

## v0.3.7.3 "But Tien... the doctor said if your shoulders get any bigger. .... That's why we don't see him anymore." (28 December 2026)

**For every platform.**

### Level Up
- **Changes count right away.** Buffs, resting, fleeing, laps, attacks and monster choices now apply to a run that's already going. Before, you had to stop and start again.
- **Class folders:** name folders for Level Up to turn on when a run starts and off when it ends, such as one that requaffs your potions.
- **One potion per drop.** When frenzy wore off, Level Up could recast it three times or more. It now does it once.

### New for DSLMUD
Already have DSLMUD? You'll be offered the new scripts as a PNP Update.

- **Fixed:** `whoc` and `group` could stop showing anything after using `InvestigateOn`.
- **`travel` goes to more places,** such as Old Thalos, whenever the map has a walking route there.
- **Damage tracker:** condition lines like "has some small wounds and bruises" no longer count as hits.
- **Clan highlighter:** clans marked with a `*` in `whoc` now get the right color.
- **Questing Investigations:** walks to the Communal Room in Gaarenborg. Set up your Icewall trip first.

## v0.3.7.2 "It was ALMOST a White Christmas!" (26 December 2026)

**For every platform.** This also brings the Android fixes from 0.3.7.1 to everyone they apply to.

### The map, redrawn
- **A cleaner map** on phone, tablet and desktop: outlined rooms, unbroken lines, small names that stay off the rooms, and a glowing dot where you are. Shops, banks, temples and gates are green.
- **See your route:** pick a room and the whole way there lights up, with a pin at the end. As you walk, the part behind you dims.
- The route and step count now follow the way `travel` would walk, instead of counting on a recall that saves only a few steps.

### Mini-map (phone and tablet)
- Off until you turn it on. **Press and hold the map button** to show or hide it. A tap still opens the full map.
- Drag its corner to resize it. It remembers its size and place.
- It shows your route while you walk.

### Fixed
- **Phone and tablet:** scripts can now ask you questions, so `InvestigateOn` works. Pick lists and yes/no questions work too.
- **Phone and tablet:** exporting your settings as a `.pkg` now works instead of failing.
- **Android:** **Import Settings…** lets you pick `.xml` files. They could be grayed out before.

### New for DSLMUD
Already have DSLMUD? You'll be offered the new scripts as a PNP Update.

- **Clan highlighter:** `clanscan` reads `whoc`, then colors clan members' names wherever they appear. `clanforget <name>` removes someone.
- **`findroom`:** when the map marker is lost, lists the map rooms with the same name as yours. `findroom <part of a name>` finds any room.
- **Portals that lead back:** `travel` and `healer` can take a portal back to your clan's portal room. Save one with `addreturn <name>`. Shalonesti's is already set.
- The map marker is better at telling apart rooms with the same name.
- **Map:** The Eldritch Circle, A Sambe an Strategime, and more doors around the Shalonesti Clan Hall and the Circle of Heavens.

## v0.3.7.1 "Dangit, Bobby" (26 December 2026)

**Android phones and tablets only.** The desktop, iPhone/iPad and Galaxy Watch apps stay on 0.3.7.

### Fixed
- **Import Settings…** lets you pick `.xml` files. They could be grayed out before.
- Exporting your settings as a `.pkg` now works instead of failing.

### Changed
- The mini-map is off until you turn it on with **More › Mini-map**. If you've already turned it on yourself, it stays on.

### New for DSLMUD
Already have DSLMUD? You'll be offered the new scripts as a PNP Update.

- **Clan highlighter:** `clanscan` reads `whoc`, then colors clan members' names wherever they appear. `clanforget <name>` removes someone.
- **`findroom`:** when the map marker is lost, lists the map rooms with the same name as yours. `findroom <part of a name>` finds any room.
- **Portals that lead back:** `travel` and `healer` can take a portal back to your clan's portal room. Save one with `addreturn <name>`. Shalonesti's is already set.
- The map marker is better at telling apart rooms with the same name.
- **Map:** The Eldritch Circle, A Sambe an Strategime, and more doors around the Shalonesti Clan Hall and the Circle of Heavens.

## v0.3.7 "A Christmas Miracle" (26 December 2026)

**For every platform.** This covers everything since 0.3.5, including the Android-only fixes in 0.3.6 and 0.3.6.1.

### A new map
- **Phone and tablet:** the map fills the screen. Search for an area or room, tap a room to see the way there, then tap **Go**. While you walk it shows how many steps are left and a big **Stop**.
- **Quick places:** Healer, Recall, Portal room and your own saved rooms, one tap each.
- **Mini-map:** a small map floats over the output on phones. Tap it for the full map, or drag it where you like. On a tablet, turn it on with More › Mini-map.
- **Desktop:** the same search, places, Go and Stop, with the map filling the window. **Edit map** brings back the drawing tools, and ⋯ › **All Toolbars and Menus** brings back the old layout.
- **Theme colors:** the map, the route and your marker now match your theme. An open desktop map also changes color as soon as you switch themes.

### PNP updates on their own
- New DSL scripts can now reach you without a new azMUD. When there are some, you'll see "There is a PNP Update available", with a list of what changes. Nothing changes until you choose **Update PNP**.
- Your own scripts, anything you changed, your data and your window layout are left alone. A copy of your session is saved first.
- To check yourself: **More › Check for PNP Updates…**, or the **Help** menu on the desktop.
- Already have DSLMUD? You'll be offered the new scripts below after you update.

### Travel (DSLMUD)
- **`travelhelp`** walks you through setting up travel for your clan and marks the steps you've done.
- `travel` compares walking with your clan's portals and takes the shorter way, then works out the rest of the route from where a portal or recall lands you.
- `addportal <name>`, typed in your clan's portal room, goes through the portal and records where it lands.
- **Ocean travel:** `oceantravel on`, `off` or `auto` for characters who can cross the ocean. Auto goes by race, so type `score` once.
- Loners and dragons can use travel too: `setaffiliation loner` or `setaffiliation dragon`.
- Knighthood and Shalonesti homes, healers and portals are included.
- `addportal`, `addlanding`, `sethealer` and `setportalroom` no longer save a room when the map and the MUD disagree about where you are.
- The map marker corrects itself right after you enter a room, without a message each time, and `mapsync` is better at telling apart rooms with the same name.

### Also new in DSLMUD
- **Questing Investigations:** help with investigation quests. It's off to start with; type `InvestigateOn` to set it up.
- **Damage tracking:** also off to start with. Type `dam` to turn it on, and `damreport` for the totals.
- The status bar shows your gold and the room you're in.
- The `lo` alias is gone.

### Fixed
- **Android:** the command line sits right above the keyboard, with no empty gap under it, on Android 14 and older too.
- **Phone and tablet:** window layouts and settings are saved whenever you leave the app, so an update no longer brings an older layout back.

## v0.3.0.1 (15 December 2026)

### Install

- **Android (phones and tablets):** azMUD offers this update when it starts (or **More › Check for Updates…**).
  Otherwise download the APK below and open it; it installs over earlier versions.
- **iPhone and iPad:** through TestFlight.

### Output

- **Only the top of the split scrolls:** while you read back, the live part below the split stays on the newest output;
  dragging or flicking in it no longer scrolls it. A tap on it still goes back to the end.

## v0.3.0 (12 December 2026)

The touch app now shares its version with the desktop app: one release holds the phone, tablet, Mac, Windows and Linux
builds.

### Output

- **Spinners spin again:** DSL's copyover ("STATUS: Loading Areas. -\|/-\|/…") and other text drawn by moving the cursor
  back and writing over it now show as a single spinning character, as in zMUD and cMUD, instead of leaving every
  frame on the line.

## v0.1.4.1 "sh*t is bananas" (12 December 2026)

Replaces 0.1.4.

### Install

- **Android (phones and tablets):** azMUD 0.1.2 and later offer this update when they start (or **More › Check for
  Updates…**). Otherwise download the APK below and open it; it installs over earlier versions, 0.1.4 included.
- **iPhone and iPad:** through TestFlight.

### Connection

- **Keep Connection Alive runs only while connected** (Android and iOS). With the option on, it starts when a session
  connects and stops when the last one disconnects or closes, instead of running from the moment azMUD opens: on
  Android its service and notification, on iOS the silent audio. The option itself stays on (its tick shows the choice, connected or not).

### Menus

- **The phone's More menu is more compact** (shorter rows, smaller text) and **scrolls inside the screen**: a long menu
  ran off the bottom, so the last items (Check for Updates…) could not be reached on smaller phones.

## v0.1.3.1 "Muffin Button" (8 December 2026)

Replaces 0.1.3, which went out earlier the same evening without the last few changes.

### Install

- **Android (phones and tablets):** azMUD 0.1.2 and 0.1.3 offer this update when they start (or **More › Check for
  Updates…**). Otherwise download the APK below and open it; it installs over either.
- **iPhone and iPad:** through TestFlight, as 0.1.3 (6): Apple allows only three numbers in a version.

### Connection

- **Keep Connection Alive in Background is on by default,** so the game stays connected when azMUD leaves the screen or
  the screen locks. Turn it off under Windows (or More); that choice is remembered. On Android its notification shows
  from the start.

### Floating buttons

- A package's push buttons now show on the phone and the iPad: each floats over the output as a round button while its
  class is on. Tap to run it, drag to move it; it keeps its spot and stays on screen when the keyboard opens or the
  device turns. An emoji caption makes the icon.

### Chat

- **The language button lists only the languages your character can speak.** At login azMUD asks the game (`speak`)
  without showing it, and keeps each character's list. Typing `speak` yourself updates it too, and **Refresh languages**
  at the bottom of the menu asks again. Until a character's list is known, every language is offered.
- Dragon is listed when the game lists it (dragons and alterforms), replacing 0.1.2's check of race and affects.

### DSLMUD's settings

- **Class scripts switch themselves:** at login a silent `group` (no echo, its lines hidden) reads your class from your own
  line (`[51 Ovt] Dontei …`) and turns on that class's folder in ClassScripts, turning the others off: Priest › Priestly,
  Runesmith › Runesmith, Mentalist › Mentalism, Ovate › ovate, Shaman › Shamanism, Bard › Bardic. `classon <class>` does
  it by hand. Other folders (Gemming, NecroGather, BrewClasses, Enchanting…) are left as you set them.
- **🍅 Killer tomato button** in the ovate folder: `grow 'killer tomato'`, floating while ovate is on.
- Logging out ("Alas, all good things must come to an end.") turns ovate and Bardic off with the other class folders.
- **Updates arrive without a Reset Session:** when a new version of azMUD brings a changed DSLPNP, its settings replace
  the ones of the same name in your DSLMUD session (the same class, kind and name, or for an unnamed trigger the same
  pattern), and settings it adds appear. Anything you made yourself, or that DSLPNP no longer has, stays as it is.
  Variables you already have keep their values, and classes keep whether you had them on.

### Scripts

- `#ALARM +4 {...}` works as in cMUD: a time without braces was taken for the name of an alarm ("alarm +4 not found").

## v0.1.2 "Limit Break Edition" (8 December 2026)

### Android

- **Updates in the app:** when a newer test build is on GitHub, azMUD offers it when it starts, with the release notes,
  and **More › Check for Updates…** looks on request. **Update** downloads it with a progress bar and opens Android's
  install screen; your sessions and settings stay. The first time, Android asks to allow azMUD to install apps.
- **Export works on Android:** More › Export as cMUD XML… and Export as cMUD Package… failed ("Export failed:
  Arg_NotSupportedException" / "Xml_CannotStartDocumentOnFragment"). Save Log As… and layout exports had the same
  file problem.

### iPhone and iPad

- **Keep Connection Alive holds through music and interruptions:** iOS could stop the keep-alive's silent sound (music
  starting, Siri, a call or an alarm, a notification's sound, headphones or Bluetooth changing) and it never started
  again, so the connection dropped once the screen locked. It now starts again each time, and is checked whenever azMUD
  goes to the background.

### Chat

- Dragon joins the language button's list only while the character is a dragon or alterformed.

### DSLMUD's settings

- @Character comes from the game's GMCP login data instead of `whoami`.

## v0.1.1-test (8 December 2026)

### Install

- **Android (phones and tablets):** download `azMUD-android-0.1.1.apk` below and open it; it installs over 0.1.0.
- **iPhone and iPad:** through TestFlight (ask to be invited).

### 8 December 2026

**Themes (phones, tablets and the desktop app)**

- Eight themes: **Tavern** (the look so far), **Midnight**, **Phosphor Terminal**, **Nightshade**, **Deep Sea**,
  **Forge**, **Moss and Stone** and **High Contrast**.
- Phones and tablets: **Preferences › Theme**, the first section, with a colour swatch for each. A tap recolours the
  whole app at once (bars, menus, buttons, the package editor, floating windows, the vitals, the selection), with no
  restart, and the app opens in that theme next time. One theme for every session. Titles use Cinzel in Tavern and the
  interface font in the others.
- Desktop: **Options › Theme** lists them after Dark, Light and Follow the System, as does **Preferences › User
  Interface › Theme**; the change is live and remembered.
- The game's own colours are never changed.

**Chat (phones)**

- **Group tells** have their own **Group** window, replying with `gt`; **Tells** now holds private tells only.
- New windows, each with a reply box: **Newbie** (`newbie`), **Bloodbath** (`bbchat`) and **Telepathy** (`telepath`).
- A **language button** in the reply box on Gossip (and cgossip), Clan, Tells and Kingdom: Common, Elvish, Dwarvish,
  Goblin, Gnomish, Ogre, Minotaur, Yinnish, Kender, Leonine, Althainian, Arkanian, New Thalosian or Verminasian, sent as
  `speak <language>`. It shows the language the game reports over GMCP, so it follows a `speak` typed anywhere.
- The channel chips are **one row** that you drag sideways; the chosen channel stays in view.
- **Rearrange the channel chips:** press and hold one until it lifts, drag it along the row and let go. The order is
  kept with the session. Holding without moving still opens its menu; All stays first.

**Package editor (phones and tablets)**

- A **Classes** chip after All: every class at once (with where it sits), each with its on/off switch, to find one or
  turn it on or off quickly; the search narrows it.

**Menus (phones and tablets)**

- Items that switch something on or off (Keep Connection Alive, the windows under Windows, Movement Buttons, Start/Stop
  Log) and Larger/Smaller Text leave the menu open and show their new state at once; tap outside to close it.

- **Menus a finger can scroll:** dragging across a menu no longer picks the item you let go on (or closes it); only a
  tap picks one. Touch outside a menu to close it.
- **Menus opened by holding** (a saved session's Reset Session…, the Vitals' sizes) stay open when the finger moves or
  lifts; the lift no longer opens what was held or scrolls the list behind it.
- **DSLMUD's Chat windows update by themselves:** when the app's DSLMUD settings bring new captures, the session's
  Captures class is replaced with the app's on the next launch, without a Reset Session (other settings are kept).

**Desktop work brought into this branch**

- The package editor's **multi-select** (⌘/Ctrl-click, Shift-click) and dragging several settings at once.
- **GB18030** text from MUDs (from v0.2.19), and the two macOS fixes for dragging settings and sessions.

### 6 December 2026

**Chat (phones)**

- **Reply from Chat:** pick a window's chip and a reply box appears along the bottom. "hi all" on Gossip sends
  `gossip hi all`; Clan, Kingdom, OCLAN, OOC and the rest work the same way. On Tells it sends `tell <name> …`, with the
  name filled in from whoever told you something last (tap it to change). Press and hold a chip › **Set reply
  command…** to give any other window its own command, or none.
- Tap the gold chip to switch commands: Kingdom `king` ⇄ `oking`, Gossip `gossip` ⇄ `cgossip`, Ask/Answer `ask` ⇄
  `answer`.
- New windows with reply boxes: **Auction** (`auction`) and **Ask/Answer**.

**iOS**

- Version 0.1.0 on TestFlight; `build/mobile.sh ios-publish` takes `IOS_VERSION` and `IOS_BUILD` (one higher for every
  upload).

### DSLMUD's settings

The DSLMUD session's scripts are kept out of git. New captures reach a device by themselves (the Captures class is
updated on launch); for the rest, press and hold DSLMUD in the session list › **Reset Session…** (this also undoes
settings changed on that device).

- Captures for Auction, Ask/Answer, group tells (apart from tells), Newbie, Bloodbath and Telepathy.
- The "You are logged in as" trigger sets @Character again, the experience triggers fire, and Musen and Amenadiel are
  out of the name lists.

## v0.1.0-test (5 December 2026)

The first test build of azMUD for touch screens. It runs the same engine as the desktop app (zScript, Lua, GMCP,
triggers, aliases, variables, classes) and reads the desktop's sessions, settings and layout files.

### Install

- **Android (phones and tablets):** download `azMUD-android-0.1.0.apk` below and open it. Android asks once to allow
  installs from your browser or file app.
- **iPhone and iPad:** not downloadable yet. Test builds are installed from a Mac with Xcode (`build/mobile.sh ios-run`);
  TestFlight will follow.

### Sessions

- Comes with one session ready to use: **DSLMUD** (dsl.dsl-mud.org, port 443), with its scripts and window layout
  already loaded.
- Press and hold DSLMUD in the session list to **Reset Session…** (loads the built-in settings again).
- Import and export settings through the system's file picker: cMUD XML, .pkg, zMUD and azMUD files in; cMUD XML or
  .pkg out.
- Keep Connection Alive in Background (Windows menu), so the game stays connected while azMUD is not on screen.

### Phones

- Bottom tabs: **Output**, **Chat**, **Scripts** and **More**; the tab bar stays put when the keyboard opens.
- **Chat** gathers every window the scripts capture to (#CAP / #CAPTURE), with a filter chip for each (Tells, Gossip,
  Clan…) and unread counts. Hold a chip to hide that window from Chat.
- **Affects** open from the shield button at the top and float over the game text instead of pushing it down.
- **Vitals:** one row of HP, MP and MV bars with the numbers above them. Press and hold for Small (the default), Medium,
  Large or Hide.
- The scripts' **status line** shows as a strip under the session name, in smaller text.
- **Movement pad:** the compass button beside the command line opens a pad with all ten directions plus look and scan.
  Drag its handle to move it anywhere; double-tap the handle to put it back.
- The command line sits right on top of the keyboard. The keyboard stays up between commands, and tapping the game text
  puts it away.

### Tablets (iPad and Android)

- Laid out like the desktop: a toolbar with the desktop's icons, dockable panes that can be dragged, split and resized,
  named windows as tabs, gauges and a status bar.
- Window layouts: Save Layout, Save Layout As…, Load Layout and Save as Default Layout, plus import and export of the
  desktop's layout files.
- The toolbar can be hidden with the small floating pill.
- **Package editor** and **Preferences** open in floating windows over the game: drag the top bar to move them, drag the
  corner to resize, ⤢ to fill the screen, ✕ to close. Wide windows show the list and the details side by side.

### Package editor (all devices)

- Classes appear as folders, each with its own on/off switch. A class that is off says so, so you can see at a glance
  why its triggers aren't firing.
- Chips for All, Triggers, Aliases, Variables and the rest, with counts; a search across names, patterns and scripts.
- Every row has an on/off switch. Press and hold a row for Turn off, Edit, Duplicate, Move to class, Test against a line
  and Delete.
- A setting opens on its own page, showing only the fields for its kind. Save is at the top, and a dot shows unsaved
  changes; leaving asks before throwing them away.
- **Test a trigger:** paste a line from the game and see straight away whether it matches and what %1, %2… would be.
- Pick a setting's class from the class tree instead of typing it, or make a new class there.

### Preferences (all devices)

- A list of sections, each showing how it is set: Text, Word wrap, Command line, Logging, Bell and notifications,
  Anti-spam.
- Font and size (monospaced fonts first), word wrap, whether the command line clears after sending (off by default, the
  cMUD way: the last command stays, selected), logging, and anti-spam.

### Game text

- **Select and copy:** press and hold a word to select it, drag the handles across as many lines as you need, then Copy
  (or Whole lines). New lines don't move the text while you select.
- Split scrollback: while you read back, the live game continues in a strip underneath.
- The MUD's colours, status items and #STWIN status window shown in colour.

### Logs, bell and notifications

- More › Start Log, Stop Log and Save Log As…; #LOG and #WRITELOG; plain text, ANSI or HTML, with optional timestamps
  and logging on connect.
- The MUD's bell and #BEEP play the system sound while azMUD is open.
- Notifications for tells (and any lines you choose) while azMUD is in the background.

### Look

- The "Tavern" style: warm dark browns and gold, Cinzel titles and Source Sans 3 text.
- Autocorrect and automatic capitals are off everywhere, so commands are typed as you mean them.

### Known gaps

- iPhone and iPad builds are not downloadable yet (TestFlight to come).
- Tablet floating windows don't come to the front when tapped; reopen one from the toolbar to bring it forward.
- Settings changed on a device stay on that device; Reset Session… brings back the built-in DSLMUD settings.
