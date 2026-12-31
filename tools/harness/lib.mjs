// Shared launcher / client logic for the Virtual Crew validation harness.
// See docs/ValidationTooling.md. Used by vc-harness.mjs (CLI) and mcp-server.mjs (MCP wrapper).

import { spawn, spawnSync, execFileSync } from 'node:child_process';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { comparePack, installReportSave, preparePack } from './packs.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
export const REPO = path.resolve(here, '..', '..');
export const GAME_DIR = process.env.SAILWIND_DIR || 'D:\\Program Files (x86)\\Steam\\steamapps\\common\\Sailwind';
export const GAME_EXE = path.join(GAME_DIR, 'Sailwind.exe');
export const PLUGINS = path.join(GAME_DIR, 'BepInEx', 'plugins');
export const HARNESS_ROOT = path.join(REPO, '.harness');
export const STAGE = path.join(HARNESS_ROOT, 'stage');
export const SANDBOX = path.join(HARNESS_ROOT, 'sandbox');
export const RUNS = path.join(HARNESS_ROOT, 'runs');
export const STATE_FILE = path.join(HARNESS_ROOT, 'state.json');
export const REG_KEY = 'HKCU\\Software\\Raw Lion Workshop\\Sailwind';
export const REG_BACKUP = path.join(HARNESS_ROOT, 'registry-backup.reg');
export const REAL_SAVES = path.join(process.env.USERPROFILE || 'C:\\Users\\Default', 'AppData', 'LocalLow', 'Raw Lion Workshop', 'Sailwind');
export const DEFAULT_PORT = 47811;

const log = (...a) => process.stderr.write(a.join(' ') + '\n');

// ------------------------------------------------------------------ state

export function readState() {
  try { return JSON.parse(fs.readFileSync(STATE_FILE, 'utf8')); } catch { return null; }
}

function writeState(s) {
  fs.mkdirSync(HARNESS_ROOT, { recursive: true });
  fs.writeFileSync(STATE_FILE, JSON.stringify(s, null, 2));
}

export function gamePids() {
  const out = spawnSync('tasklist', ['/FI', 'IMAGENAME eq Sailwind.exe', '/FO', 'CSV', '/NH'], { encoding: 'utf8' }).stdout || '';
  return out.split(/\r?\n/).map(l => l.match(/^"Sailwind\.exe","(\d+)"/i)).filter(Boolean).map(m => Number(m[1]));
}

// The games it is all right to close. With SAILWIND_DIR naming a copy of the game, only that copy: another may be in play.
function ownPids() {
  const pids = gamePids();
  if (!process.env.SAILWIND_DIR) return pids;
  const own = path.resolve(process.env.SAILWIND_DIR).toLowerCase() + path.sep;
  return pids.filter(pid => {
    const exe = (spawnSync('powershell', ['-NoProfile', '-Command', `(Get-Process -Id ${pid}).Path`], { encoding: 'utf8' }).stdout || '').trim().toLowerCase();
    return exe.startsWith(own);
  });
}

// ------------------------------------------------------------------ build / deploy

function findMsBuild() {
  const vswhere = 'C:\\Program Files (x86)\\Microsoft Visual Studio\\Installer\\vswhere.exe';
  const out = spawnSync(vswhere, ['-all', '-products', '*', '-requires', 'Microsoft.Component.MSBuild', '-find', 'MSBuild\\**\\Bin\\MSBuild.exe'], { encoding: 'utf8' }).stdout || '';
  const found = out.split(/\r?\n/).map(s => s.trim()).filter(Boolean);
  if (!found.length) throw new Error('MSBuild not found via vswhere');
  // Prefer a full Visual Studio install (what the project is normally built with).
  return found.find(p => !/BuildTools/i.test(p)) || found[0];
}

/** Roslyn csc.exe for the eval command (compiled inside the game process); prefers full Visual Studio. */
export function cscPath() {
  try {
    const roslyn = path.join(path.dirname(findMsBuild()), 'Roslyn', 'csc.exe');
    return fs.existsSync(roslyn) ? roslyn : null;
  } catch { return null; }
}

function run(cmd, args, opts = {}) {
  const r = spawnSync(cmd, args, { encoding: 'utf8', maxBuffer: 64 * 1024 * 1024, ...opts });
  const output = (r.stdout || '') + (r.stderr || '');
  if (r.status !== 0) {
    const tail = output.split(/\r?\n/).filter(l => /error|warn/i.test(l)).slice(-30).join('\n') || output.slice(-4000);
    throw new Error(`${path.basename(cmd)} failed (exit ${r.status}):\n${tail}`);
  }
  return output;
}

/** Black Box, which writes the problem reports and comes with the mod: a peer repository. */
export const BLACKBOX_REPO = process.env.SAILWINDBLACKBOX_DIR || path.resolve(REPO, '..', 'SailwindBlackBox');

/** Builds Black Box into .harness/stage/blackbox. Null, with a warning, without its repository: Crew runs without it. */
export function buildBlackBox() {
  const project = path.join(BLACKBOX_REPO, 'BlackBox.csproj');
  if (!fs.existsSync(project)) {
    log(`Black Box not found at ${BLACKBOX_REPO} (set SAILWINDBLACKBOX_DIR): no problem reports or buffers in this build.`);
    return null;
  }
  const out = path.join(STAGE, 'blackbox');
  run('dotnet', ['build', project, '-c', 'Release', '-o', out, '-v:minimal', '-nologo']);
  return path.join(out, 'BlackBox.dll');
}

/** Builds the mod and the harness into .harness/stage without touching the game folder. */
export function build({ mod = true, harness = true } = {}) {
  const results = {};
  if (mod) {
    const out = path.join(STAGE, 'mod') + path.sep;
    // CoreBuild (not Build) skips the project's AfterTargets="Build" release-zip step, and the
    // cleared PostBuildEvent skips the direct copy into the (possibly locked) plugins folder.
    // -restore: the mod references the SDK-style core project, which needs its packages restored.
    run(findMsBuild(), [path.join(REPO, 'SailwindVirtualCrew.csproj'), '-restore', '-t:CoreBuild', '-p:Configuration=Debug',
      `-p:OutDir=${out}`, '-p:PostBuildEvent=', '-v:minimal', '-nologo']);
    results.mod = path.join(out, 'SailwindVirtualCrew.dll');
    results.blackBox = buildBlackBox();
  }
  if (harness) {
    const out = path.join(STAGE, 'harness');
    run('dotnet', ['build', path.join(REPO, 'Harness', 'SailwindVirtualCrew.Harness.csproj'), '-c', 'Debug', '-o', out, '-v:minimal', '-nologo']);
    results.harness = path.join(out, 'SailwindVirtualCrew.Harness.dll');
  }
  return results;
}

/**
 * Companion plugins kept in peer repositories, hot-reloadable with reload {mod:<key>}. Each repo defaults to a
 * sibling of this one; the env var overrides it. Keep in step with PeerMods in Harness/Commands.ReloadPeerMods.cs.
 */
