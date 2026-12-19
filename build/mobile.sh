#!/usr/bin/env bash
# The touch app's build commands in one place: build, run and publish for iOS (iPhone/iPad) and Android, and the Mac
# preview. Run from anywhere in the repo:
#
#   build/mobile.sh pull             get the latest commits (git pull fork cross-platform)
#   build/mobile.sh ios-build        build for a device (Release, ios-arm64)
#   build/mobile.sh ios-run          build and install on the device, then start it
#   build/mobile.sh ios-publish      an .ipa (signed as for ios-run unless CODESIGN_KEY / CODESIGN_PROVISION are set)
#                                    For TestFlight: CODESIGN_KEY="Apple Distribution: …" CODESIGN_PROVISION="<profile name>"
#                                    IOS_VERSION=0.1.0 IOS_BUILD=<one more than the last upload>
#                                    With CODESIGN_KEY set, the Apple Watch app (watch/) is built and put inside the .ipa,
#                                    signed with the profile WATCH_PROVISION (default AzmudWatch); IOS_WATCH=0 leaves it out
#   build/mobile.sh android-build    build the Android app (Release)
#   build/mobile.sh android-run      install and start on a connected Android device or a running emulator
#                                    (ANDROID_DEVICE=<serial from adb devices> to pick one)
#   build/mobile.sh android-publish  an .apk (debug-signed unless ANDROID_KEYSTORE is set, see below)
#                                    ANDROID_VERSION=0.1.1 ANDROID_BUILD=<one more than the last APK> for an update
#   build/mobile.sh wear-publish     the Galaxy Watch (Wear OS) app: artifacts/azMUD-wear-<version>.apk, signed with the
#                                    Android app's key (ANDROID_KEYSTORE as below, else .NET's debug key, as the APKs are)
#                                    ANDROID_VERSION=0.3.1 ANDROID_BUILD=<one more than the last> as for android-publish
#   build/mobile.sh wear-run         build and install it on a watch or watch emulator (WEAR_DEVICE=<serial from adb devices>)
#   build/mobile.sh map-fetch        download Shattered Archive's world map into src/AzMud.Mobile/Presets/Maps (not in git),
#                                    so the next iOS and Android builds ship with it
#   build/mobile.sh mac-phone        the phone layout in a window on the Mac
#   build/mobile.sh mac-tablet       the tablet layout in a window on the Mac
#
# Every command keeps its full output in artifacts/<command>.log and ends with the errors, if any, or "succeeded".
#
# The iOS device: IOS_DEVICE, or the first line of build/mobile.local (not in git, see .gitignore), e.g.
#   echo 00008140-0000000000000000 > build/mobile.local
# (xcrun devicectl list devices shows the identifiers.)
#
# Android signing for publish (all optional; never commit a keystore):
#   ANDROID_KEYSTORE=/path/to/azmud.keystore ANDROID_KEY_ALIAS=azmud ANDROID_KEYSTORE_PASS=... build/mobile.sh android-publish
set -uo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
cd "$root" || exit 1
mkdir -p artifacts

command="${1:-}"
log="artifacts/${command:-help}.log"

device() {
    local id="${IOS_DEVICE:-}"
    if [[ -z "$id" && -f build/mobile.local ]]; then id="$(head -n 1 build/mobile.local | tr -d '[:space:]')"; fi
    if [[ -z "$id" ]]; then
        echo "No iOS device: set IOS_DEVICE or put its identifier in build/mobile.local (xcrun devicectl list devices)." >&2
        exit 1
    fi
    echo "$id"
}

