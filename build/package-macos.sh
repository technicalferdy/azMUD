#!/usr/bin/env bash
# Builds azMUD.app for macOS and packs it into a .dmg (and optionally a .zip).
#
#   build/package-macos.sh                    universal app (Apple Silicon + Intel) -> artifacts/macos/azMUD-<v>-macos-universal.dmg
#   build/package-macos.sh --per-arch         one app per architecture -> azMUD-<v>-macos-arm64.dmg, -x64.dmg
#   build/package-macos.sh --arch arm64       a single architecture
#
# Options:
#   --universal | --per-arch | --arch arm64|x64   bundle layout (default: --universal)
#   --version X        version to stamp (default: from git tags, MinVer; see Directory.Build.props)
#   --sign IDENTITY    codesign identity, e.g. "Developer ID Application: Name (TEAMID)". A real identity also enables
#                      the hardened runtime with build/macos/azMUD.entitlements.
#                      Default: the local signing identity of build/macos-signing.sh when it exists (the same code
#                      identity for every build, so the Keychain keeps trusting azMUD), else ad-hoc ("-").
#   --adhoc            ad-hoc signing even when the local signing identity exists
#   --no-r2r           skip ReadyToRun (smaller, slower startup)
#   --no-trim          don't trim (PublishTrimmed=false; the default trims, see README "ReadyToRun and trimming")
#   --zip              also write a .zip of the app (ditto; what notarytool wants for an app)
#   --no-dmg           don't build the .dmg
#   --smoke-test [S]   launch the built app with --loopback for S seconds (default 8), check it stays up, that the
#                      native libraries load from inside the bundle, and that stderr has no exceptions
#   --out DIR          output folder (default: artifacts/macos)
#
# Why "universal" is not a plain `lipo` of two publishes: lipo merges Mach-O files only. A self-contained .NET app
# also contains architecture-specific *managed* files (System.Private.CoreLib.dll and, with ReadyToRun, every
# precompiled assembly), which cannot be merged. So the universal bundle keeps one complete self-contained tree per
# architecture (Contents/MacOS/arm64/, Contents/MacOS/x64/) and the main executable Contents/MacOS/azMUD is a lipo'd
# universal .NET app host whose arm64 slice starts arm64/AzMud.App.dll and whose x86_64 slice starts x64/AzMud.App.dll.
# macOS picks the slice, the bundle identity (menu, Dock icon, Info.plist) stays that of azMUD.app. The price is size:
# the universal app is the two trees side by side (see README for numbers); --per-arch halves the download.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PROJECT="$ROOT/src/AzMud.App/AzMud.App.csproj"
APPHOST_NAME="AzMud.App"            # the SDK's app host (named after the assembly)
EXE_NAME="azMUD"                    # CFBundleExecutable
BUNDLE_ID="com.azmud.client"

LAYOUT="universal"; ARCHS="arm64 x64"
VERSION=""; SIGN_ID=""; R2R=true; TRIM=true; MAKE_ZIP=false; MAKE_DMG=true; SMOKE=0
OUT="$ROOT/artifacts/macos"

while [ $# -gt 0 ]; do
  case "$1" in
    --universal) LAYOUT="universal"; ARCHS="arm64 x64" ;;
    --per-arch)  LAYOUT="per-arch"; ARCHS="arm64 x64" ;;
    --arch)      LAYOUT="per-arch"; ARCHS="$2"; shift ;;
    --version)   VERSION="$2"; shift ;;
    --sign)      SIGN_ID="$2"; shift ;;
    --adhoc)     SIGN_ID="-" ;;
    --no-r2r)    R2R=false ;;
    --no-trim)   TRIM=false ;;
    --trim)      TRIM=true ;;     # the default; kept for old command lines
    --zip)       MAKE_ZIP=true ;;
    --no-dmg)    MAKE_DMG=false ;;
    --smoke-test)
      SMOKE=8
      if [ $# -gt 1 ] && [[ "$2" =~ ^[0-9]+$ ]]; then SMOKE="$2"; shift; fi ;;
    --out)       OUT="$2"; shift ;;
    -h|--help)   sed -n '2,30p' "$0"; exit 0 ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
  esac
  shift
done

for a in $ARCHS; do
  case "$a" in arm64|x64) ;; *) echo "unsupported arch: $a (arm64 or x64)" >&2; exit 2 ;; esac
done

log() { printf '\n==> %s\n' "$*"; }