export const PEER_MODS = {
  zorkfixes: { name: 'ZorkFixes', repo: process.env.ZORKFIXES_DIR || path.resolve(REPO, '..', 'ZorkFixes'), env: 'ZORKFIXES_DIR' },
  lanterntweaks: { name: 'LanternTweaks', repo: process.env.LANTERNTWEAKS_DIR || path.resolve(REPO, '..', 'LanternTweaks'), env: 'LANTERNTWEAKS_DIR' },
  sailwindperformance: { name: 'SailwindPerformance', repo: process.env.SAILWINDPERFORMANCE_DIR || path.resolve(REPO, '..', 'SailwindPerformance'), env: 'SAILWINDPERFORMANCE_DIR' },
};

/** The companion ZorkFixes plugin's repository (a peer of this one). */
export const ZORKFIXES_REPO = PEER_MODS.zorkfixes.repo;

/**
 * Builds a peer plugin into .harness/stage/<key> for a hot reload ({mod:<key>}). The cleared PostBuildEvent skips
 * its xcopy into the plugins folder, where the running game has the DLL locked; SkipReleaseZip keeps this debug
 * build out of the mod's release zip.
 */
export function buildPeerMod(key) {
  const mod = PEER_MODS[key];
  if (!mod) throw new Error(`unknown peer mod ${key} (${Object.keys(PEER_MODS).join(', ')})`);
  const project = path.join(mod.repo, `${mod.name}.csproj`);
  if (!fs.existsSync(project)) throw new Error(`${mod.name} project not found at ${project} (set ${mod.env})`);
  const out = path.join(STAGE, key) + path.sep;
  run(findMsBuild(), [project, '-t:Build', '-p:Configuration=Debug', `-p:OutDir=${out}`, '-p:PostBuildEvent=', '-p:SkipReleaseZip=true', '-v:minimal', '-nologo']);
  return path.join(out, `${mod.name}.dll`);
}

/** Builds ZorkFixes into .harness/stage/zorkfixes for a hot reload ({mod:'zorkfixes'}). */
export function buildZorkFixes() {
  return buildPeerMod('zorkfixes');
}

/**
 * Copies the mod's data folders into its plugin folder: crew voice samples and the crew's lines files (the cleared
 * PostBuildEvent would otherwise be the only thing copying them). Safe while the game runs, which reads them only
 * on load, so a hot reload (whose new generation reads them afresh) needs this too.
 */
export function deployData(plugins = livePlugins()) {
  const copied = [];
  const copyTree = (src, dest) => {
    if (!fs.existsSync(src)) return;
    fs.cpSync(src, dest, { recursive: true, force: true });
    copied.push(dest + path.sep);
  };
  copyTree(path.join(REPO, 'audio', 'Animalese'), path.join(plugins, 'SailwindVirtualCrew', 'Sounds', 'Animalese'));
  copyTree(path.join(REPO, 'Lines'), path.join(plugins, 'SailwindVirtualCrew', 'Lines'));
  return copied;
}

/** The Crew API's sample mod (Samples/CrewApiSample), as a plugin folder for a launch's overrides. Needs the mod staged. */
export const SAMPLE_MOD = 'CrewApiSample';

export function buildSample() {
  const out = path.join(STAGE, 'sample');
  run('dotnet', ['build', path.join(REPO, 'Samples', SAMPLE_MOD, `${SAMPLE_MOD}.csproj`), '-c', 'Debug', '-o', out, '-v:minimal', '-nologo']);
  return out;
}

/** The plugins folder the running game loaded from: a mod pack's (packs.mjs), or the installed one. */
function livePlugins() {
  const st = readState();
  return st?.pluginsDir && gamePids().includes(st.pid) ? st.pluginsDir : PLUGINS;
}

/** Copies staged DLLs into BepInEx/plugins, or a mod pack's. Refuses while the game is running (the DLLs are locked). */
export function deploy({ mod = true, harness = true, plugins = PLUGINS } = {}) {
  if (gamePids().length) throw new Error('Sailwind is running; quit it before deploying (or use launch --restart).');
  const copied = [];
  const copy = (srcDir, name, destDir) => {
    for (const ext of ['.dll', '.pdb']) {
      const src = path.join(srcDir, name + ext);
      if (!fs.existsSync(src)) continue;
      fs.mkdirSync(destDir, { recursive: true });
      fs.copyFileSync(src, path.join(destDir, name + ext));
      copied.push(path.join(destDir, name + ext));
    }
  };
  if (mod) {
    copy(path.join(STAGE, 'mod'), 'SailwindVirtualCrew', path.join(plugins, 'SailwindVirtualCrew'));
    copy(path.join(STAGE, 'mod'), 'SailwindVirtualCrew.Core', path.join(plugins, 'SailwindVirtualCrew'));
    // In the mod's own folder, as in the release zip.
    copy(path.join(STAGE, 'blackbox'), 'BlackBox', path.join(plugins, 'SailwindVirtualCrew', 'BlackBox'));
    copied.push(...deployData(plugins));
  }
  if (harness) {
    const dest = path.join(plugins, 'SailwindVirtualCrew.Harness');
    copy(path.join(STAGE, 'harness'), 'SailwindVirtualCrew.Harness', dest);
  }
  return copied;
}

// ------------------------------------------------------------------ plugin overrides

// A harness launch can run with other builds of the installed plugins than the ones in BepInEx/plugins: a bug
// report's version of another mod, say. Each override moves the installed entry (a folder or a DLL directly under
// plugins) aside into .harness/plugin-swap, puts the given build in its place, and records both in a manifest. The
// originals go back when the game exits: harness quit, the detached watcher, or failing those the next launch.
//
//   plugins: { "CargoController": "C:/builds/CargoController-github" }   folder, .dll or .zip, in place of that entry
//            { "CargoController": null }                                  leave the plugin out for this run
export const PLUGIN_SWAP = path.join(HARNESS_ROOT, 'plugin-swap');
const SWAP_MANIFEST = path.join(PLUGIN_SWAP, 'manifest.json');

function readSwapManifest() {
  try { return JSON.parse(fs.readFileSync(SWAP_MANIFEST, 'utf8')); } catch { return null; }
}

function entryPath(name) {
  if (!name || /[\\/]/.test(name) || name === '.' || name === '..') throw new Error(`Plugin override "${name}": give an entry directly under BepInEx/plugins (a folder or DLL name).`);
  return path.join(PLUGINS, name);
}