# Android's tools need Java 21 and the SDK.
android_env() {
    if [[ -z "${JAVA_HOME:-}" ]] && /usr/libexec/java_home -v 21 >/dev/null 2>&1; then
        export JAVA_HOME="$(/usr/libexec/java_home -v 21)"
    fi
    export ANDROID_HOME="${ANDROID_HOME:-$HOME/Library/Android/sdk}"
    # The trimming step runs in a separate .NET task host that needs to be told where dotnet is.
    if [[ -z "${DOTNET_HOST_PATH:-}" ]] && command -v dotnet >/dev/null 2>&1; then
        local dotnet_path
        dotnet_path="$(command -v dotnet)"
        while [[ -L "$dotnet_path" ]]; do
            local target
            target="$(readlink "$dotnet_path")"
            [[ "$target" == /* ]] && dotnet_path="$target" || dotnet_path="$(dirname "$dotnet_path")/$target"
        done
        export DOTNET_HOST_PATH="$dotnet_path"
    fi
}

# The Apple Watch app (watch/AzmudWatch, Swift) inside an .ipa: built with the iPhone app's version and build number,
# signed with its own profile (its own app ID, com.azmud.ios.watchkitapp), put in the app's Watch folder, and the iPhone
# app signed again over it (its signature covers what is inside).
embed_watch() {
    local ipa key work app version build
    ipa="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
    key="$CODESIGN_KEY"
    work="$root/artifacts/watch-embed"
    rm -rf "$work" "$root/artifacts/watch-build"
    mkdir -p "$work"
    unzip -q "$ipa" -d "$work" || exit 1
    app="$(ls -d "$work"/Payload/*.app | head -n 1)"
    version="$(/usr/libexec/PlistBuddy -c 'Print CFBundleShortVersionString' "$app/Info.plist")"
    build="$(/usr/libexec/PlistBuddy -c 'Print CFBundleVersion' "$app/Info.plist")"
    log="artifacts/ios-watch.log"
    run xcodebuild -project watch/AzmudWatch.xcodeproj -target AzmudWatch -configuration Release -sdk watchos \
        "SYMROOT=$root/artifacts/watch-build" "MARKETING_VERSION=$version" "CURRENT_PROJECT_VERSION=$build" \
        CODE_SIGN_STYLE=Manual "CODE_SIGN_IDENTITY=$key" "PROVISIONING_PROFILE_SPECIFIER=${WATCH_PROVISION:-AzmudWatch}" build
    mkdir -p "$app/Watch"
    cp -R "$root/artifacts/watch-build/Release-watchos/AzmudWatch.app" "$app/Watch/" || exit 1
    codesign -d --entitlements - --xml "$app" > "$work/entitlements.plist" 2>/dev/null || exit 1
    codesign -f -s "$key" --entitlements "$work/entitlements.plist" "$app" || exit 1
    codesign --verify --deep --strict "$app" || exit 1
    rm -f "$work/entitlements.plist" "$ipa.new"
    (cd "$work" && zip -qry "$ipa.new" .) || exit 1
    mv "$ipa.new" "$ipa"
    echo "Apple Watch app $version ($build) added to $(basename "$ipa")"
}

# Runs a command, keeping its output in the log, and ends with its errors or "succeeded".
run() {
    echo "> $*" | tee "$log"
    "$@" 2>&1 | tee -a "$log"
    local status=${PIPESTATUS[0]}
    echo
    if [[ $status -ne 0 ]] || grep -qE ": error [A-Z]+[0-9]+" "$log"; then
        echo "---- errors (full output in $log) ----"
        grep -E ": error |error:" "$log" | sed "s|$root/||g" | sort -u | head -40
        exit 1
    fi
    echo "---- $command succeeded (output in $log) ----"
}

case "$command" in
    pull)
        run git pull fork cross-platform
        ;;
    ios-build)
        run dotnet build src/AzMud.iOS -c Release -r ios-arm64
        ;;
    ios-run)
        id="$(device)" || exit 1
        # dotnet run looks for the app next to the project, so it runs from the project folder.
        cd src/AzMud.iOS || exit 1
        log="$root/$log"
        run dotnet run -c Release -r ios-arm64 --device "$id"
        ;;
    ios-publish)
        signing=()
        [[ -n "${CODESIGN_KEY:-}" ]] && signing+=("-p:CodesignKey=$CODESIGN_KEY")
        [[ -n "${CODESIGN_PROVISION:-}" ]] && signing+=("-p:CodesignProvision=$CODESIGN_PROVISION")
        # TestFlight: every upload needs a higher build number (IOS_BUILD), and the version people see is IOS_VERSION.
        [[ -n "${IOS_VERSION:-}" ]] && signing+=("-p:ApplicationDisplayVersion=$IOS_VERSION")
        [[ -n "${IOS_BUILD:-}" ]] && signing+=("-p:ApplicationVersion=$IOS_BUILD")
        run dotnet publish src/AzMud.iOS -c Release -r ios-arm64 -p:ArchiveOnBuild=true ${signing[@]+"${signing[@]}"}
        ipa="$(find src/AzMud.iOS/bin/Release -name "*.ipa" -mmin -10 2>/dev/null | head -n 1)"
        if [[ -n "${CODESIGN_KEY:-}" && "${IOS_WATCH:-1}" != 0 && -n "$ipa" ]]; then
            embed_watch "$ipa"
        elif [[ -z "${CODESIGN_KEY:-}" ]]; then
            echo "(No Apple Watch app: it is added only with CODESIGN_KEY, signed for TestFlight.)"
        fi
        echo "$ipa"
        ;;
    android-build)
        android_env
        run dotnet build src/AzMud.Android -c Release -f net10.0-android
        ;;
    android-run)
        android_env
        # Build, install and start in one go (dotnet run's separate deploy step loses track of dotnet).
        # With more than one emulator or device: ANDROID_DEVICE=emulator-5556 (a serial from `adb devices`).
        if [[ -n "${ANDROID_DEVICE:-}" ]]; then
            run dotnet build src/AzMud.Android -t:Run -c Release -f net10.0-android "-p:AdbTarget=-s $ANDROID_DEVICE"
        else
            run dotnet build src/AzMud.Android -t:Run -c Release -f net10.0-android
        fi
        ;;
    android-publish)
        android_env
        signing=()
        if [[ -n "${ANDROID_KEYSTORE:-}" ]]; then
            signing+=(-p:AndroidKeyStore=true "-p:AndroidSigningKeyStore=$ANDROID_KEYSTORE"
                "-p:AndroidSigningKeyAlias=${ANDROID_KEY_ALIAS:-azmud}"
                -p:AndroidSigningStorePass=env:ANDROID_KEYSTORE_PASS -p:AndroidSigningKeyPass=env:ANDROID_KEYSTORE_PASS)
        fi
        # The version people see (ANDROID_VERSION) and the number that must go up for an update to install (ANDROID_BUILD).
        [[ -n "${ANDROID_VERSION:-}" ]] && signing+=("-p:ApplicationDisplayVersion=$ANDROID_VERSION")
        [[ -n "${ANDROID_BUILD:-}" ]] && signing+=("-p:ApplicationVersion=$ANDROID_BUILD")
        run dotnet publish src/AzMud.Android -c Release -f net10.0-android ${signing[@]+"${signing[@]}"}
        ls -1 src/AzMud.Android/bin/Release/net10.0-android/publish/*.apk 2>/dev/null
        ;;
    wear-publish|wear-run)
        android_env
        wear_args=()
        [[ -n "${ANDROID_VERSION:-}" ]] && wear_args+=("-PwearVersion=$ANDROID_VERSION")
        [[ -n "${ANDROID_BUILD:-}" ]] && wear_args+=("-PwearBuild=$ANDROID_BUILD")
        cd wear || exit 1
        log="$root/$log"
        run ./gradlew --console=plain assembleRelease ${wear_args[@]+"${wear_args[@]}"}
        cd "$root" || exit 1
        version="$(grep -o 'wearVersion") as String?) ?: "[^"]*' wear/app/build.gradle.kts | sed 's/.*"//')"
        version="${ANDROID_VERSION:-$version}"
        apk="artifacts/azMUD-wear-$version.apk"
        cp wear/app/build/outputs/apk/release/app-release.apk "$apk" || exit 1
        echo "$apk"
        if [[ "$command" == wear-run ]]; then
            target=()
            [[ -n "${WEAR_DEVICE:-}" ]] && target=(-s "$WEAR_DEVICE")
            "$ANDROID_HOME/platform-tools/adb" ${target[@]+"${target[@]}"} install -r "$apk" || exit 1
            "$ANDROID_HOME/platform-tools/adb" ${target[@]+"${target[@]}"} shell am start -n com.azmud.android/com.azmud.wear.MainActivity
        fi
        ;;
    map-fetch)
        run dotnet run --project build/mapfetch -- "$root/src/AzMud.Mobile/Presets/Maps/DSLMud.dbm"
        ;;
    mac-phone)
        export AZMUD_PHONE=1
        run dotnet run --project src/AzMud.Mobile.Desktop
        ;;
    mac-tablet)
        export AZMUD_PHONE=0
        run dotnet run --project src/AzMud.Mobile.Desktop
        ;;
    *)
        sed -n '2,32p' "$0" | sed 's/^# \{0,1\}//'
        if [[ -n "$command" ]]; then exit 1; fi
        ;;
esac
