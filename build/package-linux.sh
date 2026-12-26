#!/usr/bin/env bash
# Builds self-contained Linux packages of azMUD (works on Linux and, cross-publishing, on macOS).
#
#   build/package-linux.sh                     linux-x64 and linux-arm64 -> artifacts/linux/azMUD-<v>-linux-<arch>.tar.gz
#   build/package-linux.sh --arch x64
#   build/package-linux.sh --appimage          also build an AppImage (Linux only; needs appimagetool on PATH)
#
# Options: --arch x64|arm64 (repeatable), --version X, --no-r2r, --no-trim, --appimage, --out DIR (default artifacts/linux)
#
# The tarball contains:
#   azMUD-<v>-linux-<arch>/app/          the self-contained publish output; the executable is app/azmud
#   azMUD-<v>-linux-<arch>/azmud.desktop  menu entry, icons/azmud-<size>.png, install.sh (per-user or system install)
# Run it in place with ./app/azmud, or ./install.sh for a menu entry. Runtime dependencies are the usual X11 and
# fontconfig libraries (libx11-6, libice6, libsm6, libfontconfig1) and ICU (libicu), present on desktop distros.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PROJECT="$ROOT/src/AzMud.App/AzMud.App.csproj"
ARCHS=""; VERSION=""; R2R=true; TRIM=true; APPIMAGE=false
OUT="$ROOT/artifacts/linux"

while [ $# -gt 0 ]; do
  case "$1" in
    --arch)     ARCHS="$ARCHS $2"; shift ;;
    --version)  VERSION="$2"; shift ;;
    --no-r2r)   R2R=false ;;
    --no-trim)  TRIM=false ;;
    --appimage) APPIMAGE=true ;;
    --out)      OUT="$2"; shift ;;
    -h|--help)  sed -n '2,16p' "$0"; exit 0 ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
  esac
  shift
done
[ -n "$ARCHS" ] || ARCHS="x64 arm64"
for a in $ARCHS; do case "$a" in x64|arm64) ;; *) echo "unsupported arch: $a" >&2; exit 2 ;; esac; done

log() { printf '\n==> %s\n' "$*"; }
if [ -z "$VERSION" ]; then
  # From git tags (MinVer, see Directory.Build.props): 1.2.3 on a tagged commit, else 1.2.4-alpha.0.N.
  VERSION="$(dotnet msbuild "$PROJECT" -restore -t:MinVer -getProperty:MinVerVersion -nologo | tr -d '[:space:]')"
fi
log "azMUD $VERSION for linux ($ARCHS; ReadyToRun=$R2R; trimmed=$TRIM)"
mkdir -p "$OUT"

# macOS tar (bsdtar) would add AppleDouble ._ files for extended attributes.
export COPYFILE_DISABLE=1
TAR_EXTRA=""
if tar --version 2>/dev/null | grep -q bsdtar; then TAR_EXTRA="--no-mac-metadata --no-xattrs --uid 0 --gid 0"
else TAR_EXTRA="--owner=0 --group=0 --numeric-owner"; fi

check_natives() { # dir arch
  local dir="$1" want f missing=0
  [ "$2" = "x64" ] && want="x86-64" || want="aarch64"
  for f in liblua54.so libSkiaSharp.so libHarfBuzzSharp.so libe_sqlite3.so libcoreclr.so libhostfxr.so; do
    if [ ! -f "$dir/$f" ]; then echo "missing native library: $f" >&2; missing=1; continue; fi
    if ! file -b "$dir/$f" | grep -q "$want"; then echo "$f is not $want: $(file -b "$dir/$f")" >&2; missing=1; fi
  done
  [ $missing = 0 ] || exit 1
  echo "  native libraries OK ($want): liblua54.so libSkiaSharp.so libHarfBuzzSharp.so libe_sqlite3.so libcoreclr.so"
}

for a in $ARCHS; do
  rid="linux-$a"
  name="azMUD-$VERSION-linux-$a"
  stage="$OUT/$name"
  log "dotnet publish $rid"
  rm -rf "$stage"
  # Clean intermediates: incremental ReadyToRun would reuse images from a previous trimmed/untrimmed publish.
  rm -rf "$ROOT/src/AzMud.App/obj/Release/net10.0/$rid"
  # The version is given, so MinVer has no say in it: it only takes three parts (1.2.3), and a hotfix has four.
  dotnet publish "$PROJECT" -c Release -r "$rid" --self-contained true \
    -p:Version="$VERSION" -p:MinVerSkip=true -p:PublishReadyToRun="$R2R" -p:PublishTrimmed="$TRIM" -o "$stage/app" -nologo
  mv "$stage/app/AzMud.App" "$stage/app/azmud"
  chmod +x "$stage/app/azmud"
  rm -f "$stage/app/"*.dbg        # native debug symbols, if any
  check_natives "$stage/app" "$a"

  cp "$ROOT/build/linux/azmud.desktop" "$stage/azmud.desktop"
  cp "$ROOT/build/linux/install.sh" "$stage/install.sh"
  chmod +x "$stage/install.sh"
  mkdir -p "$stage/icons"
  for s in 16 24 32 48 64 128 256 512; do cp "$ROOT/build/icon/png/azMUD-$s.png" "$stage/icons/azmud-$s.png"; done

  log "Creating $name.tar.gz"
  # shellcheck disable=SC2086
  tar $TAR_EXTRA -C "$OUT" -czf "$OUT/$name.tar.gz" "$name"

  if $APPIMAGE; then
    # AppImage: AppDir = AppRun + desktop file + icon + the app under usr/lib/azmud. appimagetool runs on Linux only;
    # the target architecture is taken from ARCH (x86_64 / aarch64).
    if [ "$(uname -s)" != "Linux" ] || ! command -v appimagetool >/dev/null 2>&1; then
      echo "  skipping the AppImage: needs Linux and appimagetool (https://github.com/AppImage/appimagetool)"
    else
      appdir="$OUT/$name.AppDir"
      rm -rf "$appdir"; mkdir -p "$appdir/usr/lib/azmud" "$appdir/usr/share/icons/hicolor/256x256/apps"
      cp -R "$stage/app/." "$appdir/usr/lib/azmud/"
      printf '#!/bin/sh\nHERE="$(dirname "$(readlink -f "$0")")"\nexec "$HERE/usr/lib/azmud/azmud" "$@"\n' > "$appdir/AppRun"
      chmod +x "$appdir/AppRun"
      sed 's|^Exec=.*|Exec=azmud %U|' "$ROOT/build/linux/azmud.desktop" > "$appdir/azmud.desktop"
      cp "$ROOT/build/icon/png/azMUD-256.png" "$appdir/azmud.png"
      cp "$ROOT/build/icon/png/azMUD-256.png" "$appdir/usr/share/icons/hicolor/256x256/apps/azmud.png"
      [ "$a" = "x64" ] && export ARCH=x86_64 || export ARCH=aarch64
      appimagetool "$appdir" "$OUT/$name.AppImage"
      rm -rf "$appdir"
    fi
  fi
done

log "Done"
ls -1 "$OUT"/azMUD-"$VERSION"-linux-*.tar.gz "$OUT"/azMUD-"$VERSION"-linux-*.AppImage 2>/dev/null \
  | while read -r f; do echo "  $(du -sh "$f" | cut -f1)	$f"; done || true
