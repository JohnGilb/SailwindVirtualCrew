// What each mod costs a frame, split into windows (OnGUI), frame, physics, coroutine and patch work. One launch per scene. node mods.mjs [scene,...]
import { call } from './perf.mjs'; import { inScenes, TUNED } from './ab-mods.mjs';
for (const s of (process.argv[2] || 'sea,goldrock_day').split(',')) await inScenes({ variant: 'modretail', ...TUNED }, [s], async () => {
  console.log('== ' + s); console.log(await call('eval', { code: 'yield return AsmProf.Mods(12f);' }, 400)); });
