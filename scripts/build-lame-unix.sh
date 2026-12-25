#!/usr/bin/env bash
set -euo pipefail

# Builds the MP3 encoder LAME into the prefix of libsidplayfp, for a package that must
# not depend on the system's. For use on this computer alone the system's LAME will do.

VERSION=3.100
SHA256=ddfe36cab873794038ae2c1210557ad34857a4b6bdc515785d1da9e175b1da1e
PREFIX="${SIDFP_PREFIX:-$HOME/.local/sidfp}"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
cd "$WORK"

curl -fsSL --retry 3 -o lame.tar.gz "https://downloads.sourceforge.net/project/lame/lame/$VERSION/lame-$VERSION.tar.gz"
if command -v sha256sum > /dev/null; then sum="$(sha256sum lame.tar.gz)"; else sum="$(shasum -a 256 lame.tar.gz)"; fi
[ "${sum%% *}" = "$SHA256" ] || { echo "LAME's archive is not the expected one: $sum" >&2; exit 1; }
tar -xzf lame.tar.gz
cd "lame-$VERSION"

# The list of exports names a function that is defined nowhere, and the decoder, which
# is left out here; Apple's linker minds.
sed -i.old -e '/lame_init_old/d' -e '/decode/d' -e '/^hip_/d' include/libmp3lame.sym
./configure --prefix="$PREFIX" --disable-static --enable-shared --disable-frontend --disable-decoder --disable-dependency-tracking
make -j"$(getconf _NPROCESSORS_ONLN 2>/dev/null || echo 2)"
make install