/** Puts a source (folder, .dll or .zip) at dest. A zip holding BepInEx/plugins/... contributes what is under it. */
function installOverride(source, dest, isDllEntry) {
  const src = path.resolve(source);
  if (!fs.existsSync(src)) throw new Error(`Plugin override source not found: ${src}`);
  if (fs.statSync(src).isDirectory()) {
    if (isDllEntry) throw new Error(`Plugin override for ${path.basename(dest)} must be a .dll, not a folder.`);
    fs.cpSync(src, dest, { recursive: true });
    return;
  }
  if (/\.dll$/i.test(src)) {
    if (isDllEntry) fs.copyFileSync(src, dest);
    else { fs.mkdirSync(dest, { recursive: true }); fs.copyFileSync(src, path.join(dest, path.basename(src))); }
    return;
  }
  if (/\.zip$/i.test(src)) {
    const tmp = path.join(PLUGIN_SWAP, 'unzip-' + Date.now());
    fs.mkdirSync(tmp, { recursive: true });
    try {
      // Windows' own bsdtar reads zips; Git's GNU tar, which may come first on PATH, does not.
      const winTar = path.join(process.env.SystemRoot || 'C:\\Windows', 'System32', 'tar.exe');
      run(fs.existsSync(winTar) ? winTar : 'tar', ['-xf', src, '-C', tmp]);
      // Release zips usually hold BepInEx/plugins/<Name>/...: take the contents of that folder when there is one.
      let root = tmp;
      const nested = path.join(tmp, 'BepInEx', 'plugins');
      if (fs.existsSync(nested)) {
        const inner = fs.readdirSync(nested);
        root = inner.length === 1 && fs.statSync(path.join(nested, inner[0])).isDirectory() ? path.join(nested, inner[0]) : nested;
      }
      if (isDllEntry) {
        const dll = fs.readdirSync(root).find(f => f.toLowerCase() === path.basename(dest).toLowerCase());
        if (!dll) throw new Error(`${src} holds no ${path.basename(dest)}`);
        fs.copyFileSync(path.join(root, dll), dest);
      } else fs.cpSync(root, dest, { recursive: true });
    } finally { fs.rmSync(tmp, { recursive: true, force: true }); }
    return;
  }
  throw new Error(`Plugin override source must be a folder, .dll or .zip: ${src}`);
}

/**
 * Puts the originals back from a previous run's overrides, if any are out and no game is running (its DLLs are
 * locked while it runs). With pid, only that launch's overrides (the watcher must not undo a newer launch's).
 */
export function restorePluginOverrides({ pid = null } = {}) {
  const m = readSwapManifest();
  if (!m || !m.entries?.length) return [];
  if (pid !== null && m.pid !== pid) return [];
  if (gamePids().length) return [];
  const restored = [];
  // One entry at a time, dropping each from the manifest once it is back: a retry after a failure part-way (a file
  // still locked) must never delete an original that has already been put back.
  while (m.entries.length) {
    const e = m.entries[0];
    const dest = entryPath(e.name);
    if (e.backup && !fs.existsSync(e.backup)) {
      log(`Plugin override: the original ${e.name} is not in ${PLUGIN_SWAP}; leaving ${dest} as it is.`);
    } else {
      fs.rmSync(dest, { recursive: true, force: true });
      if (e.backup) fs.renameSync(e.backup, dest);
    }
    restored.push(e.name);
    m.entries.shift();
    fs.writeFileSync(SWAP_MANIFEST, JSON.stringify(m, null, 2));
  }
  fs.rmSync(SWAP_MANIFEST, { force: true });
  log(`Restored installed plugins after a harness override: ${restored.join(', ')}`);
  return restored;
}

/** Applies plugin overrides for the next launch (the game must not be running). Returns what changed. */
export function applyPluginOverrides(plugins, { withoutMod = false } = {}) {
  restorePluginOverrides();
  const names = Object.keys(plugins || {});
  if (!names.length) return [];
  if (gamePids().length) throw new Error('Sailwind is running; plugin overrides need it closed.');
  const own = names.find(n => /^SailwindVirtualCrew(\.Harness)?$/i.test(n));
  if (own && !(withoutMod && own === 'SailwindVirtualCrew' && plugins[own] === null))
    throw new Error(`${own} is built and deployed by the harness itself; it cannot be overridden.`);
  if (readSwapManifest()?.entries?.length) throw new Error(`Earlier plugin overrides are still in place; see ${SWAP_MANIFEST}.`);
  fs.mkdirSync(PLUGIN_SWAP, { recursive: true });
  const manifest = { pid: null, appliedAt: new Date().toISOString(), entries: [] };
  const save = () => fs.writeFileSync(SWAP_MANIFEST, JSON.stringify(manifest, null, 2));
  try {
    for (const name of names) {
      const dest = entryPath(name);
      const isDllEntry = /\.dll$/i.test(name);
      let backup = null;
      if (fs.existsSync(dest)) {
        backup = path.join(PLUGIN_SWAP, name);
        // Never overwrite a stale copy: it may be the only original left.
        if (fs.existsSync(backup)) throw new Error(`${backup} already exists (left from an earlier override?); check it against ${dest} and remove it.`);
        fs.renameSync(dest, backup);
      }
      // Recorded before installing, so a failure part-way still restores this entry.
      manifest.entries.push({ name, backup, source: plugins[name] ? path.resolve(plugins[name]) : null });
      save();
      if (plugins[name]) installOverride(plugins[name], dest, isDllEntry);
    }
  } catch (e) {
    restorePluginOverrides();
    throw e;
  }
  log(`Plugin overrides for this launch: ${manifest.entries.map(e => e.name + ' <- ' + (e.source || '(left out)')).join(', ')}`);
  return manifest.entries.map(e => ({ name: e.name, source: e.source }));
}

/** Records which launch the overrides belong to, so its watcher restores them when that game exits. */
function claimPluginOverrides(pid) {
  const m = readSwapManifest();
  if (!m || !m.entries?.length) return;
  m.pid = pid;
  fs.writeFileSync(SWAP_MANIFEST, JSON.stringify(m, null, 2));
}

// ------------------------------------------------------------------ registry snapshot

/** If a backup exists and no game is running, a previous harness run never restored it: do it now. */
export function restoreStaleRegistry() {
  if (!fs.existsSync(REG_BACKUP) || gamePids().length) return false;
  run('reg', ['import', REG_BACKUP]);
  fs.rmSync(REG_BACKUP);
  log('Restored registry settings left over from a previous harness run.');
  return true;
}

function snapshotRegistry() {
  fs.mkdirSync(HARNESS_ROOT, { recursive: true });
  run('reg', ['export', REG_KEY, REG_BACKUP, '/y']);
}

/** Detached watcher: waits for the game to exit, then restores the registry snapshot and any plugin overrides. */
function startRegistryWatcher(pid, backup = REG_BACKUP) {
  const child = spawn(process.execPath, [path.join(here, 'registry-watcher.mjs'), String(pid), backup || ''],
    { detached: true, stdio: 'ignore', windowsHide: true });
  child.unref();
}

// ------------------------------------------------------------------ launch / quit

function foregroundHwnd() {
  const ps = 'Add-Type -Name W -Namespace U -MemberDefinition \'[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();\'; [U.W]::GetForegroundWindow().ToInt64()';
  try {
    return Number(execFileSync('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', ps], { encoding: 'utf8', windowsHide: true }).trim()) || 0;
  } catch { return 0; }
}

const sleep = ms => new Promise(r => setTimeout(r, ms));

