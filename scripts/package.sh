#!/usr/bin/env bash
set -euo pipefail

# Builds the package of the system it runs on, into artifacts/release: a folder in a
# zip for Windows (run it in Git Bash), in a tar.gz for Linux, and an app for macOS.
# It carries its own .NET. The native bridge must have been built before, by
# build-native-msys2.sh or build-native-unix.sh.
#
# A Linux package runs on systems as new as the one it was built on, or newer.

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"
VERSION="$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' Directory.Build.props)"
case "$(uname -m)" in x86_64) ARCH=x64 ;; arm64|aarch64) ARCH=arm64 ;; *) echo "Unknown processor $(uname -m)." >&2; exit 2 ;; esac
case "$(uname -s)" in
  Linux)          RID="linux-$ARCH"; OS=linux;   BRIDGE=libsidmixbridge.so;    EXE="" ;;
  Darwin)         RID="osx-$ARCH";   OS=macos;   BRIDGE=libsidmixbridge.dylib; EXE="" ;;
  MINGW*|MSYS*)   RID="win-$ARCH";   OS=windows; BRIDGE=sidmixbridge.dll;      EXE=".exe" ;;
  *) echo "Unknown system $(uname -s)." >&2; exit 2 ;;
esac

bridge="native/out/$OS/$BRIDGE"
[ -f "$bridge" ] || { echo "No native bridge at $bridge. Build it first." >&2; exit 1; }
newer="$(find native/sidmixbridge -type f ! -name '.*' -newer "$bridge" -print -quit)"
[ -z "$newer" ] || { echo "The native bridge is older than $newer. Build it again." >&2; exit 1; }

NAME="SidMixMe-$VERSION-$RID"
STAGE="artifacts/package/$NAME"
RELEASE="artifacts/release"
rm -rf "$STAGE"
mkdir -p "$STAGE" "$RELEASE"

if [ "$OS" = macos ]; then
  CONTENTS="$STAGE/SidMixMe.app/Contents"
  PROGRAM="$CONTENTS/MacOS"
  TEXTS="$CONTENTS/Resources"
else
  PROGRAM="$STAGE"
  TEXTS="$STAGE"
fi
mkdir -p "$PROGRAM" "$TEXTS"

# One file for everything managed; what is native stays beside it. Compiled ahead of
# time, so that it starts quickly; not together with .NET, which is so already and
# would keep every core busy for minutes.
dotnet publish src/SidMixMe.Gui/SidMixMe.Gui.csproj -c Release -r "$RID" --self-contained -o "$PROGRAM" \
  -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:PublishReadyToRunComposite=false -p:DebugType=None -p:DebugSymbols=false -v quiet -nologo
mv "$PROGRAM/SidMixMe.Gui$EXE" "$PROGRAM/SidMixMe$EXE"
case "$OS" in
  windows) sqlite=e_sqlite3.dll ;;
  linux) sqlite=libe_sqlite3.so ;;
  macos) sqlite=libe_sqlite3.dylib ;;
