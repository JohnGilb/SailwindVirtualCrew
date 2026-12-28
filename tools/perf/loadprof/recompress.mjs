// Recompresses the LZMA bundles of the test copy's mods to LZ4 with the engine's own call. Test copy only.
import fs from 'node:fs'; import path from 'node:path';
const ROOT = 'D:\\Repos\\SailwindVirtualCrew\\.harness\\perf'; process.env.SAILWIND_DIR = ROOT + '\\loadprof';
const h = await import('file:///D:/Repos/SailwindVirtualCrew/tools/harness/lib.mjs');
const P = ROOT + '\\loadprof\\BepInEx\\plugins\\', tmp = ROOT + '\\loadprof-lz4\\', orig = ROOT + '\\loadprof-lzma\\';
const list = ['RealisticSkies\\realisticskies', 'ShipyardExpansion\\shipyard_expansion.assets', 'AgeOfExploration\\explorationscenery', 'AgeOfExploration\\exploration', 'ShatteredSeasExpansion\\veil piercer', 'Windicators\\windicators', 'Dinghies\\dinghies', 'BetterFishing\\Assets\\tools_bundle', 'Climate\\Assets\\meteorology_tools', 'scrambledseas.assets', 'NANDTweaks\\logos', 'MessageInABottle\\tesoro_bundle', 'ShipyardExpansion\\shipyard_expansion_ui.assets'];
if (h.gamePids().length) throw new Error('Sailwind is running');
try {
  await h.launch({ window: 'bottom', fps: 0, buildFirst: false, waitReadySec: 200 });
  for (const f of list) {
    fs.mkdirSync(path.dirname(tmp + f), { recursive: true });
    const code = `var sw = System.Diagnostics.Stopwatch.StartNew(); var op = UnityEngine.AssetBundle.RecompressAssetBundleAsync(@"${P + f}", @"${tmp + f}", UnityEngine.BuildCompression.LZ4Runtime, 0, UnityEngine.ThreadPriority.High); return H.Then(H.WaitUntil(() => op.isDone, 170f), () => op.result + " " + op.success + " " + sw.ElapsedMilliseconds + " ms");`;
    const r = await h.call('eval', { code, timeoutSec: 180 }, { timeoutSec: 190 }); console.log(f, r.value, (fs.statSync(P + f).size >> 20) + ' -> ' + (fs.statSync(tmp + f).size >> 20) + ' MB');
  }
} finally { await h.quit({}); }
for (const f of list) { fs.mkdirSync(path.dirname(orig + f), { recursive: true }); fs.renameSync(P + f, orig + f); fs.copyFileSync(tmp + f, P + f); }