export async function launch({ port = DEFAULT_PORT, window = 'minimized', fps = 40,   // under 30 the game (1.0.3 on) puts the player off the boat as they leave a deck
  mute = true, width = 1280, height = 720,
  buildFirst = true, mod = true, restart = false, slot = null, fixture = null, waitReadySec = 120, hidden = true,
  noWindows = false, interactive = false, realSaves = false, plugins = null, gameArgs = [], withoutMod = false,
  pack = null, reportSave = false, modUpdater = false } = {}) {
  // withoutMod: leave Virtual Crew itself out. The harness's commands need it, so such a launch only reaches the start
  // menu and can't be driven; read its Player.log (see absent).
  if (withoutMod) {
    if (slot !== null || fixture || buildFirst || realSaves) throw new Error('withoutMod takes no slot, fixture, build or real saves.');
    plugins = { ...plugins, SailwindVirtualCrew: null };
  }
  // pack: load BepInEx and the plugins of a mod pack (packs.mjs) instead of the installed ones, which stay untouched;
  // plugins then changes the pack's plugins, for this launch. reportSave: load the save of the pack's report.
  if (pack && (withoutMod || realSaves)) throw new Error('A mod pack takes neither withoutMod nor real saves.');
  if (reportSave && (!pack || fixture)) throw new Error('reportSave needs a pack, and takes no fixture.');
  // gameArgs: extra engine switches, e.g. ['-force-gfx-jobs', 'legacy'] (tools/perf).
  // realSaves: play-persistent. The "sandbox" is the real save folder, so saves persist like a normal launch,
  // and settings changed in game (resolution, volume) are kept rather than restored afterwards.
  const saveDir = realSaves ? REAL_SAVES : SANDBOX;
  if (realSaves && (slot !== null || fixture)) throw new Error('realSaves does not take a slot or fixture.');
  // noWindows: the mod creates no windows at all (-vcNoWindows), to prove its logic does not depend on them.
  // modUpdater: leave the Mod Update Checker on. The harness switches it off otherwise, as its window covers screenshots.
  // interactive: a person plays (vc-harness play). The game keeps its own resolution, window, frame rate and
  // sound, and may take focus; the control server, sandbox and log capture still run.
  if (interactive) { window = 'show'; fps = 0; mute = false; hidden = false; }
  // hidden: start the process with SW_HIDE. Unity then never activates its window during boot (before the
  // harness plugin loads and can guard focus); the plugin minimizes it once loaded.
  if (gamePids().length) {
    if (!restart) throw new Error('Sailwind is already running. Use restart, or quit first.');
    await quit({});
  }
  restoreStaleRegistry();
  // Also puts back what an earlier launch's overrides left out, before deploying.
  const pluginOverrides = applyPluginOverrides(pack ? null : plugins, { withoutMod });
  const packed = pack ? preparePack(pack, { overrides: plugins, install: installOverride }) : null;
  let savedFrom = null;
  if (reportSave) {
    if (slot === null || slot === undefined) slot = 1;
    savedFrom = installReportSave(pack, Number(slot));
  }
  if (fixture) {
    if (slot === null || slot === undefined) slot = 1;
    installFixture(fixture, Number(slot));
  }
  if (packed) {
    // The pack's plugins folder was laid out just now, so the mod and the harness always have to go in.
    if (buildFirst) build({ mod, harness: true });
    deploy({ plugins: packed.plugins });
    for (const own of ['SailwindVirtualCrew', 'SailwindVirtualCrew.Harness'])
      if (!fs.existsSync(path.join(packed.plugins, own, own + '.dll'))) throw new Error(`${own} has not been built yet; launch without no-build.`);
  } else if (buildFirst) { build({ mod, harness: true }); deploy({ mod, harness: true }); }
  else if (!fs.existsSync(path.join(PLUGINS, 'SailwindVirtualCrew.Harness', 'SailwindVirtualCrew.Harness.dll')))
    throw new Error('Harness plugin is not deployed; run build + deploy first.');

  fs.mkdirSync(saveDir, { recursive: true });
  const runDir = path.join(RUNS, new Date().toISOString().replace(/[:.]/g, '-').replace('T', '_').slice(0, 19));
  fs.mkdirSync(runDir, { recursive: true });

  if (!realSaves) snapshotRegistry();
  const restoreFocus = interactive ? 0 : foregroundHwnd();
  const csc = cscPath();
  const args = [
    '-vcHarness',
    '-vcHarnessPort', String(port),
    '-vcHarnessSandbox', saveDir,
    '-vcHarnessOutput', runDir,
    '-vcHarnessRepo', REPO,
    '-vcHarnessRestoreFocus', String(restoreFocus),
    '-vcHarnessWindow', window,
    '-vcHarnessFps', String(fps),
    '-vcHarnessMute', mute ? '1' : '0',
    ...(csc ? ['-vcHarnessCsc', csc] : []),
    ...(noWindows ? ['-vcNoWindows'] : []),
    ...(modUpdater ? ['-vcHarnessModUpdater'] : []),
    '-logFile', path.join(runDir, 'Player.log'),
    ...(interactive ? ['-vcHarnessInteractive'] : [
      '-screen-fullscreen', '0',
      '-screen-width', String(width),
      '-screen-height', String(height),
    ]),
    ...gameArgs,
    // Doorstop's own switches win over doorstop_config.ini, so another BepInEx folder needs no change to the game's.
    ...(packed ? ['--doorstop-enabled', 'true', '--doorstop-target-assembly', packed.preloader] : []),
  ];
  const child = spawn(GAME_EXE, args, { cwd: GAME_DIR, detached: true, stdio: 'ignore', windowsHide: hidden });
  child.unref();
  const pid = child.pid;
  claimPluginOverrides(pid);
  if (!realSaves) startRegistryWatcher(pid);
  else if (pluginOverrides.length) startRegistryWatcher(pid, null);
  writeState({ pid, port, runDir, launchedAt: new Date().toISOString(), window, restoreFocus, interactive, realSaves, saveDir,
    ...(packed ? { pack, pluginsDir: packed.plugins } : {}) });
  log(`Launched Sailwind pid=${pid} port=${port} run=${runDir}`);

  const deadline = Date.now() + waitReadySec * 1000;
  let ready = false;
  while (Date.now() < deadline) {
    if (!gamePids().includes(pid)) throw new Error(`Sailwind exited during startup. See ${path.join(runDir, 'Player.log')} and ${path.join(packed ? packed.root : path.join(GAME_DIR, 'BepInEx'), 'LogOutput.log')}.`);
    try { const r = await fetch(`http://127.0.0.1:${port}/ping`); if (r.ok) { ready = true; break; } } catch { }
    await sleep(1000);
  }
  if (!ready) throw new Error(`Harness did not answer on port ${port} within ${waitReadySec}s.`);
  if (withoutMod) return { pid, port, runDir, pluginOverrides };
  // /ping answers from the listener thread; also wait for the main thread to start serving.
  const ping = await call('ping', {}, { timeoutSec: Math.max(10, (deadline - Date.now()) / 1000), port });
  const result = { pid, port, runDir, ping, ...(pluginOverrides.length ? { pluginOverrides } : {}) };
  if (packed) {
    await sleep(2500); // BepInEx writes its log out every two seconds
    result.pack = { name: pack, ...comparePack(pack, fs.readFileSync(path.join(packed.root, 'LogOutput.log'), 'utf8'), ping?.gameVersion) };
    if (savedFrom) result.reportSave = savedFrom;
  }
  if (slot !== null && slot !== undefined) result.load = await call('loadSlot', { slot: Number(slot) }, { timeoutSec: 200, port });
  if (fixture) result.setup = await runFixtureSetup(fixture, { port });
  return result;
}

