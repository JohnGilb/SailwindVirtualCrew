# Builds a mod project (Release, no copy into the game) and puts it in the test copies: build-mod.sh <project dir> <name> [copies]
# The sources are copied first and the copy loses its post-build steps, so nothing lands in the real game or the project.
set -e
HERE="$(cd "$(dirname "$0")" && pwd -W)"; ROOT="$(cd "$HERE/../.." && pwd -W)/.harness/perf"
MS=$(node --input-type=module -e "import fs from 'fs';import path from 'path';import {execFileSync,spawnSync} from 'child_process';const m=fs.readFileSync('$HERE/../harness/lib.mjs','utf8').match(/function findMsBuild[\s\S]*?\n}/)[0];console.log(new Function('fs','execFileSync','path','spawnSync','process',m+';return findMsBuild()')(fs,execFileSync,path,spawnSync,process))")
OUT="$ROOT/build/$2/"; SRC="$1"; mkdir -p "$OUT"
if grep -q 'CreateZip.ps1' "$1/$2.csproj"; then
  SRC="$ROOT/build/$2-src"; rm -rf "$SRC"; mkdir -p "$SRC"; (cd "$1" && cp -r *.cs *.csproj $(ls -d Properties sounds 2>/dev/null) "$SRC/")
  sed -i 's#<Target Name="CreateReleaseZip" AfterTargets="Build"#<Target Name="CreateReleaseZip"#' "$SRC/$2.csproj"
fi
"$MS" "$SRC/$2.csproj" -restore -t:Build -p:Configuration=Release "-p:OutDir=$OUT" "-p:IntermediateOutputPath=${OUT}obj/" -p:PostBuildEvent= -p:DeployToGame=false -v:minimal -nologo > "$OUT.log" 2>&1 || { grep -E "error" "$OUT.log" | sort -u; exit 1; }
grep -E "warning CS|->" "$OUT.log" || true
[ "$3" = none ] || for v in ${3:-modretail moddev}; do D="$ROOT/$v/BepInEx/plugins/$2"; mkdir -p "$D"; cp "$OUT$2.dll" "$D/"; done