# The local signing identity (build/macos-signing.sh): used unless --sign or --adhoc says otherwise. Its keychain is
# unlocked and put on the search list only while this script runs (codesign finds identities only there), then the
# search list is put back as it was.
LOCAL_SIGN=false
SIGNING="$ROOT/build/macos-signing.sh"
if [ -z "$SIGN_ID" ]; then
  if [ -f "$("$SIGNING" keychain)" ] && [ -n "$("$SIGNING" hash)" ]; then
    LOCAL_SIGN=true
    SIGN_ID="$("$SIGNING" hash)"
    SIGN_KEYCHAIN="$("$SIGNING" keychain)"
    "$SIGNING" unlock
    SAVED_KEYCHAINS="$(security list-keychains -d user | sed -e 's/^[[:space:]]*"//' -e 's/"$//')"
    restore_keychains() { (IFS=$'\n'; security list-keychains -d user -s $SAVED_KEYCHAINS); }
    trap restore_keychains EXIT
    (IFS=$'\n'; security list-keychains -d user -s $SAVED_KEYCHAINS "$SIGN_KEYCHAIN")
  else
    SIGN_ID="-"
  fi
fi

if [ -z "$VERSION" ]; then
  # From git tags (MinVer, see Directory.Build.props): 1.2.3 on a tagged commit, else 1.2.4-alpha.0.N.
  VERSION="$(dotnet msbuild "$PROJECT" -restore -t:MinVer -getProperty:MinVerVersion -nologo | tr -d '[:space:]')"
fi
SHORT_VERSION="${VERSION%%-*}"      # CFBundleShortVersionString must be numeric (1.2.3)
SHORT_VERSION="${SHORT_VERSION%%+*}"
COPYRIGHT="$(dotnet msbuild "$PROJECT" -getProperty:Copyright -nologo | sed 's/^[[:space:]]*//;s/[[:space:]]*$//')"
SIGN_NAME="$SIGN_ID"
$LOCAL_SIGN && SIGN_NAME="local identity $SIGN_ID"
[ "$SIGN_ID" = "-" ] && SIGN_NAME="ad-hoc"
log "azMUD $VERSION ($LAYOUT: $ARCHS; ReadyToRun=$R2R; trimmed=$TRIM; signing: $SIGN_NAME)"

# ------------------------------------------------------------------ icon
ICNS="$ROOT/build/icon/azMUD.icns"
if [ ! -f "$ICNS" ]; then
  log "Generating the icon"
  dotnet run --project "$ROOT/build/icon/IconRender"
  iconutil -c icns "$ROOT/build/icon/azMUD.iconset" -o "$ICNS"
  rm -rf "$ROOT/build/icon/azMUD.iconset"
fi

# ------------------------------------------------------------------ publish
PUBLISH_ROOT="$OUT/publish"
publish() { # arch
  local rid="osx-$1" dir="$PUBLISH_ROOT/osx-$1"
  log "dotnet publish $rid"
  rm -rf "$dir"
  # A clean intermediate folder: the SDK's incremental ReadyToRun step keeps precompiled images that are newer than
  # their inputs, so after a trimmed publish an untrimmed one would reuse the trimmed (smaller) framework images.
  rm -rf "$ROOT/src/AzMud.App/obj/Release/net10.0/$rid"
  # The version is given, so MinVer has no say in it: it only takes three parts (1.2.3), and a hotfix has four.
  dotnet publish "$PROJECT" -c Release -r "$rid" --self-contained true \
    -p:Version="$VERSION" -p:MinVerSkip=true -p:PublishReadyToRun="$R2R" -p:PublishTrimmed="$TRIM" -o "$dir" -nologo
}
for a in $ARCHS; do publish "$a"; done

# ------------------------------------------------------------------ bundle helpers
write_plist() { # app
  sed -e "s|@BUNDLE_ID@|$BUNDLE_ID|g" -e "s|@VERSION@|$VERSION|g" -e "s|@SHORT_VERSION@|$SHORT_VERSION|g" \
      -e "s|@BUNDLE_VERSION@|$SHORT_VERSION|g" -e "s|@COPYRIGHT@|$COPYRIGHT|g" \
      "$ROOT/build/macos/Info.plist" > "$1/Contents/Info.plist"
  plutil -lint -s "$1/Contents/Info.plist"
  printf 'APPL????' > "$1/Contents/PkgInfo"
  cp "$ICNS" "$1/Contents/Resources/azMUD.icns"
}

# Rewrites the app path embedded in a .NET app host (a 1024-byte, NUL-padded slot that holds "AzMud.App.dll").
patch_apphost() { # file new-relative-path
  python3 - "$1" "$2" <<'PY'
import sys
path, new = sys.argv[1], sys.argv[2].encode()
data = bytearray(open(path, "rb").read())
old = b"AzMud.App.dll\0"
i = data.find(old)
if i < 0 or data.find(old, i + 1) >= 0:
    sys.exit("app host: expected exactly one embedded AzMud.App.dll path")
if any(data[i + len(old):i + 1024]) or len(new) >= 1024:
    sys.exit("app host: unexpected slot layout")
data[i:i + len(new) + 1] = new + b"\0"
open(path, "wb").write(data)
PY
}

