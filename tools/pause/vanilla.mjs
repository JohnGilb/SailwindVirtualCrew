// Runs VanillaProbe.cs in a new game with every mod left out, Virtual Crew included. Only the harness plugin (saves to the
// sandbox, window and settings care) and the probe load. The installed plugins are put back when the game exits.
//   node tools/pause/vanilla.mjs            compile only
//   node tools/pause/vanilla.mjs --go       run (about 4 min); refuses while Sailwind is open
//   --find                                  instead, list what moves the ship while paused
//   --all-mods                              keep every installed mod; ZorkFixes only with --zorkfixes (the installed build).
//                                           Loads the at_sea_crewed fixture: a new game does not start under the probe with them
//   --switches                              with --zorkfixes: check the on/off setting of each of its fixes instead
//   --dll=<file>                            with --zorkfixes: this build instead of a fresh one
//   --zorkfixes                             build ZorkFixes and load it too, to check its fix
import fs from 'node:fs'; import path from 'node:path'; import { spawnSync } from 'node:child_process';
import * as h from '../harness/lib.mjs';
const root = path.join(h.HARNESS_ROOT, 'pause'), dir = path.join(root, 'VanillaProbe'), out = path.join(root, 'vanilla.txt');
fs.mkdirSync(dir, { recursive: true });
const managed = path.join(h.GAME_DIR, 'Sailwind_Data', 'Managed'), core = path.join(h.GAME_DIR, 'BepInEx', 'core');
const refs = [...fs.readdirSync(managed).filter(f => f.endsWith('.dll')).map(f => path.join(managed, f)), path.join(core, '0Harmony.dll'), path.join(core, 'BepInEx.dll')];
const rsp = path.join(root, 'vanilla.rsp'); fs.writeFileSync(rsp, refs.map(r => `-r:"${r}"`).join('\n'));
const c = spawnSync(h.cscPath(), ['-nologo', '-noconfig', '-nostdlib+', '-target:library', '-langversion:latest', '-nowarn:1701,1702', `-out:${path.join(dir, 'VanillaProbe.dll')}`, `@${rsp}`, path.join(h.REPO, 'tools', 'pause', 'VanillaProbe.cs')], { encoding: 'utf8' });
if (c.status !== 0) { console.log(c.stdout + c.stderr); process.exit(1); }
console.log('compiled');
if (!process.argv.includes('--go')) process.exit(0);
if (h.gamePids().length) { console.log('Sailwind is open: close it first.'); process.exit(3); }
fs.rmSync(out, { force: true });
const withFix = process.argv.includes('--zorkfixes');
const allMods = process.argv.includes('--all-mods');
const plugins = { VanillaProbe: dir };
if (allMods) { if (!withFix) plugins.ZorkFixes = null; } else
for (const e of fs.readdirSync(h.PLUGINS, { withFileTypes: true }))
  if ((e.isDirectory() || /\.dll$/i.test(e.name)) && !/^SailwindVirtualCrew/i.test(e.name)) plugins[e.name] = null;
if (withFix && !allMods) {
  const given = process.argv.find(x => x.startsWith('--dll='))?.slice(6);
  if (!given) h.buildZorkFixes();
  const only = path.join(root, 'ZorkFixes'); fs.mkdirSync(only, { recursive: true });
  fs.copyFileSync(given || path.join(h.STAGE, 'zorkfixes', 'ZorkFixes.dll'), path.join(only, 'ZorkFixes.dll'));
  plugins.ZorkFixes = only;
}
const switches = process.argv.includes('--switches');
// Two fixes start turned off in the settings file, which is put back afterwards.
const cfg = path.join(h.GAME_DIR, 'BepInEx', 'config', 'com.johngilb.zorkfixes.cfg'), cfgWas = switches && fs.existsSync(cfg) ? fs.readFileSync(cfg) : null;
const cfgBack = () => { if (!switches) return; if (cfgWas) fs.writeFileSync(cfg, cfgWas); else fs.rmSync(cfg, { force: true }); };
if (switches) { fs.writeFileSync(path.join(root, 'zorkfixes.cfg.bak'), cfgWas ?? ''); fs.writeFileSync(cfg, (cfgWas ?? '').toString() + '\n[Fixes]\n\nSleepFlooding = false\nPauseLaunch = false\n'); }
process.on('exit', cfgBack);
const go = out + '.go'; fs.rmSync(go, { force: true });
const g = await h.launch({ withoutMod: !allMods, ...(allMods ? { fixture: 'at_sea_crewed' } : {}), buildFirst: false, plugins, fps: process.argv.includes('--find') ? 0 : 40, gameArgs: ['-vanillaProbeOut', out, ...(process.argv.includes('--find') ? ['-vanillaProbeFind'] : []), ...(allMods ? ['-vanillaProbeAttach'] : []), ...(switches ? ['-vanillaProbeSwitches'] : [])] });
fs.writeFileSync(go, ''); // an attached probe waits for the fixture's setup to finish
console.log('launched', g.pid, g.runDir);
const end = Date.now() + 330000; const read = () => fs.existsSync(out) ? fs.readFileSync(out, 'utf8') : '';
while (Date.now() < end && !/^END/m.test(read()) && h.gamePids().includes(g.pid)) await new Promise(r => setTimeout(r, 1000));
await new Promise(r => setTimeout(r, 6000));
if (h.gamePids().includes(g.pid)) await h.quit({ timeoutSec: 5 });
const back = h.restorePluginOverrides?.(); if (back?.length) console.log('restored', back.length);
console.log(read() || 'no output');