export async function quit({ timeoutSec = 60 } = {}) {
  const st = readState();
  const pids = gamePids();
  if (!pids.length) { restoreStaleRegistry(); restorePluginOverrides(); return { quit: false, reason: 'not running' }; }
  try { await call('quit', {}, { timeoutSec: 10, port: st?.port }); } catch (e) { log('quit command failed: ' + e.message); }
  const deadline = Date.now() + timeoutSec * 1000;
  while (Date.now() < deadline && gamePids().length) await sleep(500);
  if (gamePids().length) {
    log('Game did not exit; killing it.');
    for (const pid of ownPids()) spawnSync('taskkill', ['/PID', String(pid), '/F']);
    await sleep(1000);
  }
  // The detached watcher normally restores the registry and plugins; make sure it happened.
  await sleep(1500);
  restoreStaleRegistry();
  const pluginsRestored = restorePluginOverrides();
  return { quit: true, ...(pluginsRestored.length ? { pluginsRestored } : {}) };
}

// ------------------------------------------------------------------ rpc

export async function call(cmd, args = {}, { timeoutSec = 60, port } = {}) {
  port = port || readState()?.port || DEFAULT_PORT;
  const body = JSON.stringify({ cmd, args, timeoutSec });
  const ctl = new AbortController();
  const timer = setTimeout(() => ctl.abort(), (timeoutSec + 15) * 1000);
  // node:http, not fetch: fetch (undici) gives up on any response slower than 300 s, whatever the abort timer says,
  // and long scenarios answer only when they finish.
  let text;
  try {
    text = await new Promise((resolve, reject) => {
      const req = http.request({ host: '127.0.0.1', port, path: '/rpc', method: 'POST', signal: ctl.signal,
        headers: { 'Content-Type': 'application/json', 'Content-Length': Buffer.byteLength(body) } }, res => {
        const chunks = [];
        res.on('data', c => chunks.push(c));
        res.on('end', () => resolve(Buffer.concat(chunks).toString('utf8')));
        res.on('error', reject);
      });
      req.on('error', reject);
      req.end(body);
    });
  } catch (e) {
    throw new Error(`Harness not reachable on port ${port} (${e.code || e.cause?.code || e.message}). Is the game running with the harness?`);
  } finally { clearTimeout(timer); }
  const json = JSON.parse(text);
  if (!json.ok) throw new Error(`${cmd}: ${json.error}`);
  return json.result;
}

// ------------------------------------------------------------------ sandbox

/** Copies one of the user's real saves (read-only) into a sandbox slot. */
export function seedFromRealSlot({ from, to = from, backup = 0 }) {
  const srcName = backup ? `slot${from}_backup${backup}.save` : `slot${from}.save`;
  const src = path.join(REAL_SAVES, srcName);
  if (!fs.existsSync(src)) throw new Error('No real save at ' + src);
  fs.mkdirSync(SANDBOX, { recursive: true });
  fs.copyFileSync(src, path.join(SANDBOX, `slot${to}.save`));
  const copied = [`slot${to}.save`];
  // ModSaveBackups keeps per-slot mod data in a slotN/ folder.
  const modDir = path.join(REAL_SAVES, `slot${from}`);
  if (fs.existsSync(modDir)) {
    const dest = path.join(SANDBOX, `slot${to}`);
    fs.rmSync(dest, { recursive: true, force: true });
    fs.cpSync(modDir, dest, { recursive: true });
    copied.push(`slot${to}/`);
  }
  return { sandbox: SANDBOX, copied };
}

/**
 * Mirrors every real save slot (slotN.save, its menu thumbnail, its backups and its ModSaveBackups folder) into
 * the sandbox, so the start menu offers the same saves as a normal launch. Reads the real folder only.
 * A sandbox slot is replaced as a whole; sandbox-only slots are left alone.
 */
export function seedAllRealSlots() {
  fs.mkdirSync(SANDBOX, { recursive: true });
  const real = fs.readdirSync(REAL_SAVES);
  const slots = real.map(f => f.match(/^slot(\d+)\.save$/)).filter(Boolean).map(m => m[1]);
  for (const n of slots) {
    const mine = f => f === `slot${n}` || f === `slot${n}.save` || f === `slot${n}.save.png` || new RegExp(`^slot${n}_backup\\d+\\.save$`).test(f);
    for (const f of fs.readdirSync(SANDBOX).filter(mine)) fs.rmSync(path.join(SANDBOX, f), { recursive: true, force: true });
    for (const f of real.filter(mine)) fs.cpSync(path.join(REAL_SAVES, f), path.join(SANDBOX, f), { recursive: true });
  }
  return { sandbox: SANDBOX, slots: slots.map(Number).sort((a, b) => a - b) };
}

/**
 * Copies the real save slots (slotN.save, thumbnails and ModSaveBackups' slotN/ folders) into
 * .harness/real-save-backups/<timestamp>, keeping the newest `keep`. Taken before each play-persistent launch,
 * so a mod bug during a long playtest cannot cost more than one session of progress.
 */
export function backupRealSaves({ keep = 10 } = {}) {
  if (!fs.existsSync(REAL_SAVES)) return null;
  const root = path.join(HARNESS_ROOT, 'real-save-backups');
  const dest = path.join(root, new Date().toISOString().replace(/[:.]/g, '-').replace('T', '_').slice(0, 19));
  // The game's own rotating slotN_backupK.save copies are skipped: they would make each backup ~8x larger.
  const entries = fs.readdirSync(REAL_SAVES).filter(f => /^slot\d+/.test(f) && !/_backup\d+\.save$/.test(f));
  if (!entries.length) return null;
  fs.mkdirSync(dest, { recursive: true });
  for (const f of entries) fs.cpSync(path.join(REAL_SAVES, f), path.join(dest, f), { recursive: true });
  const old = fs.readdirSync(root).sort().reverse().slice(keep);
  for (const d of old) fs.rmSync(path.join(root, d), { recursive: true, force: true });
  return { backup: dest, entries: entries.length };
}

export function sandboxSlots() {
  if (!fs.existsSync(SANDBOX)) return [];
  return fs.readdirSync(SANDBOX).filter(f => /^slot\d+\.save$/.test(f));
}

// ------------------------------------------------------------------ fixtures
//
// Harness/Fixtures/<name>/fixture.json:
//   { "description": "...", "base": "<fixture>"?, "gameVersion", "modVersion", "capturedAt",
//     "setup": [ { "cmd": "crew", "args": { "action": "clear" } }, ... ] }
// Harness/Fixtures/<name>/save/slot.save + save/mod/*.save  (optional when "base" supplies the save)
//
// A fixture without its own save uses its base's save and runs the base's setup before its own.
// Setup steps are ordinary harness commands, so they replay against whatever the save loads into;
// prefer relative moves and named targets over absolute coordinates (the world origin shifts).

export const FIXTURES = path.join(REPO, 'Harness', 'Fixtures');