is_macho() { file -b "$1" | grep -q 'Mach-O'; }

sign_app() { # app
  local app="$1" opts=()
  # The local identity is self-signed: no hardened runtime (library validation needs a team ID) and no timestamp.
  if [ "$SIGN_ID" != "-" ] && ! $LOCAL_SIGN; then
    opts=(--options runtime --timestamp --entitlements "$ROOT/build/macos/azMUD.entitlements")
  fi
  log "Signing $(basename "$app") ($SIGN_NAME)"
  xattr -cr "$app" 2>/dev/null || true
  # Inside out: every nested Mach-O first (dylibs, createdump, the per-arch app hosts), then the bundle.
  find "$app/Contents/MacOS" -type f ! -path "$app/Contents/MacOS/$EXE_NAME" | while read -r f; do
    if is_macho "$f"; then codesign --force --sign "$SIGN_ID" ${opts[@]+"${opts[@]}"} "$f"; fi
  done
  if [ "$SIGN_ID" = "-" ]; then
    codesign --force --deep --sign - "$app"
  elif $LOCAL_SIGN; then
    # --deep also seals the .NET assemblies next to the executable. The bundle is then signed again with an explicit
    # designated requirement: a self-signed certificate is not trusted, so codesign's own would fall back to this
    # build's code hashes, and the Keychain would see every build as a different app.
    codesign --force --deep --sign "$SIGN_ID" "$app"
    codesign --force --sign "$SIGN_ID" \
      -r="designated => identifier \"$BUNDLE_ID\" and certificate leaf = H\"$(printf '%s' "$SIGN_ID" | tr 'A-F' 'a-f')\"" "$app"
  else
    codesign --force --sign "$SIGN_ID" ${opts[@]+"${opts[@]}"} "$app"
  fi
  codesign --verify --deep --strict "$app"
}

check_natives() { # dir arch
  local dir="$1" arch="$2" lipo_arch f missing=0
  [ "$arch" = "x64" ] && lipo_arch="x86_64" || lipo_arch="arm64"
  for f in liblua54.dylib libSkiaSharp.dylib libHarfBuzzSharp.dylib libAvaloniaNative.dylib libe_sqlite3.dylib \
           libcoreclr.dylib libhostfxr.dylib; do
    if [ ! -f "$dir/$f" ]; then echo "missing native library: $dir/$f" >&2; missing=1; continue; fi
    if ! lipo -archs "$dir/$f" | tr ' ' '\n' | grep -qx "$lipo_arch"; then
      echo "$f has no $lipo_arch slice ($(lipo -archs "$dir/$f"))" >&2; missing=1
    fi
  done
  [ $missing = 0 ] || exit 1
}

new_app() { # app
  rm -rf "$1"
  mkdir -p "$1/Contents/MacOS" "$1/Contents/Resources"
}

# ------------------------------------------------------------------ assemble
APPS=""
if [ "$LAYOUT" = "universal" ]; then
  APP="$OUT/universal/azMUD.app"
  log "Assembling $APP"
  new_app "$APP"
  slices=""
  for a in $ARCHS; do
    ditto "$PUBLISH_ROOT/osx-$a" "$APP/Contents/MacOS/$a"
    check_natives "$APP/Contents/MacOS/$a" "$a"
    host="$OUT/universal/apphost-$a"
    mv "$APP/Contents/MacOS/$a/$APPHOST_NAME" "$host"
    patch_apphost "$host" "$a/AzMud.App.dll"
    slices="$slices $host"
  done
  # shellcheck disable=SC2086
  lipo -create $slices -output "$APP/Contents/MacOS/$EXE_NAME"
  # shellcheck disable=SC2086
  rm -f $slices
  write_plist "$APP"
  sign_app "$APP"
  APPS="$APP:universal"
else
  for a in $ARCHS; do
    APP="$OUT/$a/azMUD.app"
    log "Assembling $APP"
    new_app "$APP"
    ditto "$PUBLISH_ROOT/osx-$a" "$APP/Contents/MacOS"
    mv "$APP/Contents/MacOS/$APPHOST_NAME" "$APP/Contents/MacOS/$EXE_NAME"
    check_natives "$APP/Contents/MacOS" "$a"
    write_plist "$APP"
    sign_app "$APP"
    APPS="$APPS $APP:$a"
  done
fi

