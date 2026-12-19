# azMUD for Galaxy Watch (Wear OS)

The companion of the Android app, for Galaxy Watch4 and later (Wear OS 3+): the phone's azMUD keeps the MUD connection,
and the watch shows and sends. The same screens and messages as the Apple Watch app (`watch/`):

- **Vitals**: the character, the connection, the room and the tick, HP/Mana/Moves bars, what is unread, **Group** and
  **Check for Updates**.
- **Chat**, **Affects** and **Commands**: the pages below it (swipe up, or turn the bezel).
- A window's lines and **Reply** (speak or type with the watch's own input, or a quick reply; the language for gossip,
  clan, tells and kingdom).

Kotlin with Compose (foundation and Wear navigation only), Google's Wearable Data Layer for the link: the phone puts the
state in the data item `/azmud/state` (JSON) and the watch sends commands and replies as messages on `/azmud/to-phone`
(the phone side: `src/AzMud.Android/WearLink.cs`, `src/AzMud.Mobile/Watch.cs`).

**The Data Layer links only apps with the same application ID and signing key**: this app's ID is the Android app's,
`com.azmud.android`, and it is signed with the same key (`ANDROID_KEYSTORE`, or .NET's debug key when the phone APKs are
debug-signed).

## Building

    build/mobile.sh wear-publish     # artifacts/azMUD-wear-<version>.apk; attach it to the GitHub release
    build/mobile.sh wear-run         # also installs it on a watch or emulator (WEAR_DEVICE=<serial>)

Needs the Android SDK and Java 21 (as for the Android app); the Gradle wrapper downloads Gradle the first time. Or open
this folder in Android Studio.

## Installing

The first time, with `adb` over Wi-Fi: on the watch, Settings › Developer options › Wireless debugging, then
`adb pair` and `adb connect` with what it shows, and `adb install azMUD-wear-<version>.apk`.

## Updates

Both ways round, from the GitHub release's `azMUD-wear-<version>.apk`:

- **On the watch:** it checks when the app opens (at most once a day) and on Vitals › Check for Updates.
- **From the phone:** when the watch is connected and a newer watch app is out, the phone's update card offers
  **Update Watch**; the watch (with azMUD open) downloads it.

Either way Android asks on the watch before installing. The first time it also asks to allow azMUD to install apps; on
a watch without that setting: `adb shell appops set com.azmud.android REQUEST_INSTALL_PACKAGES allow`.

## Trying it without a watch

Android Studio › Device Manager: a **Wear OS Large Round** emulator and a phone emulator with **Google Play**, then the
phone's menu › Pair Wearable. Install the Android app on the phone emulator and `build/mobile.sh wear-run` on the watch.
