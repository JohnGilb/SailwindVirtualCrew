// node run.mjs <label> [deep] [islands] [cold]: launches the copy in .harness/perf/loadprof, loads slot 13 and writes .harness/perf/loadprof-<label>.txt
import fs from 'node:fs'; import path from 'node:path';
const ROOT = 'D:/Repos/SailwindVirtualCrew/.harness/perf'; process.env.SAILWIND_DIR = ROOT.replace(/\//g, '\\') + '\\loadprof';
const h = await import('file:///D:/Repos/SailwindVirtualCrew/tools/harness/lib.mjs');
const ISLANDS = ['Plugin', 'IslandPlacer', 'WorldSurvey', 'IslandSpawner', 'TerrainRotation', 'DetailGrass', 'Ponds', 'PropLibrary', 'RockSculptor', 'Wrecks', 'Camp', 'Gulls', 'Forage', 'Rumors', 'TornSails'].map(t => 'TerraIncognita:' + t)
  .concat(['Island', 'IslandTerrain', 'IslandRocks', 'Lighthouse', 'TradeHouse', 'IslandIce', 'PointRandy', 'CapeMercyDock', 'CapeMercyPort', 'CapeMercySfx'].map(t => 'LampOilIsland:' + t), 'TamarackIsland:MartelloTowerPlugin').join(',');
const [, , label, ...o] = process.argv; const out = `${ROOT}/loadprof-${label}.txt`; fs.rmSync(out, { force: true });
if (h.gamePids().length) throw new Error('Sailwind is running');
fs.mkdirSync(ROOT + '/loadprof/BepInEx/plugins/LoadProf', { recursive: true });
fs.copyFileSync(ROOT + '/plugin/loadprof/LoadProf.dll', ROOT + '/loadprof/BepInEx/plugins/LoadProf/LoadProf.dll');
const box = h.SANDBOX, keep = ROOT + '/loadprof-slot13-keep'; const names = ['slot13.save', 'slot13'];
if (!fs.existsSync(keep)) { fs.mkdirSync(keep); for (const n of names) if (fs.existsSync(path.join(box, n))) fs.cpSync(path.join(box, n), path.join(keep, n), { recursive: true, preserveTimestamps: true }); }
try {
  h.seedFromRealSlot({ from: 13 });
  const r = await h.launch({ window: 'bottom', fps: 0, width: 2560, height: 1440, buildFirst: false, slot: 13, waitReadySec: 400, gameArgs: ['-force-gfx-jobs', 'legacy', '-lpOut', out, ...(o.includes('deep') ? ['-lpDeep'] : []), ...(o.includes('islands') ? ['-lpTypes', ISLANDS] : [])] });
  console.log(r.runDir, JSON.stringify(r.load));
  for (let i = 0; i < 60 && !fs.readFileSync(out, 'utf8').includes('PHASE done'); i++) await new Promise(r => setTimeout(r, 500));
} finally {
  await h.quit({});
  for (const n of names) { fs.rmSync(path.join(box, n), { recursive: true, force: true }); if (fs.existsSync(path.join(keep, n))) fs.cpSync(path.join(keep, n), path.join(box, n), { recursive: true, preserveTimestamps: true }); }
  fs.rmSync(keep, { recursive: true, force: true });
}
