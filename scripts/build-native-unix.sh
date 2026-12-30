#!/usr/bin/env bash
set -euo pipefail

# Build the audio device library and collect it alongside LAME.
ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PREFIX="${LAME_PREFIX:-$HOME/.local/sidmixme/lame}"

case "$(uname -s)" in
  Darwin) EXT=dylib; OS=macos ;;
  *)      EXT=so;    OS=linux ;;
esac
BUILD_DIR="${SIDMIX_BUILD_DIR:-$ROOT_DIR/native/build-$OS}"
OUT_DIR="$ROOT_DIR/native/out/$OS"

cmake --fresh -S "$ROOT_DIR/native/sidmixbridge" -B "$BUILD_DIR" -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build "$BUILD_DIR"

rm -rf "$OUT_DIR"
mkdir -p "$OUT_DIR"
cp "$BUILD_DIR/libsidmixbridge.$EXT" "$OUT_DIR/"
. "$ROOT_DIR/scripts/lib/native-libs.sh"

# LAME, for MP3: from build-lame-unix.sh, or else the system's own.
for lib in "$PREFIX/lib" /usr/lib/"$(uname -m)"-linux-gnu /usr/lib64 /usr/lib; do
  [ -e "$lib/libmp3lame.$EXT" ] || continue
  sidmix_copy_library "$lib" libmp3lame "$EXT" "$OUT_DIR"
  break
done
ls "$OUT_DIR"/libmp3lame* > /dev/null 2>&1 || echo "No LAME: MP3 export will not work. Run scripts/build-lame-unix.sh." >&2

if [ "$OS" = macos ]; then
  # The libraries name each other by the path they were installed to. Here they must
  # be found side by side, and a changed library needs a new signature.
  for file in "$OUT_DIR"/*.dylib; do
    install_name_tool -id "@loader_path/$(basename "$file")" "$file"
    otool -L "$file" | awk 'NR > 1 {print $1}' | while read -r needed; do
      name="$(basename "$needed")"
      if [ -f "$OUT_DIR/$name" ] && [ "$needed" != "@loader_path/$name" ]; then
        install_name_tool -change "$needed" "@loader_path/$name" "$file"
      fi
    done
    codesign --force --sign - "$file"
  done
fi

# Keep absolute paths from the local toolchain out of published packages.
if [ "$OS" = linux ]; then
  for file in "$OUT_DIR"/*.so*; do
    readelf -d "$file" | grep -qE '\((RPATH|RUNPATH)\).*\[/' || continue
    if command -v patchelf > /dev/null; then
      patchelf --set-rpath '$ORIGIN' "$file"
    else
      echo "patchelf is missing: $(basename "$file") keeps a search path of this computer. Fine here, not for a package." >&2
    fi
  done
fi

echo "Collected in $OUT_DIR:"
ls -1 "$OUT_DIR"
