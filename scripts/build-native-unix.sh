#!/usr/bin/env bash
set -euo pipefail

# Builds the native bridge on Linux and macOS and collects it, with its libraries, in
# native/out/<os>. libresidfp and libsidplayfp come from bootstrap-libsidplayfp-unix.sh;
# set SIDFP_PREFIX if they were installed somewhere else.

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PREFIX="${SIDFP_PREFIX:-$HOME/.local/sidfp}"
export PKG_CONFIG_PATH="$PREFIX/lib/pkgconfig:${PKG_CONFIG_PATH:-}"

case "$(uname -s)" in
  Darwin) EXT=dylib; OS=macos ;;
  *)      EXT=so;    OS=linux ;;
esac
BUILD_DIR="${SIDMIX_BUILD_DIR:-$ROOT_DIR/native/build-$OS}"
OUT_DIR="$ROOT_DIR/native/out/$OS"

# --fresh: what pkg-config said about an older library stays in the cache otherwise.
cmake --fresh -S "$ROOT_DIR/native/sidmixbridge" -B "$BUILD_DIR" -G Ninja -DCMAKE_BUILD_TYPE=Release \
  -DSIDPLAYFP_SOURCE_DIR="${SIDPLAYFP_SOURCE_DIR:-}"
cmake --build "$BUILD_DIR"

rm -rf "$OUT_DIR"
mkdir -p "$OUT_DIR"
cp "$BUILD_DIR/libsidmixbridge.$EXT" "$OUT_DIR/"
. "$ROOT_DIR/scripts/lib/native-libs.sh"
sidfp_copy_library "$PREFIX/lib" libresidfp "$EXT" "$OUT_DIR"
sidfp_copy_library "$PREFIX/lib" libsidplayfp "$EXT" "$OUT_DIR"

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

# libtool leaves the path of this very computer in libsidplayfp.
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
