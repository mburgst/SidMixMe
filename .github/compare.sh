#!/usr/bin/env bash
# Optional manual CI job. Only generated pulses and catalogues, in fresh profiles.
set -euo pipefail
tmp=$(mktemp -d "${RUNNER_TEMP:?}/sidmixme-compare.XXXXXXXX")
trap 'rm -rf -- "$tmp"' EXIT
declare -A dll
for rev in v0.5.13 v0.5.14 HEAD; do
    src="$tmp/$rev"
    mkdir "$src"
    git archive "$rev" | tar -xf - -C "$src"
    mkdir -p "$src/native/out"
    cp -a native/out/linux "$src/native/out/"
    cp tests/SidMixMe.Checks/PerformanceChecks.cs "$src/tests/SidMixMe.Checks/"
    dotnet build "$src/SidMixMe.slnx" -c Release --artifacts-path "$tmp/build-$rev"
    dll[$rev]="$tmp/build-$rev/bin/SidMixMe.Checks/release/SidMixMe.Checks.dll"
done

# Alternate forward and reverse order. Each build takes each position twice.
for order in 'v0.5.13 v0.5.14 HEAD' 'HEAD v0.5.14 v0.5.13' \
             'v0.5.14 HEAD v0.5.13' 'v0.5.13 HEAD v0.5.14' \
             'HEAD v0.5.13 v0.5.14' 'v0.5.14 v0.5.13 HEAD'; do
    for rev in $order; do
        dotnet "${dll[$rev]}" --benchmark | tee "$tmp/last"
        printf '%s\t%s\n' "$rev" "$(tail -1 "$tmp/last")" >> "$tmp/measurements"
    done
done
python3 - "$tmp/measurements" <<'PY'
import json, statistics, sys
results = {}
with open(sys.argv[1]) as f:
    for line in f:
        rev, data = line.strip().split('\t')
        results.setdefault(rev, []).append(json.loads(data))
reference = results['v0.5.14'][0]
for rev, runs in results.items():
    metrics = {k: statistics.median(r[k] for r in runs) for k in reference
               if k.endswith(('Ms', 'Cpu', 'Bytes'))}
    print('Median', rev, json.dumps(metrics))
    for run in runs:
        for field in ('samples', 'pcmSha256', 'Bpm', 'FirstBeat', 'Loudness', 'Peak'):
            if run[field] != reference[field]:
                raise SystemExit(f'{rev}: mismatch in {field}')
print('Identical samples and measurements', reference['samples'], reference['pcmSha256'])
for field in ('analysisMs', 'analysisCpu', 'emulationMs', 'exportMs'):
    old, new = (statistics.median(r[field] for r in results[rev]) for rev in ('v0.5.14', 'HEAD'))
    if old:
        print(f'{field} change vs 0.5.14 {100 * (new / old - 1):+.2f}%')
PY

dotnet "${dll[HEAD]}" --analysis-benchmark
dotnet "${dll[HEAD]}" --setlist-benchmark
dotnet "${dll[HEAD]}" --range-benchmark
dotnet "${dll[HEAD]}" --browser-benchmark
dotnet "${dll[HEAD]}" --index-benchmark
for size in 10000 50000 100000; do
    dotnet "${dll[HEAD]}" --startup-benchmark "$size"
done