export function readFixture(name) {
  const file = path.join(FIXTURES, name, 'fixture.json');
  if (!fs.existsSync(file)) throw new Error(`No fixture '${name}' (${file})`);
  return JSON.parse(fs.readFileSync(file, 'utf8'));
}

function hasOwnSave(name) {
  return fs.existsSync(path.join(FIXTURES, name, 'save', 'slot.save'));
}

/** The fixture chain from the one that owns the save down to `name`. */
function fixtureChain(name, seen = new Set()) {
  if (seen.has(name)) throw new Error('Fixture base cycle at ' + name);
  seen.add(name);
  const f = readFixture(name);
  if (hasOwnSave(name)) return [name];
  if (!f.base) throw new Error(`Fixture '${name}' has no save/ and no base`);
  return [...fixtureChain(f.base, seen), name];
}

export function listFixtures() {
  if (!fs.existsSync(FIXTURES)) return [];
  return fs.readdirSync(FIXTURES).filter(n => fs.existsSync(path.join(FIXTURES, n, 'fixture.json'))).map(n => {
    const f = readFixture(n);
    return { name: n, description: f.description, base: f.base || null, ownSave: hasOwnSave(n),
      setupSteps: (f.setup || []).length, gameVersion: f.gameVersion || null, modVersion: f.modVersion || null };
  });
}

/** Copy a fixture's save (following its base chain) into sandbox slot N, replacing that slot entirely. */
export function installFixture(name, slot = 1) {
  const owner = fixtureChain(name)[0];
  const src = path.join(FIXTURES, owner, 'save');
  fs.mkdirSync(SANDBOX, { recursive: true });
  for (const f of fs.readdirSync(SANDBOX))
    if (new RegExp(`^slot${slot}(_backup\d+)?\.save$`).test(f)) fs.rmSync(path.join(SANDBOX, f));
  const modDest = path.join(SANDBOX, `slot${slot}`);
  fs.rmSync(modDest, { recursive: true, force: true });
  fs.copyFileSync(path.join(src, 'slot.save'), path.join(SANDBOX, `slot${slot}.save`));
  const modSrc = path.join(src, 'mod');
  if (fs.existsSync(modSrc)) fs.cpSync(modSrc, modDest, { recursive: true });
  return { fixture: name, saveFrom: owner, slot };
}

/** Run the setup steps of the chain (after the owner of the save) in order. */
export async function runFixtureSetup(name, { port } = {}) {
  const chain = fixtureChain(name);
  const results = [];
  for (const n of chain) {
    for (const [i, step] of (readFixture(n).setup || []).entries()) {
      try {
        const r = await call(step.cmd, step.args || {}, { timeoutSec: step.timeoutSec || 120, port });
        results.push({ fixture: n, step: i, cmd: step.cmd, ok: true, result: step.quiet ? undefined : r });
      } catch (e) {
        throw new Error(`Fixture '${n}' setup step ${i} (${step.cmd}) failed: ${e.message}`);
      }
    }
  }
  return results;
}

/**
 * Save the running game (unless save=false) and copy its sandbox slot into Harness/Fixtures/<name>.
 * Keeps an existing fixture.json's description/setup unless new ones are given. A captured fixture
 * owns its save, so its setup should only hold steps that must be re-applied after every load
 * (frozen wind, time freeze, timescale...), since saved state is already baked in.
 */
export async function captureFixture(name, { slot = null, save = true, description, setup, base } = {}) {
  let gameVersion = null, modVersion = null;
  if (gamePids().length) {
    const ping = await call('ping');
    gameVersion = ping.gameVersion; modVersion = ping.virtualCrewVersion;
    if (slot === null) slot = (await call('status')).currentSlot;
    if (save) await call('save', {}, { timeoutSec: 120 });
  } else if (save) throw new Error('Game is not running; pass save=false to capture the sandbox files as they are.');
  if (slot === null || slot === undefined) throw new Error('slot is required when the game is not running');

  const dir = path.join(FIXTURES, name);
  const prev = fs.existsSync(path.join(dir, 'fixture.json')) ? readFixture(name) : {};
  const saveDir = path.join(dir, 'save');
  fs.rmSync(saveDir, { recursive: true, force: true });
  fs.mkdirSync(path.join(saveDir, 'mod'), { recursive: true });
  fs.copyFileSync(path.join(SANDBOX, `slot${slot}.save`), path.join(saveDir, 'slot.save'));
  const modSrc = path.join(SANDBOX, `slot${slot}`);
  const copied = ['slot.save'];
  if (fs.existsSync(modSrc)) {
    for (const f of fs.readdirSync(modSrc)) {
      if (/_backup\d+\.save$/.test(f) || !f.endsWith('.save')) continue; // backups are noise
      fs.copyFileSync(path.join(modSrc, f), path.join(saveDir, 'mod', f));
      copied.push('mod/' + f);
    }
  }
  const meta = {
    description: description ?? prev.description ?? '',
    ...(base ?? prev.base ? { base: base ?? prev.base } : {}),
    gameVersion: gameVersion ?? prev.gameVersion ?? null,
    modVersion: modVersion ?? prev.modVersion ?? null,
    capturedAt: new Date().toISOString(),
    // A derived fixture's setup is baked into the new save; only keep setup the caller passes.
    setup: setup ?? (prev.base ? [] : prev.setup ?? []),
  };
  if (hasOwnSave(name)) delete meta.base; // owns its save now
  fs.writeFileSync(path.join(dir, 'fixture.json'), JSON.stringify(meta, null, 2) + '\n');
  return { fixture: name, dir, slot, copied };
}

// ------------------------------------------------------------------ scenarios (Phase 2)
//
// Scenarios are C# classes in Harness/Scenarios with a one-line attribute:
//   [Scenario("smoke.load_clean", "goldrock_dhow_crewed", Tags = "smoke", Fresh = false)]
// The runner reads those attributes from source to plan launches (the game can only load a save from the
// start menu, so every fixture load is a relaunch). Consecutive scenarios on the same fixture share one
// launch: between them the fixture's setup steps are replayed. Fresh = true forces a relaunch.

export const SCENARIO_SRC = path.join(REPO, 'Harness', 'Scenarios');

export function listScenarios() {
  if (!fs.existsSync(SCENARIO_SRC)) return [];
  const out = [];
  const re = /^\s*\[Scenario\("([^"]+)",\s*"([^"]+)"([^\]]*)\)\]/gm;
  for (const f of fs.readdirSync(SCENARIO_SRC).filter(f => f.endsWith('.cs'))) {
    const src = fs.readFileSync(path.join(SCENARIO_SRC, f), 'utf8');
    for (const m of src.matchAll(re)) {
      const rest = m[3] || '';
      const tags = (/Tags\s*=\s*"([^"]*)"/.exec(rest)?.[1] || '').split(',').map(s => s.trim()).filter(Boolean);
      const fresh = /Fresh\s*=\s*true/.test(rest);
      const dirties = /Dirties\s*=\s*true/.test(rest);
      const sample = /Sample\s*=\s*true/.test(rest);
      out.push({ name: m[1], fixture: m[2], tags, fresh, dirties, sample, file: f });
    }
  }
  return out;
}

