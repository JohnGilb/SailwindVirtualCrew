// Builds VirtualCrew into .harness/stage and copies it into the modded test copies (never the real game).
import fs from 'node:fs'; import path from 'node:path'; import { build } from '../harness/lib.mjs'; import { ROOT } from './perf.mjs';
const out = path.dirname(build({ mod: true, harness: false }).mod);
for (const v of process.argv[2] === 'none' ? [] : ['modretail', 'moddev']) for (const f of ['SailwindVirtualCrew', 'SailwindVirtualCrew.Core']) for (const e of ['.dll', '.pdb'])
  if (fs.existsSync(path.join(out, f + e))) fs.copyFileSync(path.join(out, f + e), path.join(ROOT, v, 'BepInEx', 'plugins', 'SailwindVirtualCrew', f + e));
console.log('built', out, process.argv[2] === 'none' ? '(not copied)' : '');
