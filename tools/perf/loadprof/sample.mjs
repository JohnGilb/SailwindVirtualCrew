// node sample.mjs <label> [load]: launches the copy with the stack sampler, to the menu (and through a load of slot 13); writes .harness/perf/sample-<label>.txt
import fs from 'node:fs'; import path from 'node:path';
const ROOT = 'D:/Repos/SailwindVirtualCrew/.harness/perf'; process.env.SAILWIND_DIR = ROOT.replace(/\//g, '\\') + '\\loadprof';
const h = await import('file:///D:/Repos/SailwindVirtualCrew/tools/harness/lib.mjs');
const [, , label, load] = process.argv, out = `${ROOT}/sample-${label}.txt`, times = `${ROOT}/loadprof-${label}.txt`; for (const f of [out, times]) fs.rmSync(f, { force: true });
if (h.gamePids().length) throw new Error('Sailwind is running');
const plug = ROOT + '/loadprof/BepInEx/plugins/LoadProf/LoadProf.dll'; fs.rmSync(plug, { force: true }); fs.copyFileSync(ROOT + '/plugin/loadprof/LoadProf.dll', plug);
const box = h.SANDBOX, keep = ROOT + '/loadprof-slot13-keep', names = ['slot13.save', 'slot13'];
if (load && !fs.existsSync(keep)) { fs.mkdirSync(keep); for (const n of names) if (fs.existsSync(path.join(box, n))) fs.cpSync(path.join(box, n), path.join(keep, n), { recursive: true, preserveTimestamps: true }); }
try {
  if (load) h.seedFromRealSlot({ from: 13 });
  const r = await h.launch({ window: 'bottom', fps: 0, width: 2560, height: 1440, buildFirst: false, ...(load ? { slot: 13 } : {}), waitReadySec: 300, gameArgs: ['-force-gfx-jobs', 'legacy', '-lpOut', times, ...(process.env.NOSAMPLE ? [] : ['-lpSample', out]), ...(process.env.TRY ? ['-lpTry', process.env.TRY] : [])] });
  console.log(r.runDir);
  for (let i = 0; i < 100; i++) { const t = fs.readFileSync(times, 'utf8').split('\n'), m = t.find(l => /PHASE menu shown/.test(l)), c = t.find(l => /PHASE control/.test(l)); const mark = load ? c : m; if (mark && +t[t.length - 2].split('\t')[0] > +mark.split('\t')[0] + (+process.env.AFTER || 9000)) break; await new Promise(r => setTimeout(r, 500)); }
} finally {
  const q = Date.now(); await h.quit({}); for (let i = 0; i < 150 && h.gamePids().length; i++) await new Promise(r => setTimeout(r, 100)); console.log('closed in', ((Date.now() - q) / 1000).toFixed(1), 's');
  if (load) { for (const n of names) { fs.rmSync(path.join(box, n), { recursive: true, force: true }); if (fs.existsSync(path.join(keep, n))) fs.cpSync(path.join(keep, n), path.join(box, n), { recursive: true, preserveTimestamps: true }); } fs.rmSync(keep, { recursive: true, force: true }); }
}