// What a launch holds: the fixture, and whether the sample mod is loaded. Scenarios share a launch only when both match.
const launchKey = sc => sc.fixture + (sc.sample ? ' + sample' : '');

/**
 * tag: one tag or several ("quick,cargo" or an array): a scenario is chosen when it has any of them.
 * excludeTag: drop scenarios having any of these. Scenarios are grouped by fixture (one launch each); within a
 * fixture, Dirties scenarios run last because the game must be relaunched after each of them.
 */
export function selectScenarios({ names = [], tag = null, excludeTag = null } = {}) {
  const all = listScenarios();
  let chosen = all;
  if (names.length) {
    chosen = names.flatMap(n => {
      const hits = all.filter(s => s.name === n || (n.endsWith('*') && s.name.startsWith(n.slice(0, -1))));
      if (!hits.length) throw new Error(`No scenario '${n}'. Known: ${all.map(s => s.name).join(', ')}`);
      return hits;
    });
  }
  const tagList = t => (Array.isArray(t) ? t : String(t).split(',')).map(x => x.trim()).filter(Boolean);
  if (tag) { const want = tagList(tag); chosen = chosen.filter(s => s.tags.some(t => want.includes(t))); }
  if (excludeTag) { const drop = tagList(excludeTag); chosen = chosen.filter(s => !s.tags.some(t => drop.includes(t))); }
  chosen = [...new Map(chosen.map(s => [s.name, s])).values()];
  if (!chosen.length) throw new Error('No scenarios selected');
  // Group by fixture, keeping first-appearance order, so each fixture launches once; dirtying scenarios last.
  const order = [...new Set(chosen.map(launchKey))];
  return order.flatMap(key => {
    const group = chosen.filter(s => launchKey(s) === key);
    return [...group.filter(s => !s.dirties), ...group.filter(s => s.dirties)];
  });
}

/**
 * Run scenarios. Returns { summaryPath, passed, failed, results }. Never throws for a scenario failure;
 * a crashed or hung game is recorded as an error for that scenario and the game is restarted.
 */
export async function runScenarios({ names = [], tag = null, excludeTag = null, buildFirst = true, mod = true, keepOpen = false, port = DEFAULT_PORT, noWindows = false, label = null, plugins = null, pack = null } = {}) {
  const plan = selectScenarios({ names, tag, excludeTag });
  if (buildFirst) { if (gamePids().length) await quit({}); build({ mod, harness: true }); if (!pack) deploy({ mod, harness: true }); }
  const sampleDir = plan.some(sc => sc.sample) ? buildSample() : null;
  const suiteDir = path.join(RUNS, new Date().toISOString().replace(/[:.]/g, '-').replace('T', '_').slice(0, 19) + '-suite');
  fs.mkdirSync(suiteDir, { recursive: true });
  const results = [];
  let loaded = null; // launchKey of what is loaded in a live game
  let launchedFor = null;
  const started = Date.now();

  for (const sc of plan) {
    const t0 = Date.now();
    let result;
    try {
      if (loaded !== launchKey(sc) || sc.fresh || !gamePids().length) {
        log(`[run] launching fixture ${launchKey(sc)} for ${sc.name}`);
        const withSample = sc.sample ? { ...plugins, [SAMPLE_MOD]: sampleDir } : plugins;
        await launch({ fixture: sc.fixture, restart: true, buildFirst: false, port, noWindows, plugins: withSample, pack });
        loaded = launchKey(sc);
        launchedFor = sc.name;
      } else {
        log(`[run] reusing ${sc.fixture}; replaying its setup for ${sc.name}`);
        await runFixtureSetup(sc.fixture, { port });
      }
      log(`[run] ${sc.name} ...`);
      // Wait as long as the scenario allows itself (its TimeoutSec, from the game), plus a margin; 900 s if unknown.
      let waitSec = 900;
      try {
        const listed = await call('scenarios', {}, { timeoutSec: 30, port });
        const own = (Array.isArray(listed) ? listed : []).find(x => x && x.name === sc.name);
        if (own && Number(own.timeoutSec) > 0) waitSec = Math.max(waitSec, Number(own.timeoutSec) + 120);
      } catch { /* keep the default */ }
      result = await call('scenario', { name: sc.name }, { timeoutSec: waitSec, port });
    } catch (e) {
      result = { name: sc.name, fixture: sc.fixture, status: 'error', failure: e.message };
      loaded = null;
      try { await quit({}); } catch { /* killed below if needed */ }
    }
    if (sc.fresh || sc.dirties) loaded = null;
    result.wallSec = Math.round((Date.now() - t0) / 100) / 10;
    result.launched = launchedFor === sc.name;
    results.push(result);
    log(`[run] ${sc.name}: ${result.status.toUpperCase()}${result.failure ? ' - ' + String(result.failure).split('\n')[0] : ''}`);
  }
  if (!keepOpen && gamePids().length) await quit({});

  const summary = {
    label: label || (noWindows ? 'no windows' : null),
    pack: pack || undefined,
    pluginOverrides: plugins && Object.keys(plugins).length ? plugins : undefined,
    launches: results.filter(r => r.launched).length,
    startedAt: new Date(started).toISOString(),
    wallSec: Math.round((Date.now() - started) / 1000),
    passed: results.filter(r => r.status === 'passed').length,
    failed: results.filter(r => r.status !== 'passed').length,
    known: results.flatMap(r => (r.known || []).filter(k => k.stillBroken).map(k => `${r.name}: ${k.issue}`)),
    fixedKnown: results.flatMap(r => (r.known || []).filter(k => !k.stillBroken).map(k => `${r.name}: ${k.issue}`)),
    results: results.map(r => ({
      name: r.name, fixture: r.fixture, status: r.status, failure: r.failure || null, durationSec: r.durationSec ?? null, wallSec: r.wallSec,
      failedChecks: (r.checks || []).filter(c => !c.ok).map(c => c.check), dir: r.dir || null, artifacts: r.artifacts || [],
    })),
  };
  const summaryPath = path.join(suiteDir, 'summary.json');
  fs.writeFileSync(summaryPath, JSON.stringify(summary, null, 2) + '\n');
  return { summaryPath, ...summary };
}

/**
 * api.absent (docs/CrewApi.md, Testing): the sample mod without Virtual Crew. Starts the game to its menu with Virtual
 * Crew left out, and checks from the log that the sample loads, says so once, and nothing of it fails. Not a C#
 * scenario, as the harness's own commands need Virtual Crew.
 */
