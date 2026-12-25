#!/usr/bin/env bash
set -euo pipefail

# Run in an MSYS2 UCRT64 shell. libresidfp and libsidplayfp must be installed there,
# which SidMe's scripts/bootstrap-libsidplayfp-msys2.sh does.

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
BUILD_DIR="$ROOT_DIR/native/build-ucrt64"
OUT_DIR="$ROOT_DIR/native/out/windows"
PREFIX="${SIDFP_PREFIX:-/ucrt64}"
export PKG_CONFIG_PATH="$PREFIX/lib/pkgconfig:${PKG_CONFIG_PATH:-}"

cmake -S "$ROOT_DIR/native/sidmixbridge" -B "$BUILD_DIR" -G Ninja -DCMAKE_BUILD_TYPE=Release \
  -DSIDPLAYFP_SOURCE_DIR="${SIDPLAYFP_SOURCE_DIR:-}"
cmake --build "$BUILD_DIR"

mkdir -p "$OUT_DIR"
cp "$BUILD_DIR/sidmixbridge.dll" "$OUT_DIR/"
for stem in libsidplayfp libresidfp; do
  cp "$PREFIX"/bin/$stem*.dll "$OUT_DIR/"
done
for dll in libgcc_s_seh-1.dll libstdc++-6.dll libwinpthread-1.dll; do
  cp "/ucrt64/bin/$dll" "$OUT_DIR/"
done
ls -1 "$OUT_DIR"
