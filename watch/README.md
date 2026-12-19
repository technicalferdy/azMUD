# azMUD for Apple Watch

A companion app (SwiftUI, watchOS 10+): the iPhone keeps the MUD connection, and the watch shows and sends.

- **Vitals**: the character, the connection, the room (GMCP), the tick (a status item reading "Tick: N", DSLPNP's
  TickBar), the gauges as bars, and Chat with what is unread.
- **Chat** (its own page, after Vitals): each captured window, newest first; a window's lines and **Reply** (dictate, scribble, or a quick reply),
  sent with the window's reply command as on the phone (a tells window: `tell <who last told you>`).
- **Commands** (swipe up from Vitals): the eight directions, look, rest and drink.
- **Affects** (its own page, after Chat): the status window's affects, line by line, sent whenever they change.
- **Group**: each member's HP, mana and moves, from DSL's `group` (asked for quietly when the screen opens; the phone
  keeps the reply off its output).
- A strong tap on the wrist when the connection drops (and a notification when azMUD is in the background).
- **Language** on Reply for gossip, clan, tells and kingdom: the languages the character can speak (`speak <language>`).

The iPhone side is `src/AzMud.iOS/WatchLink.cs` (WatchConnectivity) and `src/AzMud.Mobile/Watch.cs` (what is sent).
Messages are one JSON string under the key `json` both ways.

## Building

`build/mobile.sh ios-publish` with `CODESIGN_KEY` set builds this project with `xcodebuild`, puts it in the .ipa's
`Watch` folder and signs the iPhone app again. It needs the App Store profile **AzmudWatch** (app ID
`com.azmud.ios.watchkitapp`) installed on the Mac (`WATCH_PROVISION` names another). `IOS_WATCH=0` leaves it out.

To try the screens alone: open `AzmudWatch.xcodeproj` in Xcode and run it in a watch simulator (it shows "Open azMUD
on your iPhone" until a phone answers).