export async function absent({ port = DEFAULT_PORT, settleSec = 10, plugins = null } = {}) {
  if (gamePids().length) throw new Error('Sailwind is running; quit it first.');
  build({ mod: true, harness: true });
  const sample = buildSample();
  deploy({ mod: true, harness: true });
  let runDir;
  try {
    ({ runDir } = await launch({ withoutMod: true, buildFirst: false, port, plugins: { ...plugins, [SAMPLE_MOD]: sample } }));
    await sleep(settleSec * 1000);
  } finally {
    // Nothing is loaded and it can't be asked to quit, so don't wait long for it to.
    if (gamePids().length) await quit({ timeoutSec: 3 });
  }
  const lines = fs.readFileSync(path.join(runDir, 'Player.log'), 'utf8').split(/\r?\n/);
  const has = re => lines.filter(l => re.test(l));
  // Other mods look types up by name in every DLL; HarmonyX warns of, and skips, the sample's classes whose base types
  // are Virtual Crew's. Expected of any mod with those in its one DLL, so counted rather than failed.
  const typeSearch = /HarmonyX\] AccessTools\.GetTypesFromAssembly: assembly CrewApiSample/;
  const failures = has(/(Error|Fatal|Warning)\s*:\s*Crew API Sample\]|CrewApiSample.*Exception|Exception.*CrewApiSample|Could not load.*Crew API Sample/)
    .filter(l => !typeSearch.test(l));
  const checks = [
    ['Virtual Crew is not loaded', has(/Loading \[VirtualCrew \d/).length === 0],
    ['the sample is loaded', has(/Loading \[Crew API Sample /).length === 1],
    ['it says once that Virtual Crew is not installed', has(/Crew API Sample\].*isn't installed/).length === 1],
    ['none of it fails', failures.length === 0],
    ['Virtual Crew is back in the plugins folder', fs.existsSync(path.join(PLUGINS, 'SailwindVirtualCrew', 'SailwindVirtualCrew.dll'))],
    ['the sample is not left in the plugins folder', !fs.existsSync(path.join(PLUGINS, SAMPLE_MOD))],
  ].map(([check, ok]) => ({ check, ok }));
  return { ok: checks.every(c => c.ok), runDir, checks, typeSearchWarnings: has(typeSearch).length, failures,
    log: has(/Crew API Sample/) };
}

/**
 * Test tiers (docs/ValidationTooling.md, "Test tiers"):
 *   check       unit tests + the `quick` scenarios (one fixture, one launch, a few minutes) + any area tags given.
 *               Run after each change or migration step.
 *   checkpoint  unit tests + every scenario with windows + every scenario without windows + perf.
 *               Reserved for major checkpoints (end of a release phase, risky restructuring).
 * Both stop early when the unit tests fail, and return { ok, unit, runs: [summary...] }.
 */
export async function check({ tags = [], port = DEFAULT_PORT } = {}) {
  const unit = unitTests({ mod: true });
  if (!unit.ok) return { ok: false, unit, runs: [] };
  const run = await runScenarios({ tag: ['quick', ...tags], excludeTag: ['needs-fixture', 'perf'], port, label: 'check' });
  return { ok: run.failed === 0, unit, runs: [run] };
}

/** The launches a run would make, without starting the game: [{fixture, scenarios:[...]}]. */
export function planLaunches({ names = [], tag = null, excludeTag = null } = {}) {
  const launches = [];
  let current = null;
  for (const sc of selectScenarios({ names, tag, excludeTag })) {
    if (!current || current.fixture !== launchKey(sc) || sc.fresh || current.closed) {
      current = { fixture: launchKey(sc), scenarios: [] };
      launches.push(current);
    }
    current.scenarios.push(sc.name + (sc.dirties ? ' (dirties)' : sc.fresh ? ' (fresh)' : ''));
    if (sc.fresh || sc.dirties) current.closed = true;
  }
  return launches.map(({ fixture, scenarios }) => ({ fixture, scenarios }));
}

export const CHECKPOINT_RUNS = [
  { label: 'all, windows', excludeTag: ['needs-fixture', 'perf'] },
  { label: 'all, no windows', excludeTag: ['needs-fixture', 'perf'], noWindows: true },
  { label: 'perf', tag: 'perf' },
];

export async function checkpoint({ port = DEFAULT_PORT } = {}) {
  const unit = unitTests({ mod: true });
  if (!unit.ok) return { ok: false, unit, runs: [] };
  const exclude = ['needs-fixture', 'perf'];
  const runs = [];
  runs.push(await runScenarios({ excludeTag: exclude, port, label: 'all, windows' }));
  // Logic must not depend on windows: the same scenarios with the mod creating none.
  runs.push(await runScenarios({ excludeTag: exclude, buildFirst: false, noWindows: true, port, label: 'all, no windows' }));
  runs.push(await runScenarios({ tag: 'perf', buildFirst: false, port, label: 'perf' }));
  return { ok: runs.every(r => r.failed === 0), unit, runs };
}

export function formatTier(t) {
  const u = t.unit;
  const lines = [`unit tests: ${u.passed} passed, ${u.failed} failed${u.ok ? '' : ' (stopped: fix these first)'}`];
  for (const r of t.runs) lines.push(formatSummary(r));
  const total = t.runs.reduce((n, r) => n + r.wallSec, 0);
  lines.push(`${t.ok ? 'OK' : 'FAILED'} in ${Math.round(total / 6) / 10} min`);
  return lines.join('\n');
}

/** One line per scenario, for terminals and MCP text. */
export function formatSummary(s) {
  const lines = [`${s.label ? '[' + s.label + '] ' : ''}${s.passed} passed, ${s.failed} failed in ${s.wallSec}s, ${s.launches ?? '?'} launch(es)  (${s.summaryPath})`];
  for (const r of s.results) {
    lines.push(`  ${r.status === 'passed' ? 'PASS' : r.status.toUpperCase().padEnd(4)}  ${r.name}  [${r.fixture}] ${r.durationSec ?? '-'}s`);
    if (r.failure) lines.push(`        ${String(r.failure).split('\n')[0]}`);
    for (const c of r.failedChecks) lines.push(`        x ${c}`);
  }
  for (const k of s.known) lines.push(`  known: ${k}`);
  for (const k of s.fixedKnown) lines.push(`  known issue no longer reproduces: ${k}`);
  return lines.join('\n');
}

// ------------------------------------------------------------------ unit tests (no game)

/**
 * Build the mod into the stage folder (the tests reference it there) and run the NUnit tests in Tests/.
 * Never touches the game. Returns { ok, passed, failed, skipped, total, output }.
 */
export function unitTests({ mod = true, filter = null } = {}) {
  if (mod) build({ mod: true, harness: false });
  const args = ['test', path.join(REPO, 'Tests', 'SailwindVirtualCrew.Tests.csproj'), '-nologo', '-v:minimal'];
  if (filter) args.push('--filter', filter);
  const r = spawnSync('dotnet', args, { encoding: 'utf8', maxBuffer: 64 * 1024 * 1024 });
  const output = (r.stdout || '') + (r.stderr || '');
  const m = /(Passed|Failed)!\s*-\s*Failed:\s*(\d+),\s*Passed:\s*(\d+),\s*Skipped:\s*(\d+),\s*Total:\s*(\d+)/.exec(output);
  const result = m
    ? { ok: r.status === 0, failed: +m[2], passed: +m[3], skipped: +m[4], total: +m[5] }
    : { ok: r.status === 0, failed: null, passed: null, skipped: null, total: null };
  const interesting = output.split(/\r?\n/).filter(l => /Failed |error |Error Message|Expected|But was|at SailwindVirtualCrew|Passed!|Failed!/.test(l));
  return { ...result, output: interesting.slice(0, 120).join('\n') || output.slice(-4000) };
}
