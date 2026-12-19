// Pauses the game for different times and records what loose items do on unpausing. See docs/PauseJumps.md.
//   node tools/pause/run.mjs                  print the trials left (starts nothing)
//   node tools/pause/run.mjs --compile        only compile the probe (no game)
//   node tools/pause/run.mjs --go --quick     2 s, 1 min and 5 min
//   node tools/pause/run.mjs --go             2 s, 1, 5, 15 and 30 min, with 2 s controls between
//   --pauses 1800                             these lengths instead, in seconds
//   --round N (default 1; even rounds run longest first)  --fps N (0 = uncapped)  --no-build
// Resumable: trials in .harness/pause/results.json are skipped. Create .harness/pause/STOP to stop after a trial.
// Refuses to start while Sailwind is open, and never force-closes a game.
import fs from 'node:fs'; import path from 'node:path'; import { spawnSync } from 'node:child_process';
import * as h from '../harness/lib.mjs';
const here = path.join(h.REPO, 'tools', 'pause'), root = path.join(h.HARNESS_ROOT, 'pause'), out = path.join(root, 'trials'), save = path.join(root, 'save');
const dll = path.join(root, 'PauseProbe.dll'), resultsFile = path.join(root, 'results.json'), stop = path.join(root, 'STOP');
const argv = process.argv.slice(2), has = f => argv.includes(f), num = (f, d) => has(f) ? Number(argv[argv.indexOf(f) + 1]) : d;
const SLOT = 13, round = num('--round', 1), fps = num('--fps', 60);
const sleep = s => new Promise(r => setTimeout(r, s * 1000));
fs.mkdirSync(out, { recursive: true });

function compile() {
  const managed = path.join(h.GAME_DIR, 'Sailwind_Data', 'Managed'), core = path.join(h.GAME_DIR, 'BepInEx', 'core');
  const refs = [...fs.readdirSync(managed).filter(f => f.endsWith('.dll')).map(f => path.join(managed, f)), path.join(core, '0Harmony.dll')];
  const rsp = path.join(root, 'refs.rsp');
  fs.writeFileSync(rsp, refs.map(r => `-r:"${r}"`).join('\n'));
  const r = spawnSync(h.cscPath(), ['-nologo', '-noconfig', '-nostdlib+', '-target:library', '-langversion:latest', '-optimize+', '-nowarn:1701,1702', `-out:${dll}`, `@${rsp}`, path.join(here, 'PauseProbe.cs')], { encoding: 'utf8' });
  if (r.status !== 0) throw new Error('probe does not compile:\n' + r.stdout + r.stderr);
  return dll;
}

const lengths = has('--pauses') ? argv[argv.indexOf('--pauses') + 1].split(',').map(Number) : has('--quick') ? [60, 300] : [60, 300, 900, 1800];
if (round % 2 === 0) lengths.reverse();
const trials = [{ id: `r${round}-control0`, sec: 2 }];
// Each control is named after the pause before it, so --quick and the full round share their results.
for (const sec of lengths) trials.push({ id: `r${round}-${sec}s`, sec }, { id: `r${round}-control-after-${sec}s`, sec: 2 });
const results = fs.existsSync(resultsFile) ? JSON.parse(fs.readFileSync(resultsFile, 'utf8')) : {};
const todo = trials.filter(t => !results[t.id]);

if (has('--compile')) { console.log('compiled', compile()); process.exit(0); }
if (!has('--go')) {
  for (const t of todo) console.log(t.id, t.sec + ' s');
  console.log(`${todo.length} trials, about ${Math.ceil(todo.reduce((s, t) => s + t.sec + 45, 180) / 60)} min. Add --go to launch the game and run them.`);
  process.exit(0);
}
if (!todo.length) { console.log('All trials of this round are done; use --round N for another.'); process.exit(0); }
if (h.gamePids().length) { console.log('Sailwind is open: close it first. Nothing was started.'); process.exit(3); }
if (!fs.existsSync(path.join(save, `slot${SLOT}.save`))) { console.log('No save in ' + save); process.exit(3); }

