#!/usr/bin/env bash
# Builds one release for every platform into artifacts/, one after another, and says at the end what is there and what
# failed (one that fails does not stop the others).
#
#   build/release-all.sh <version> <android-build> <ios-build>       e.g. build/release-all.sh 0.3.7 20 23
#   ONLY="ios android" build/release-all.sh 0.3.7 20 23              some of: mac windows linux android wear ios
#
# The build numbers are one more than the last APK's and the last TestFlight upload's. iOS signing: CODESIGN_KEY (else
# "Apple Distribution") and CODESIGN_PROVISION (else "Azmud"). Android signing: as build/mobile.sh android-publish.
set -uo pipefail
[[ $# -eq 3 ]] || { sed -n '2,10p' "$0"; exit 2; }
version="$1"; android="$2"; ios="$3"
cd "$(dirname "$0")/.." || exit 1
mkdir -p artifacts
only="${ONLY:-mac windows linux android wear ios}"
failed=()

step() {
    local name="$1"; shift
    [[ " $only " == *" $name "* ]] || return 0
    printf '\n======== %s ========\n' "$name"
    "$@" || { failed+=("$name"); echo "**** $name failed ****"; }
}

mac() {
    build/package-macos.sh --universal --zip --version "$version" && build/package-macos.sh --per-arch --zip --version "$version"
}
windows() {
    command -v pwsh >/dev/null || { echo "PowerShell (pwsh) was not found."; return 1; }
    pwsh -File build/package-windows.ps1 -Version "$version"
}
linux() { build/package-linux.sh --version "$version"; }
android() {
    ANDROID_VERSION="$version" ANDROID_BUILD="$android" build/mobile.sh android-publish &&
        cp src/AzMud.Android/bin/Release/net10.0-android/com.azmud.android-Signed.apk "artifacts/azMUD-$version-android.apk"
}
wear() { ANDROID_VERSION="$version" ANDROID_BUILD="$android" build/mobile.sh wear-publish; }
ios() {
    # The App Store takes three numbers at most: a hotfix (0.3.7.2) goes up as its full version (0.3.7), with a new build number.
    local full="$version"
    local version; version="$(echo "$full" | cut -d. -f1-3)"
    CODESIGN_KEY="${CODESIGN_KEY:-Apple Distribution}" CODESIGN_PROVISION="${CODESIGN_PROVISION:-Azmud}" \
        IOS_VERSION="$version" IOS_BUILD="$ios" build/mobile.sh ios-publish || return 1
    local ipa
    ipa="$(find src/AzMud.iOS/bin/Release -name '*.ipa' -mmin -20 | head -n 1)"
    [[ -n "$ipa" ]] && cp "$ipa" "artifacts/azMUD-$version-ios-build$ios.ipa"
}

# The desktop app first, plainly: an error in the code shows here in a minute, not after the long builds.
if [[ "$only" == *mac* || "$only" == *windows* || "$only" == *linux* ]]; then
    echo "======== checking the code ========"
    dotnet build src/AzMud.App -c Release -nologo -v q -clp:ErrorsOnly || { echo "**** The code does not build: nothing was packaged. ****"; exit 1; }
fi
for name in mac windows linux android wear ios; do step "$name" "$name"; done

printf '\n======== azMUD %s ========\n' "$version"
find artifacts artifacts/macos artifacts/windows artifacts/linux -maxdepth 1 -type f \( -name "azMUD*$version*" -o -name "azMUD*-ios-build$ios.ipa" \) -mmin -240 -exec ls -lh {} + | awk '{print $5, $NF}' | sort -u -k2
if [[ ${#failed[@]} -gt 0 ]]; then
    echo; echo "FAILED: ${failed[*]}"; exit 1
fi
echo; echo "Everything built."