# ------------------------------------------------------------------ smoke test
smoke_test() { # app [machine arch to run, e.g. x86_64 under Rosetta]
  local app="$1" run_arch="${2:-}" exe="$1/Contents/MacOS/$EXE_NAME" err pid libs lib failed=0
  err="$(mktemp -t azmud-smoke)"
  # A throwaway home: the test must never read the user's ~/.azMUD profiles (and so their Keychain passwords) or run the
  # migration from the old app-data folder.
  local home; home="$(mktemp -d -t azmud-smoke-home)"
  log "Smoke test: $exe --loopback for ${SMOKE}s${run_arch:+ ($run_arch)}"
  # DOTNET_DebugWriteToStdErr sends Trace output (Avalonia's log sink, azMUD's own warnings) to stderr.
  if [ -n "$run_arch" ]; then
    AZMUD_HOME="$home" DOTNET_DebugWriteToStdErr=1 arch "-$run_arch" "$exe" --loopback 2>"$err" >/dev/null &
  else
    AZMUD_HOME="$home" DOTNET_DebugWriteToStdErr=1 "$exe" --loopback 2>"$err" >/dev/null &
  fi
  pid=$!
  sleep "$SMOKE"
  if ! kill -0 "$pid" 2>/dev/null; then
    wait "$pid" || true
    echo "FAILED: the app exited during the smoke test" >&2; cat "$err" >&2; return 1
  fi
  # Lua loads when the loopback session starts its script engines; under Rosetta (first run) that takes longer.
  local waited=0
  while :; do
    libs="$(lsof -p "$pid" -Fn 2>/dev/null | sed -n 's/^n//p' | grep '\.dylib$' || true)"
    if echo "$libs" | grep -q '/liblua54.dylib$' || [ $waited -ge 40 ] || ! kill -0 "$pid" 2>/dev/null; then break; fi
    sleep 2; waited=$((waited + 2))
  done
  for lib in liblua54 libSkiaSharp libHarfBuzzSharp libAvaloniaNative libcoreclr; do
    if echo "$libs" | grep -F "$app/Contents/MacOS/" | grep -q "/$lib.dylib$"; then
      echo "  loaded from the bundle: $(echo "$libs" | grep "/$lib.dylib$" | head -1 | sed "s|$app/||")"
    else
      echo "  NOT loaded from the bundle: $lib" >&2; failed=1
    fi
  done
  kill "$pid" 2>/dev/null || true
  wait "$pid" 2>/dev/null || true
  if grep -E -q 'Unhandled exception|Exception:' "$err"; then
    echo "FAILED: exceptions on stderr:" >&2; cat "$err" >&2; failed=1
  elif [ -s "$err" ]; then
    echo "  stderr (warnings):"; sed 's/^/    /' "$err"
  fi
  rm -f "$err"; rm -rf "$home"
  [ $failed = 0 ] && echo "  smoke test passed"
  return $failed
}

if [ "$SMOKE" -gt 0 ]; then
  host_arch="$(uname -m)"
  for entry in $APPS; do
    app="${entry%%:*}"; kind="${entry##*:}"
    case "$kind" in
      universal)
        smoke_test "$app"
        # On Apple Silicon with Rosetta, also start the Intel slice.
        if [ "$host_arch" = "arm64" ] && arch -x86_64 /usr/bin/true 2>/dev/null; then smoke_test "$app" x86_64; fi ;;
      arm64) if [ "$host_arch" = "arm64" ]; then smoke_test "$app"; else echo "skipping the arm64 smoke test on $host_arch"; fi ;;
      x64) smoke_test "$app" ;;   # natively, or under Rosetta
    esac
  done
fi

# ------------------------------------------------------------------ dmg / zip
for entry in $APPS; do
  app="${entry%%:*}"; kind="${entry##*:}"
  base="azMUD-$VERSION-macos-$kind"
  if $MAKE_ZIP; then
    log "Zipping $base.zip"
    rm -f "$OUT/$base.zip"
    ditto -c -k --sequesterRsrc --keepParent "$app" "$OUT/$base.zip"
  fi
  if $MAKE_DMG; then
    log "Creating $base.dmg"
    stage="$(mktemp -d -t azmud-dmg)"
    ditto "$app" "$stage/azMUD.app"
    ln -s /Applications "$stage/Applications"
    rm -f "$OUT/$base.dmg"
    hdiutil create -quiet -volname "azMUD $VERSION" -srcfolder "$stage" -fs HFS+ -format UDZO -ov "$OUT/$base.dmg"
    rm -rf "$stage"
    if [ "$SIGN_ID" != "-" ] && ! $LOCAL_SIGN; then codesign --force --sign "$SIGN_ID" --timestamp "$OUT/$base.dmg"; fi
  fi
done

log "Done"
for entry in $APPS; do
  app="${entry%%:*}"
  echo "  $(du -sh "$app" | cut -f1)	$app"
done
ls -1 "$OUT"/azMUD-"$VERSION"-macos-* 2>/dev/null | while read -r f; do echo "  $(du -sh "$f" | cut -f1)	$f"; done || true