esac
test -s "$PROGRAM/$sqlite" || { echo "Missing SQLite library $sqlite" >&2; exit 1; }
rm -f "$PROGRAM"/*.pdb
[ -n "$(ls "$PROGRAM"/examples/*.sidmix 2>/dev/null)" ] || { echo "The examples are missing from the package." >&2; exit 1; }
! grep -l '"File": "[^h]' "$PROGRAM"/examples/*.sidmix || { echo "An example holds a path of somebody's computer." >&2; exit 1; }
# The signature wants nothing but code beside the program.
[ "$OS" != macos ] || mv "$PROGRAM/examples" "$TEXTS/"

# The Commodore ROMs must never leave this computer, under whatever name.
if find "$STAGE" \( -iname '*roms*' -o -iname '*.bin' -o -iname '*901226*' -o -iname '*901225*' -o -iname '*901227*' \) | grep .; then
  echo "The package holds ROMs. Nothing was packaged." >&2
  exit 1
fi
if [ -d roms ]; then
  for rom in roms/*; do
    size="$(wc -c < "$rom" | tr -d ' ')"
    find "$STAGE" -type f -size "${size}c" -exec cmp -s "$rom" {} \; -print | { ! grep .; } || { echo "The package holds $rom. Nothing was packaged." >&2; exit 1; }
  done
fi

# Nor inside the program, which is one file with everything managed in it.
if [ -d roms ]; then
  "$(command -v python3 || command -v python)" - "$PROGRAM/SidMixMe$EXE" roms/* <<'PYTHON'
import sys
program = open(sys.argv[1], 'rb').read()
for rom in sys.argv[2:]:
    image = open(rom, 'rb').read()
    if any(program.find(image[at:at + 64]) >= 0 for at in (1024, 3000)):
        sys.exit(f'The program holds {rom}. Nothing was packaged.')
PYTHON
fi

if [ "$OS" = linux ] && readelf -d "$PROGRAM"/native/* | grep -E '\((RPATH|RUNPATH)\).*\[/'; then
  echo "WARNING: a library searches a folder of this computer. Install patchelf and build the bridge again before passing this on." >&2
fi

if find "$PROGRAM/native" \( -iname '*sidplayfp*' -o -iname '*residfp*' \) | grep .; then
  echo "Found obsolete native SID libraries in the package." >&2
  exit 1
fi
for stem in sidmixbridge mp3lame; do
  ls "$PROGRAM"/native/*"$stem"* > /dev/null 2>&1 || { echo "$stem is missing from the package." >&2; exit 1; }
done

cp LICENSE "$TEXTS/LICENSE.txt"
cp packaging/THIRD-PARTY.txt "$TEXTS/"
sed "s/@VERSION@/$VERSION/" "packaging/README-$OS.txt" > "$STAGE/README.txt"
# The licence asks for the source to go along.
[ -z "$(git status --porcelain --untracked-files=no)" ] || echo "WARNING: uncommitted changes are missing from the source in the package." >&2
git archive --format=zip --prefix="SidMixMe-$VERSION/" -o "$TEXTS/source.zip" HEAD

# Verify the managed SID sources actually shipped in the archive and make
# the attribution and FM licence accessible beside THIRD-PARTY.txt.
"$(command -v python3 || command -v python)" - "$TEXTS" "$VERSION" <<'PYTHON'
import hashlib, pathlib, sys, xml.etree.ElementTree as ET, zipfile
texts = pathlib.Path(sys.argv[1])
root = f'SidMixMe-{sys.argv[2]}/third-party/SidPlayFpNet/'
version = ET.parse('Directory.Build.props').findtext('.//SidPlayFpNetVersion')
with zipfile.ZipFile(texts / 'source.zip') as source:
    hashes = {name: digest for digest, name in
              (line.split() for line in source.read(root + 'SHA256SUMS').decode('utf-8-sig').splitlines() if line.strip())}
    for name in (f'SidPlayFpNet-{version}-source.zip', f'SidPlayFpNet.SidPlayFp.{version}.nupkg',
                 f'SidPlayFpNet.ReSidFp.{version}.nupkg'):
        if hashlib.sha256(source.read(root + name)).hexdigest() != hashes.get(name):
            sys.exit(f'Checksum failed for {name} in source.zip')
    (texts / 'SidPlayFpNet-NOTICE.md').write_bytes(source.read(root + 'NOTICE.md'))
    (texts / 'emu8950.txt').write_bytes(source.read(root + 'licenses/emu8950.txt'))
PYTHON

if [ "$OS" != windows ]; then
  find "$STAGE" -type f -exec chmod 0644 {} +
  chmod 0755 "$PROGRAM/SidMixMe" "$PROGRAM"/*.so "$PROGRAM"/*.dylib "$PROGRAM"/native/* 2>/dev/null || true
fi

if [ "$OS" = macos ]; then
  # For a real folder in Contents/MacOS the signature wants code only, which this is.
  sed "s/@VERSION@/$VERSION/" packaging/Info.plist > "$CONTENTS/Info.plist"
  cp packaging/icon.icns "$TEXTS/"
  find "$PROGRAM" -name '*.dylib' -exec codesign --force --sign - {} +
  codesign --force --sign - --entitlements packaging/macos.entitlements "$STAGE/SidMixMe.app"
  codesign --verify --deep --strict "$STAGE/SidMixMe.app"
fi

case "$OS" in
  windows)
    ARCHIVE="$RELEASE/$NAME.zip"; rm -f "$ARCHIVE"
    powershell.exe -NoProfile -Command "\$ErrorActionPreference = 'Stop'; Compress-Archive -Path '$STAGE' -DestinationPath '$ARCHIVE'" ;;
  macos)
    ARCHIVE="$RELEASE/$NAME.zip"; rm -f "$ARCHIVE"
    ditto -c -k --keepParent "$STAGE" "$ARCHIVE" ;;
  linux)
    ARCHIVE="$RELEASE/$NAME.tar.gz"; rm -f "$ARCHIVE"
    tar -czf "$ARCHIVE" -C artifacts/package "$NAME" ;;
esac
find "$STAGE" -type f | sort | sed "s|^$STAGE/||"
ls -lh "$ARCHIVE"
