#!/usr/bin/env bash
set -euo pipefail

# Core, mixer, window and package checks share this solution build until the
# last consumer finishes. Register it before building so failures clean up too.
base="$(cd -- "${RUNNER_TEMP:?}" && pwd -P)"
root="$RUNNER_TEMP/sidmixme-managed"
case "${1:-}" in
  build)
    mkdir "$root"
    echo "SIDMIXME_BUILD=$root" >> "${GITHUB_ENV:?}"
    echo "SIDMIXME_CHECKS_DLL=$root/bin/SidMixMe.Checks/release/SidMixMe.Checks.dll" >> "$GITHUB_ENV"
    dotnet build SidMixMe.slnx -c Release --artifacts-path "$root"
    ;;
  clean)
    # Only a successfully created job directory is registered in GITHUB_ENV.
    if [ "${SIDMIXME_BUILD:-}" = "$root" ]; then
      [ ! -L "$root" ] && [ "$(cd -- "$root" && pwd -P)" = "$base/sidmixme-managed" ] || exit 1
      rm -rf -- "$root"
    fi
    ;;
  *) exit 2 ;;
esac
