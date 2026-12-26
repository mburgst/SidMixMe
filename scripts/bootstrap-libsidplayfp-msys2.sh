#!/usr/bin/env bash
set -euo pipefail

# Run from MSYS2 UCRT64. Builds libresidfp + libsidplayfp and installs them into
# native/build-libs, where they are in nobody's way.
# You still need xa/xa65 available for libsidplayfp's generated 6502 code.
#
# Override with:  LIBRESIDFP_REF=... LIBSIDPLAYFP_REF=... ./scripts/bootstrap-libsidplayfp-msys2.sh

NATIVE_DIR="$(CDPATH='' cd -- "$(dirname "${BASH_SOURCE[0]}")/../native" >/dev/null && pwd)"
PREFIX="${SIDFP_PREFIX:-$NATIVE_DIR/build-libs}"
WORK_DIR="${SIDFP_WORK:-${1:-$NATIVE_DIR/build-libs/src}}"

if [ "${MSYSTEM:-}" != "UCRT64" ]; then
  echo "Warning: MSYSTEM is '${MSYSTEM:-unset}', expected UCRT64. Start the 'MSYS2 UCRT64' shell." >&2
fi

# libtoolize, which autoreconf runs; configure writes its own ./libtool.
for tool in git autoreconf automake libtoolize make pkg-config; do
  command -v "$tool" >/dev/null 2>&1 || { echo "Missing required command: $tool" >&2; exit 1; }
done

if ! command -v xa >/dev/null 2>&1 && ! command -v xa65 >/dev/null 2>&1; then
  echo "Missing xa/xa65 6502 assembler. Install with: pacman -S mingw-w64-ucrt-x86_64-xa65" >&2
  exit 1
fi

mkdir -p "$WORK_DIR" "$PREFIX"
# Absolute from here on: sidfp_prepare_checkout cd's into each checkout, so a
# relative work dir put the second clone inside it, and a relative prefix broke
# configure --prefix and PKG_CONFIG_PATH.
# CDPATH is cleared for the cd: with it exported, cd prints the directory it
# chose and the result would hold the path twice.
WORK_DIR="$(CDPATH='' cd -- "$WORK_DIR" >/dev/null && pwd)"
PREFIX="$(CDPATH='' cd -- "$PREFIX" >/dev/null && pwd)"
export PKG_CONFIG_PATH="$PREFIX/lib/pkgconfig:${PKG_CONFIG_PATH:-}"

# The pins, the checkout, the version gate and the build are shared with the
# other bootstrap script.
. "$NATIVE_DIR/../scripts/lib/sidfp-deps.sh"
sidfp_fetch_sources
sidfp_build_libs "$(nproc)"

echo
echo "Installed into $PREFIX:"
echo "  libresidfp    $(pkg-config --modversion libresidfp)"
echo "  libsidplayfp  $(pkg-config --modversion libsidplayfp)"
echo
echo "Next: ./scripts/build-native-msys2.sh"
