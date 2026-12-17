// Baseline of the modded copy, then a live comparison: node ab-mods.mjs '<on code>' '<off code>' [name]
import { call, launch, quit } from './perf.mjs';
import { SCENES, row } from './survey.mjs';
export const TUNED = { affinity: 5591040, args: ['-force-gfx-jobs', 'legacy'] };
/** Launches a modded copy, loads the save, and calls body(scene) in each scene. */
export async function inScenes(cfg, scenes, body) {
  const l = await launch(cfg); console.log(l.out);
  try {
    await call('load', { slot: 3, raw: true }, 300);
    for (const s of scenes) { await call('eval', { code: SCENES[s] }, 300); await body(s, l); }
  } catch (e) { console.log('FAILED', e.message.slice(0, 2500)); }
  await quit();
}
if (process.argv[1]?.endsWith('ab-mods.mjs')) {
  for (const [label, cfg] of [['modded stock', {}], ['modded launch', TUNED]]) await inScenes({ variant: 'modretail', ...cfg }, ['sea', 'goldrock_day'], async s => { const m = await call('measure', { seconds: 8 }); console.log(row(label + ' ' + s, m)); console.log('   ', Object.entries(m.loop).slice(0, 12).map(([k, v]) => k.split('.')[1] + ' ' + v).join(', ')); });
}
