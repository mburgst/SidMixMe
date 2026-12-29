#!/usr/bin/env bash
set -euo pipefail

# Unpacks the newest package somewhere else, exports a mix with it, which takes the
# whole way from the tune to the sound, and starts its window for a moment.
#   try-package.sh [picture.png]

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PICTURE="${1:-}"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
archive="$(ls -t "$ROOT_DIR"/artifacts/release/SidMixMe-* | head -1)"
echo "Trying $archive"
case "$(uname -s)" in
  Darwin) ditto -x -k "$archive" "$WORK"; program="$(echo "$WORK"/SidMixMe-*/SidMixMe.app/Contents/MacOS/SidMixMe)" ;;
  Linux)  tar -xzf "$archive" -C "$WORK"; program="$(echo "$WORK"/SidMixMe-*/SidMixMe)" ;;
  *)      WORK="$(cygpath -m "$WORK")"
          powershell.exe -NoProfile -Command "Expand-Archive -Path '$(cygpath -m "$archive")' -DestinationPath '$WORK'"
          program="$(echo "$WORK"/SidMixMe-*/SidMixMe.exe)" ;;
esac

# Use the job or solution build when available. Otherwise the two checks
# share a private build that expires with the unpacked package.
checks="${SIDMIXME_CHECKS_DLL:-$ROOT_DIR/tests/SidMixMe.Checks/bin/Release/net10.0/SidMixMe.Checks.dll}"
if [ -z "${SIDMIXME_CHECKS_DLL:-}" ] && [ ! -f "$checks" ]; then
  dotnet build "$ROOT_DIR/tests/SidMixMe.Checks/Worker" -c Release --artifacts-path "$WORK/checks"
  checks="$WORK/checks/bin/SidMixMe.Checks/release/SidMixMe.Checks.dll"
fi
CHECKS=(dotnet "$checks")
export SIDMIXME_DIR="$WORK/data"
"${CHECKS[@]}" --sample "$WORK/sample"
for kind in wav flac mp3; do
  "$program" --export "$WORK/sample/sample.sidmix" "$WORK/sample/out.$kind"
done
"${CHECKS[@]}" --package "$(basename "$archive")" "$WORK/sample/out.wav"

"$program" & pid=$!
sleep 12
if [ -n "$PICTURE" ]; then
  case "$(uname -s)" in
    Darwin) screencapture -x "$PICTURE" || true ;;
    Linux)
      import -window root "$PICTURE"
      # Verify the packaged window under Xvfb, including the initial desktop position.
      # A running process and a screenshot alone cannot detect an oversized window.
      if [ "${RUNNER_OS:-}" = Linux ]; then
        LC_ALL=C xwininfo -root -tree
        LC_ALL=C xwininfo -name "New mix - SidMixMe" | awk '
          /Absolute upper-left X:/ { x = $NF }
          /Absolute upper-left Y:/ { y = $NF }
          /^  Width:/ { w = $NF }
          /^  Height:/ { h = $NF }
          END {
            print "Main window:", w, "x", h, "at", x, y
            if (w < 960 || h < 600 || x < 0 || y < 0 || x + w > 1024 || y + h > 768) exit 1
          }'
      fi ;;
  esac
fi
kill -0 "$pid"
kill "$pid"
wait "$pid" 2>/dev/null || true
echo "The window ran."