// Always the same copy of the save, in the sandbox. A slot this script did not put there is left alone.
const mark = path.join(root, 'sandbox-slot-is-ours'), slotFile = path.join(h.SANDBOX, `slot${SLOT}.save`);
if (fs.existsSync(slotFile) && !fs.existsSync(mark)) { console.log(`The sandbox already has a slot ${SLOT} (${slotFile}) that is not from this script. Nothing was started.`); process.exit(3); }
compile();
fs.writeFileSync(mark, new Date().toISOString());
fs.cpSync(save, h.SANDBOX, { recursive: true });

const game = await h.launch({ slot: SLOT, window: 'show', fps, buildFirst: !has('--no-build') });
const ev = async (code, timeoutSec = 60) => (await h.call('eval', { code }, { timeoutSec, port: game.port })).value;
// A hang is a result: keep its stacks. The game is left as it is.
function hang(id) {
  const file = path.join(out, id + '.hang.txt');
  const sym = 'D:\\Program Files\\Unity\\Editor\\Data\\PlaybackEngines\\windowsstandalonesupport\\Variations\\win64_nondevelopment_mono';
  spawnSync(path.join(process.env.LOCALAPPDATA, 'Microsoft', 'WindowsApps', 'cdbX64.exe'), ['-pv', '-p', String(game.pid), '-y', sym, '-logo', file, '-c', '~*kn 20; qd'], { timeout: 60000 });
  return file;
}

let code = 0;
try {
  await ev(`H.Vars["probe"] = System.Reflection.Assembly.Load(System.IO.File.ReadAllBytes(@"${dll}")).GetType("PauseProbe"); "ok"`);
  const probe = (method, args) => ev(`((Type)H.Vars["probe"]).GetMethod("${method}").Invoke(null, ${args})`);
  console.log('oars:', JSON.stringify((await h.call('spawnItem', { item: 168, count: 2 }, { port: game.port })).spawned));
  await sleep(30);
  for (const t of todo) {
    if (fs.existsSync(stop)) { console.log('STOP found'); code = 2; break; }
    const csv = path.join(out, t.id + '.csv');
    const begun = String(await probe('Begin', `new object[] { @"${csv}", ${t.sec}f, 15f }`));
    console.log(`${new Date().toLocaleTimeString()} ${t.id}: pause ${t.sec} s; ${begun}`);
    if (!begun.startsWith('started')) { code = 1; break; }
    const deadline = Date.now() + (t.sec + 90) * 1000;
    let status = '', misses = 0;
    while (!/^(done|failed)/.test(status)) {
      await sleep(5);
      try { status = String(await probe('Status', 'null')); misses = 0; } catch (e) { misses++; status = 'no answer: ' + e.message; }
      if (misses >= 2 || Date.now() > deadline) { results[t.id] = { ...t, status: 'hang', stacks: hang(t.id), at: new Date().toISOString() }; break; }
    }
    if (!results[t.id] && status.startsWith('failed')) { console.log(status); code = 1; break; }
    results[t.id] ??= { ...t, status: 'done', summary: status.split(/\r?\n/).slice(1).filter(Boolean), at: new Date().toISOString() };
    fs.writeFileSync(resultsFile, JSON.stringify(results, null, 2));
    console.log(results[t.id].status + '\n  ' + (results[t.id].summary || []).join('\n  '));
    if (results[t.id].status === 'hang') { code = 4; break; }
    await sleep(20);
  }
} catch (e) { console.log(e.message); code = 1; }
// Ask the game to close; its watcher then puts the registry back.
if (code !== 4) try { await h.call('quit', {}, { timeoutSec: 10, port: game.port }); } catch (e) { console.log('the game did not take quit: ' + e.message); }
console.log(code === 4 ? `The game hung and is still open (pid ${game.pid}); close it, then run again to resume.` : code ? `stopped (${code}); run again to resume` : 'ROUND DONE');
process.exit(code);
