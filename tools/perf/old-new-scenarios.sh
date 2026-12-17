# Runs scenarios in the modded test copy with the old, then the new VirtualCrew build: old-new-scenarios.sh <rounds> <scenario...>
cd "$(dirname "$0")/../.."; export SAILWIND_DIR="$(pwd -W)/.harness/perf/modretail"; P=.harness/perf/modretail/BepInEx/plugins/SailwindVirtualCrew; N=$1; shift
for i in $(seq $N); do for v in old new; do cp .harness/perf/vc-$v/* $P/; echo "## $v $i"; node tools/harness/vc-harness.mjs run "$@" --no-build 2>&1 | grep -E "PASSED|FAILED|error"; done; done
