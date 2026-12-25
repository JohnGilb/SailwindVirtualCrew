// Mod packs: a bug reporter's mods, rebuilt from their Virtual Crew report, in a BepInEx folder of their own.
// See docs/ValidationTooling.md, "Mod packs". Used by lib.mjs (launch) and vc-harness.mjs / mcp-server.mjs.
//
//   .harness/mod-library/<guid>/<tag>/   downloaded releases, unpacked as plugin folders (files/, patchers/, meta.json)
//   .harness/mod-library/local/          anything put here by hand (a DLL or folder a reporter sent); found by GUID
//   .harness/packs/<name>/pack.json      what the report listed and where each mod comes from
//   .harness/packs/<name>/BepInEx/       the folder the game loads; its plugins are laid out afresh for every launch
//
// The way releases are picked and unpacked follows Sailwind Mod Synchronizer (github.com/foxyv/SailwindModSynchronizer,
// MIT License), whose catalog says which repository a mod GUID belongs to. Only repositories in that catalog are
// ever downloaded from: a report is someone else's file and must not choose what runs here.

import { spawn, spawnSync } from 'node:child_process';
import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import zlib from 'node:zlib';
import { GAME_DIR, HARNESS_ROOT, PLUGINS, REPO, SANDBOX } from './lib.mjs';

// Functions, not constants: lib.mjs imports this module too, so its values are not there yet while this one loads.
const library = () => path.join(HARNESS_ROOT, 'mod-library');
const localLibrary = () => path.join(library(), 'local');
const packsRoot = () => path.join(HARNESS_ROOT, 'packs');
const catalogFile = () => process.env.SAILWIND_MODLIST || path.resolve(REPO, '..', 'SailwindModSynchronizer', 'catalog', 'ModList.json');

const CREW_GUID = 'com.zorkinian.virtualcrew';
// Black Box is deployed with Virtual Crew.
const OWN_GUIDS = new Set([CREW_GUID, 'com.zorkinian.virtualcrew.harness', 'com.johngilb.blackbox']);
const log = (...a) => process.stderr.write(a.join(' ') + '\n');
const same = (a, b) => a.toLowerCase() === b.toLowerCase();
const isDir = p => fs.existsSync(p) && fs.statSync(p).isDirectory();

/** A name that is safe as one folder name. */
function safeName(name) {
  const s = String(name).replace(/[^\w.+-]+/g, '_').replace(/^\.+|\.+$/g, '');
  if (!s) throw new Error(`"${name}" cannot be used as a folder name`);
  return s;
}

// ------------------------------------------------------------------ versions

/** "v1.20.0" -> [1, 20]: the first run of numbers, without trailing zeros. Null when there is none. */
export function versionCore(text) {
  const m = /\d+(?:\.\d+)*/.exec(text || '');
  if (!m) return null;
  const parts = m[0].split('.').map(Number);
  while (parts.length > 1 && parts[parts.length - 1] === 0) parts.pop();
  return parts;
}

function compareCores(a, b) {
  for (let i = 0; i < Math.max(a.length, b.length); i++) {
    const d = (a[i] || 0) - (b[i] || 0);
    if (d) return Math.sign(d);
  }
  return 0;
}

export function sameVersion(a, b) {
  const x = versionCore(a), y = versionCore(b);
  return !!x && !!y && compareCores(x, y) === 0;
}

/**
 * The order to try a repository's tags in for a version: the tags naming it (plain before pre-release), then the
 * closest later ones (authors forget to raise the version a DLL declares), then the closest earlier ones, then tags
 * without a number.
 */
export function rankTags(tags, version) {
  const want = versionCore(version);
  const equal = [], later = [], earlier = [], unnumbered = [];
  for (const tag of tags) {
    const core = versionCore(tag);
    if (!core || !want) { unnumbered.push(tag); continue; }
    const c = compareCores(core, want);
    (c === 0 ? equal : c > 0 ? later : earlier).push(tag);
  }
  const byCore = (a, b) => compareCores(versionCore(a), versionCore(b));
  const pre = t => /(alpha|beta|pre|rc|dev)/i.test(t) ? 1 : 0;
  equal.sort((a, b) => pre(a) - pre(b));
  later.sort(byCore);
  earlier.sort((a, b) => byCore(b, a));
  return { equal, near: [...later.slice(0, 2), ...earlier.slice(0, 1), ...unnumbered.slice(0, 2)] };
}

// ------------------------------------------------------------------ what a DLL declares

/**
 * The BepInEx plugins a DLL declares, read from the bytes of its [BepInPlugin(guid, name, version)] attributes:
 * 01 00, then each string with a length byte before it, then 00 00. Nothing in the DLL is run or loaded.
 */
export function readPlugins(dll) {
  const b = fs.readFileSync(dll);
  const found = [];
  for (let i = b.indexOf(1); i !== -1 && i < b.length - 8; i = b.indexOf(1, i + 1)) {
    if (b[i + 1] !== 0) continue;
    let at = i + 2;
    const strings = [];
    while (strings.length < 3) {
      const len = b[at];
      if (!len || len > 127 || at + 1 + len > b.length) break;
      const s = b.toString('utf8', at + 1, at + 1 + len);
      if (/[\x00-\x1f\ufffd]/.test(s)) break;
      strings.push(s);
      at += 1 + len;
    }
    if (strings.length !== 3 || b[at] !== 0 || b[at + 1] !== 0) continue;
    const [guid, name, version] = strings;
    if (/^[\w.+-]+$/.test(guid) && /^\d+(\.\d+){1,3}$/.test(version)) found.push({ guid, name, version });
  }
  return found;
}

function dllsUnder(dir) {
  return fs.readdirSync(dir, { withFileTypes: true, recursive: true })
    .filter(e => e.isFile() && /\.dll$/i.test(e.name)).map(e => path.join(e.parentPath, e.name));
}

/** Every plugin declared by the DLLs under a folder: [{guid, name, version, dll, entry}], entry being its top-level item. */
function scanPlugins(dir) {
  if (!isDir(dir)) return [];
  return dllsUnder(dir).flatMap(dll => readPlugins(dll).map(p => ({ ...p, dll, entry: path.relative(dir, dll).split(path.sep)[0] })));
}

// ------------------------------------------------------------------ report

function tarExe() {
  // Windows' own bsdtar reads .zip, .7z and .rar; Git's GNU tar, which may come first on PATH, does not.
  const own = path.join(process.env.SystemRoot || 'C:\\Windows', 'System32', 'tar.exe');
  return fs.existsSync(own) ? own : 'tar';
}

/** Unpacks an archive into a new, empty folder. bsdtar refuses paths that lead out of it. */
function unpack(archive, dest) {
  fs.rmSync(dest, { recursive: true, force: true });
  fs.mkdirSync(dest, { recursive: true });
  const r = spawnSync(tarExe(), ['-xf', path.resolve(archive), '-C', dest], { encoding: 'utf8' });
  if (r.status !== 0) throw new Error(`could not unpack ${path.basename(archive)}: ${(r.stderr || '').trim().slice(0, 300)}`);
}

/** The plugin list and versions out of a report's summary.txt. */
export function parseSummary(text) {
  const lines = text.replace(/^\ufeff/, '').split(/\r?\n/);
  const field = key => lines.find(l => l.startsWith(key + ': '))?.slice(key.length + 2).trim() || null;
  const start = lines.indexOf('plugins:');
  const plugins = [];
  for (let i = start + 1; start >= 0 && i < lines.length && lines[i].trim(); i++) {
    const m = /^\s+(.*) (\S+) \(([^()]+)\)\s*$/.exec(lines[i]);
    if (m) plugins.push({ name: m[1].trim(), version: m[2], guid: m[3] });
  }
  return { mod: field('mod')?.split(',')[0] || null, game: field('game')?.split(',')[0] || null, note: field('note'), plugins };
}

/**
 * Where a file of Virtual Crew's is in an unpacked report, or null. Black Box's reports (SailwindReport-*.zip) have them
 * under mods/<guid>/, those Virtual Crew wrote itself up to 0.4.1 (VirtualCrewReport-*.zip) at the top. A report on an
 * earlier session has that session's in session/.
 */
export function crewFile(dir, name) {
  return [`mods/${CREW_GUID}/${name}`, name, `session/mods/${CREW_GUID}/${name}`, `session/${name}`]
    .map(f => path.join(dir, f)).find(f => fs.existsSync(f)) || null;
}

/** Unzips the blueprints of a Black Box report beside their .json.gz, for whoever reads them. */
function unzipBlueprints(dir) {
  for (const e of fs.readdirSync(dir, { withFileTypes: true, recursive: true })) {
    if (!e.isFile() || !/\.json\.gz$/i.test(e.name)) continue;
    const file = path.join(e.parentPath, e.name);
    fs.writeFileSync(file.slice(0, -3), zlib.gunzipSync(fs.readFileSync(file), { maxOutputLength: 64 * 1024 * 1024 }));
    fs.rmSync(file);
  }
}

/** Reads an unpacked report, of either layout. One on an earlier session has that session's plugins in session/. */
function readReport(dir) {
  const summary = path.join(dir, 'summary.txt');
  if (!fs.existsSync(summary)) throw new Error('not a problem report: it holds no summary.txt');
  const r = parseSummary(fs.readFileSync(summary, 'utf8'));
  const session = path.join(dir, 'session', 'session.json');
  if (fs.existsSync(session)) {
    const s = JSON.parse(fs.readFileSync(session, 'utf8').replace(/^\ufeff/, ''));
    if (s.plugins?.length) {
      r.plugins = s.plugins.map(p => ({ guid: p.guid, name: p.name, version: p.ver }));
      r.mod = s.mod || r.mod;
      r.game = s.game || r.game;
      r.earlierSession = true;
    }
  }
  const earlier = path.join(dir, 'session', 'summary.txt');
  if (fs.existsSync(earlier)) {
    const s = parseSummary(fs.readFileSync(earlier, 'utf8'));
    if (s.plugins.length) Object.assign(r, { plugins: s.plugins, game: s.game || r.game, earlierSession: true });
  }
  // Black Box's summary has no line of its own for Virtual Crew.
  r.mod ||= r.plugins.find(p => same(p.guid, CREW_GUID))?.version || null;
  if (!r.plugins.length) throw new Error('the report lists no plugins');
  return r;
}

// ------------------------------------------------------------------ catalog and downloads

function loadCatalog() {
  const file = catalogFile();
  if (!fs.existsSync(file))
    throw new Error(`Mod catalog not found at ${file}. Clone https://github.com/foxyv/SailwindModSynchronizer beside this repository, or set SAILWIND_MODLIST.`);
  const map = new Map();
  for (const e of JSON.parse(fs.readFileSync(file, 'utf8'))) {
    const m = /^https:\/\/github\.com\/([\w.-]+)\/([\w.-]+?)(?:\.git)?\/?$/.exec(e.repo || '');
    if (m) map.set(e.guid.toLowerCase(), { guid: e.guid, repo: `${m[1]}/${m[2]}`, folders: e.plugin_folders || [] });
  }
  return map;
}

const tagCache = new Map();

/** A repository's tags. git, not GitHub's API, which allows only 60 calls an hour without a token. */
function repoTags(repo) {
  if (!tagCache.has(repo)) tagCache.set(repo, new Promise((resolve, reject) => {
    const child = spawn('git', ['ls-remote', '--tags', '--refs', `https://github.com/${repo}`],
      { windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'], timeout: 60000, env: { ...process.env, GIT_TERMINAL_PROMPT: '0' } });
    let out = '', err = '';
    child.stdout.on('data', d => { out += d; });
    child.stderr.on('data', d => { err += d; });
    child.on('error', reject);
    child.on('close', code => code === 0
      ? resolve(out.split('\n').map(l => l.split('refs/tags/')[1]?.trim()).filter(Boolean))
      : reject(new Error(`cannot list the tags of ${repo}: ${err.trim().split('\n').pop()}`)));
  }));
  return tagCache.get(repo);
}

async function httpGet(url, timeoutMs) {
  for (let attempt = 1; ; attempt++) {
    try {
      const r = await fetch(url, { signal: AbortSignal.timeout(timeoutMs), headers: { 'user-agent': 'mod-pack-builder' } });
      if (r.status === 404) return null;
      if (!r.ok) throw new Error(`HTTP ${r.status}`);
      return Buffer.from(await r.arrayBuffer());
    } catch (e) {
      if (attempt >= 3) throw new Error(`${url}: ${e.message}`);
      await new Promise(done => setTimeout(done, 1500 * attempt));
    }
  }
}

/** The files a release offers, best guess first (scores as in the Synchronizer's pick_release_asset). */
async function releaseAssets(entry, tag) {
  const html = await httpGet(`https://github.com/${entry.repo}/releases/expanded_assets/${encodeURIComponent(tag)}`, 30000);
  if (!html) return [];
  const prefix = `/${entry.repo}/releases/download/`.toLowerCase();
  const compact = s => s.toLowerCase().replace(/[^a-z0-9]+/g, '');
  const hints = [entry.guid.split('.').pop(), entry.repo.split('/')[1], ...entry.folders].map(compact).filter(Boolean);
  const names = new Map();
  for (const m of html.toString('utf8').matchAll(/href="([^"]+)"/g)) {
    const href = m[1].replace(/&amp;/g, '&');
    if (!href.toLowerCase().startsWith(prefix) || !/\.(zip|dll|7z|rar)$/i.test(href)) continue;
    names.set(href, decodeURIComponent(href.split('/').pop()));
  }
  const score = name => (/\.zip$/i.test(name) ? 20 : /\.(7z|rar)$/i.test(name) ? 15 : 0)
    + hints.filter(h => compact(name).includes(h)).length * 10
    - (/source/i.test(name) ? 40 : 0) - (/il2cpp|bepinex6|be6/i.test(name) ? 30 : 0);
  return [...names].map(([href, name]) => ({ url: 'https://github.com' + href, name })).sort((a, b) => score(b.name) - score(a.name));
}

/**
 * A release of a mod, from the library or downloaded into it: { dir, tag, plugins }, or null when that tag has no
 * release holding the mod.
 */
async function fetchRelease(entry, tag) {
  const dir = path.join(library(), safeName(entry.guid), safeName(tag));
  const metaFile = path.join(dir, 'meta.json');
  if (fs.existsSync(metaFile)) {
    const meta = JSON.parse(fs.readFileSync(metaFile, 'utf8'));
    if (meta.repo === entry.repo) return { ...meta, dir };
  }
  for (const asset of (await releaseAssets(entry, tag)).slice(0, 3)) {
    const bytes = await httpGet(asset.url, 300000);
    if (!bytes) continue;
    // Unpacked beside its final place and moved there only when complete, so a failure leaves nothing half done.
    const work = `${dir}.part-${process.pid}`;
    fs.rmSync(work, { recursive: true, force: true });
    fs.mkdirSync(work, { recursive: true });
    try {
      const file = path.join(work, safeName(asset.name));
      fs.writeFileSync(file, bytes);
      layOut(file, work, entry.folders);
      const plugins = scanPlugins(path.join(work, 'files')).map(({ guid, name, version, entry: folder }) => ({ guid, name, version, folder }));
      if (!plugins.some(p => same(p.guid, entry.guid))) continue;
      const meta = { guid: entry.guid, repo: entry.repo, tag, asset: asset.name, url: asset.url, bytes: bytes.length,
        sha256: crypto.createHash('sha256').update(bytes).digest('hex'), fetchedAt: new Date().toISOString(), plugins };
      fs.writeFileSync(path.join(work, 'meta.json'), JSON.stringify(meta, null, 2) + '\n');
      fs.rmSync(file);
      fs.rmSync(dir, { recursive: true, force: true });
      fs.renameSync(work, dir);
      log(`  downloaded ${entry.repo} ${tag}: ${asset.name} (${Math.ceil(bytes.length / 1024)} KB)`);
      return { ...meta, dir };
    } catch (e) {
      log(`  ${entry.repo} ${tag}: ${asset.name}: ${e.message}`);
    } finally { fs.rmSync(work, { recursive: true, force: true }); }
  }
  return null;
}

// ------------------------------------------------------------------ unpacking (after the Synchronizer's extract.py)

const JUNK = /^(__macosx|\.ds_store|thumbs\.db|\..*)$/i;
const GENERIC = /^(plugins?|mods?)$/i;
const children = dir => fs.readdirSync(dir, { withFileTypes: true }).filter(e => !JUNK.test(e.name));
const hasDll = dir => dllsUnder(dir).length > 0;

/** Turns a release file into <work>/files/<plugin folder>/... and, if it ships patchers, <work>/patchers/. */
function layOut(file, work, expected) {
  const dest = path.join(work, 'files');
  fs.mkdirSync(dest, { recursive: true });
  if (/\.dll$/i.test(file)) {
    const folder = path.join(dest, expected.length === 1 ? safeName(expected[0]) : path.basename(file).slice(0, -4));
    fs.mkdirSync(folder);
    fs.copyFileSync(file, path.join(folder, path.basename(file)));
    return;
  }
  const raw = path.join(work, 'raw');
  unpack(file, raw);

  // Go down through folders that hold nothing but one folder, up to the one that holds the DLLs.
  let root = raw;
  for (;;) {
    const c = children(root);
    if (c.length !== 1 || !c[0].isDirectory()) break;
    const inner = path.join(root, c[0].name);
    if (children(inner).some(e => e.isFile() && /\.dll$/i.test(e.name))) break;
    root = inner;
  }
  // A zip laid out like the game folder: only its BepInEx/plugins and BepInEx/patchers count.
  const folders = [root, ...fs.readdirSync(root, { withFileTypes: true, recursive: true }).filter(e => e.isDirectory()).map(e => path.join(e.parentPath, e.name))];
  const plugins = folders.find(f => /^plugins$/i.test(path.basename(f)) && /^bepinex$/i.test(path.basename(path.dirname(f))));
  if (plugins) {
    const patchers = path.join(path.dirname(plugins), 'patchers');
    if (isDir(patchers) && hasDll(patchers)) fs.cpSync(patchers, path.join(work, 'patchers'), { recursive: true });
    root = plugins;
  }

  const items = children(root);
  const dlls = items.filter(e => e.isFile() && /\.dll$/i.test(e.name)).map(e => e.name);
  const withDlls = items.filter(e => e.isDirectory() && hasDll(path.join(root, e.name)));
  if (dlls.length) {
    // Loose DLLs: a folder for them and the assets beside them; folders with DLLs of their own stay separate.
    const declaring = dlls.find(d => readPlugins(path.join(root, d)).length) || dlls[0];
    const target = path.join(dest, expected.length === 1 ? safeName(expected[0]) : declaring.slice(0, -4));
    fs.mkdirSync(target, { recursive: true });
    for (const e of items) {
      const separate = withDlls.includes(e);
      fs.cpSync(path.join(root, e.name), path.join(separate ? dest : target, e.name), { recursive: true });
    }
  } else if (withDlls.length) {
    for (const e of withDlls) {
      const name = GENERIC.test(e.name) && withDlls.length === 1 && expected.length === 1 ? safeName(expected[0]) : e.name;
      fs.cpSync(path.join(root, e.name), path.join(dest, name), { recursive: true });
    }
  } else throw new Error('no DLLs in it');
  fs.rmSync(raw, { recursive: true, force: true });
}

// ------------------------------------------------------------------ building a pack

/** Plugins on this machine by GUID: the hand-filled local library, or the game's own plugins folder. */
function localPlugins(root, from) {
  return scanPlugins(root).map(p => ({ ...p, from, root }));
}

/** Copies one local plugin's folder, or a loose DLL with the files named after it, into the library's snapshot. */
function snapshotLocal(p, packDir) {
  const src = path.join(p.root, p.entry);
  const out = path.join(packDir, 'local', safeName(p.guid), 'files');
  if (isDir(src)) fs.cpSync(src, path.join(out, p.entry), { recursive: true });
  else {
    const stem = p.entry.replace(/\.dll$/i, '');
    const folder = path.join(out, stem);
    fs.mkdirSync(folder, { recursive: true });
    for (const f of fs.readdirSync(p.root, { withFileTypes: true }))
      if (f.isFile() && f.name.toLowerCase().startsWith(stem.toLowerCase() + '.')) fs.copyFileSync(path.join(p.root, f.name), path.join(folder, f.name));
  }
  return path.dirname(out);
}

/** Finds the release for one reported mod: the exact version if any release declares it, else the closest seen. */
async function resolveRelease(entry, version) {
  const { equal, near } = rankTags(await repoTags(entry.repo), version);
  let best = null;
  for (const tag of [...equal, ...near]) {
    const release = await fetchRelease(entry, tag);
    if (!release) continue;
    // A release can hold an old copy of the DLL beside the current one; BepInEx loads the newest.
    const have = release.plugins.filter(p => same(p.guid, entry.guid)).map(p => p.version)
      .sort((a, b) => compareCores(versionCore(b), versionCore(a)))[0];
    if (sameVersion(have, version)) return { release, have, exact: true };
    // A tag naming the version is the best stand-in even when its DLL declares another.
    best ||= { release, have, exact: false };
  }
  return best;
}

async function eachLimited(items, limit, fn) {
  let next = 0;
  await Promise.all(Array.from({ length: Math.min(limit, items.length) }, async () => {
    while (next < items.length) await fn(items[next++]);
  }));
}

/**
 * Builds a pack from a report .zip. Each mod is taken from the first of: the local library (exact version), a GitHub
 * release (exact), the game's own plugins (exact), another mod's release that bundles it, the closest release, any
 * other local version. exactOnly leaves out mods that could only be had in another version.
 */
export async function createPack(reportZip, { name = null, exactOnly = false } = {}) {
  if (!fs.existsSync(reportZip)) throw new Error(`Report not found: ${reportZip}`);
  const stamp = /(\d{8}-\d{6})/.exec(path.basename(reportZip))?.[1];
  name = safeName(name || (stamp ? `report-${stamp}` : path.basename(reportZip).replace(/\.zip$/i, '')));
  const dir = path.join(packsRoot(), name);
  if (fs.existsSync(dir) && !fs.existsSync(path.join(dir, 'report')) && fs.readdirSync(dir).length)
    throw new Error(`${dir} exists and is not a pack`);
  fs.rmSync(dir, { recursive: true, force: true });
  unpack(reportZip, path.join(dir, 'report'));
  unzipBlueprints(path.join(dir, 'report'));
  const report = readReport(path.join(dir, 'report'));
  const catalog = loadCatalog();
  const wanted = report.plugins.filter(p => !OWN_GUIDS.has(p.guid.toLowerCase()));
  log(`${path.basename(reportZip)}: ${wanted.length} mods besides Virtual Crew ${report.mod || '(not installed)'}, game ${report.game}`);

  fs.mkdirSync(localLibrary(), { recursive: true });
  const byHand = localPlugins(localLibrary(), 'local library');
  const installed = localPlugins(PLUGINS, 'installed');
  const exactIn = (list, m) => list.find(p => same(p.guid, m.guid) && sameVersion(p.version, m.version));

  const releases = new Map();
  await eachLimited(wanted, 6, async m => {
    const entry = catalog.get(m.guid.toLowerCase());
    if (!entry || exactIn(byHand, m)) return;
    try { releases.set(m, await resolveRelease(entry, m.version)); }
    catch (e) { log(`  ${m.name}: ${e.message}`); }
  });

  const mods = [];
  const fromLocal = (m, p, status) => ({ ...m, status, have: p.version, source: p.from, dir: path.relative(dir, snapshotLocal(p, dir)) });
  for (const m of wanted) {
    const r = releases.get(m);
    const hand = exactIn(byHand, m), here = exactIn(installed, m);
    const fromRelease = status => ({ ...m, status, have: r.have, source: `${r.release.repo} ${r.release.tag}`, dir: path.relative(dir, r.release.dir) });
    if (hand) mods.push(fromLocal(m, hand, 'exact'));
    else if (r?.exact) mods.push(fromRelease('exact'));
    else if (here) mods.push(fromLocal(m, here, 'exact'));
    else {
      const host = [...releases].find(([o, x]) => o !== m && x?.exact && x.release.plugins.some(p => same(p.guid, m.guid) && sameVersion(p.version, m.version)));
      const other = [...byHand, ...installed].find(p => same(p.guid, m.guid));
      if (host) mods.push({ ...m, status: 'exact', have: m.version, source: `comes with ${host[0].name}`, host: host[0].guid });
      else if (r && !exactOnly) mods.push(fromRelease('other version'));
      else if (other && !exactOnly) mods.push(fromLocal(m, other, 'other version'));
      else mods.push({ ...m, status: 'missing', why: catalog.has(m.guid.toLowerCase()) ? 'no release of this version' : 'not in the catalog' });
    }
  }
  const pack = { name, report: path.resolve(reportZip), createdAt: new Date().toISOString(), game: report.game, mod: report.mod,
    note: report.note, earlierSession: report.earlierSession, mods };
  fs.writeFileSync(path.join(dir, 'pack.json'), JSON.stringify(pack, null, 2) + '\n');
  return pack;
}

export function readPack(name) {
  const file = path.join(packsRoot(), safeName(name), 'pack.json');
  if (!fs.existsSync(file)) throw new Error(`No pack '${name}'. Known: ${listPacks().map(p => p.name).join(', ') || 'none'}`);
  return JSON.parse(fs.readFileSync(file, 'utf8'));
}

export function listPacks() {
  if (!isDir(packsRoot())) return [];
  return fs.readdirSync(packsRoot()).filter(n => fs.existsSync(path.join(packsRoot(), n, 'pack.json'))).map(n => {
    const p = readPack(n);
    const count = s => p.mods.filter(m => m.status === s).length;
    return { name: n, game: p.game, mod: p.mod, exact: count('exact'), otherVersion: count('other version'), missing: count('missing'), note: p.note };
  });
}

/** A pack as text: how close it is to the reporter's game, naming every mod that is not the same. */
export function formatPack(p) {
  const of = s => p.mods.filter(m => m.status === s);
  const lines = [`pack ${p.name}: ${of('exact').length} of ${p.mods.length} mods at the reported version, ${of('other version').length} at another, ${of('missing').length} missing`,
    `  reported with Virtual Crew ${p.mod || '(not installed)'}, game ${p.game}${p.note ? `: "${p.note}"` : ''}`];
  for (const m of of('other version')) lines.push(`  other version  ${m.name} ${m.version} -> ${m.have}  (${m.source})`);
  for (const m of of('missing')) lines.push(`  missing        ${m.name} ${m.version}  ${m.guid}  (${m.why})`);
  if (of('missing').length) lines.push(`  To add a missing mod, put its DLL or folder in ${localLibrary()} and build the pack again.`);
  return lines.join('\n');
}

// ------------------------------------------------------------------ launching with a pack

/**
 * Lays out the pack's BepInEx folder for a launch: BepInEx itself from the game folder, the plugins afresh, and
 * settings kept from the pack's last launch (at first the reporter's, of the mods whose settings the report
 * holds: Virtual Crew, and others that chose to). install(source, dest) puts in overrides: { "<folder in the pack, or GUID>": source | null }.
 * Returns { root, plugins, preloader }.
 */
export function preparePack(name, { overrides = null, install } = {}) {
  const pack = readPack(name);
  const dir = path.join(packsRoot(), pack.name);
  const root = path.join(dir, 'BepInEx');
  const plugins = path.join(root, 'plugins'), patchers = path.join(root, 'patchers'), config = path.join(root, 'config');
  for (const d of [plugins, patchers, path.join(root, 'core')]) fs.rmSync(d, { recursive: true, force: true });
  for (const d of [plugins, patchers, config]) fs.mkdirSync(d, { recursive: true });
  const game = path.join(GAME_DIR, 'BepInEx');
  fs.cpSync(path.join(game, 'core'), path.join(root, 'core'), { recursive: true });
  const seed = (src, file) => { if (fs.existsSync(src) && !fs.existsSync(path.join(config, file))) fs.copyFileSync(src, path.join(config, file)); };
  seed(path.join(game, 'config', 'BepInEx.cfg'), 'BepInEx.cfg');
  for (const from of ['config', 'session/config']) {
    const settings = path.join(dir, 'report', from);
    if (isDir(settings)) for (const f of fs.readdirSync(settings)) if (/\.cfg$/i.test(f)) seed(path.join(settings, f), f);
  }
  seed(path.join(dir, 'report', 'logs', `${CREW_GUID}.cfg`), `${CREW_GUID}.cfg`);

  const left = new Map(Object.entries(overrides || {}));
  const placed = new Map(); // folder name in lower case -> the mod it came with
  const present = pack.mods.filter(m => m.dir);
  const reported = new Map(pack.mods.map(m => [m.guid.toLowerCase(), m]));
  for (const m of present) {
    const source = path.resolve(dir, m.dir);
    const files = path.join(source, 'files');
    if (!isDir(files)) throw new Error(`${m.name} is gone from ${source}; build the pack again.`);
    const replaced = [...left.keys()].find(k => same(k, m.guid));
    if (replaced !== undefined) {
      const src = left.get(replaced);
      left.delete(replaced);
      if (src) install(src, path.join(plugins, safeName(m.guid)), false);
      continue;
    }
    const declared = scanPlugins(files);
    for (const e of fs.readdirSync(files)) {
      const inIt = declared.filter(p => p.entry === e);
      const own = inIt.some(p => same(p.guid, m.guid));
      // A folder bundled with the mod: leave it out when the reporter has none of its plugins, or has them from elsewhere.
      if (!own && inIt.length && !inIt.some(p => { const r = reported.get(p.guid.toLowerCase()); return r && (!r.dir || r.host === m.guid); })) continue;
      if (placed.has(e.toLowerCase())) log(`  ${m.name} and ${placed.get(e.toLowerCase())} share the plugin folder ${e}`);
      placed.set(e.toLowerCase(), m.name);
      fs.cpSync(path.join(files, e), path.join(plugins, e), { recursive: true });
    }
    if (isDir(path.join(source, 'patchers'))) fs.cpSync(path.join(source, 'patchers'), patchers, { recursive: true });
  }
  for (const [entry, src] of left) {
    if (/[\\/]/.test(entry) || /^\.*$/.test(entry)) throw new Error(`Plugin override "${entry}": give a folder of the pack or a GUID.`);
    if (/^SailwindVirtualCrew(\.Harness)?$/i.test(entry) || OWN_GUIDS.has(entry.toLowerCase())) throw new Error(`${entry} is built and deployed by the harness itself; it cannot be overridden.`);
    const dest = path.join(plugins, entry);
    if (!src && !fs.existsSync(dest)) throw new Error(`Plugin override "${entry}": the pack has no such folder or GUID.`);
    fs.rmSync(dest, { recursive: true, force: true });
    if (src) install(src, dest, /\.dll$/i.test(entry));
  }
  return { root, plugins, preloader: path.join(root, 'core', 'BepInEx.Preloader.dll') };
}

/** What BepInEx's log says it loaded, against what the report listed. */
export function comparePack(name, logText, gameVersion = null) {
  const pack = readPack(name);
  const loaded = [...logText.matchAll(/^\[Info\s*:\s*BepInEx\] Loading \[(.+) (\S+)\]\s*$/gm)].map(m => ({ name: m[1], version: m[2] }));
  const left = loaded.filter(p => !/^VirtualCrew$/.test(p.name) && !/harness/i.test(p.name));
  const result = { same: 0, otherVersion: [], notLoaded: [], extra: [] };
  for (const m of pack.mods) {
    const i = left.findIndex(p => p.name.trim() === m.name && sameVersion(p.version, m.version));
    const j = i >= 0 ? i : left.findIndex(p => p.name.trim() === m.name);
    if (j < 0) { result.notLoaded.push(`${m.name} ${m.version}`); continue; }
    const [p] = left.splice(j, 1);
    if (i >= 0) result.same++; else result.otherVersion.push(`${m.name} ${m.version} -> ${p.version}`);
  }
  result.extra = left.map(p => `${p.name} ${p.version}`);
  result.problems = [...new Set([...logText.matchAll(/^\[(?:Error|Warning)\s*:\s*BepInEx\] ((?:Could not load|Skipping) \[.*)$/gm)].map(m => m[1].trim()))];
  if (gameVersion && pack.game && gameVersion !== pack.game) result.game = `reported on ${pack.game}, this is ${gameVersion}`;
  return { reported: pack.mods.length, ...result };
}

// ------------------------------------------------------------------ the report's save

/**
 * A string as BinaryFormatter writes it, which is how ModSaveBackups stores the Virtual Crew save: stream header,
 * one string record (its length in 7-bit groups), end.
 */
export function binaryFormatterString(text) {
  const body = Buffer.from(text, 'utf8');
  const length = [];
  for (let n = body.length; ; n = Math.floor(n / 128)) {
    if (n < 128) { length.push(n); break; }
    length.push((n % 128) | 128);
  }
  return Buffer.concat([Buffer.from('0001000000ffffffff01000000000000000601000000', 'hex'), Buffer.from(length), body, Buffer.from([0x0b])]);
}

/**
 * Puts the report's game save and Virtual Crew save into a sandbox slot (default 1, the one fixtures use). Other mods'
 * own save files are not in a report, so those mods start as they would in a save they have not seen.
 */
export function installReportSave(name, slot = 1) {
  if (!Number.isInteger(slot) || slot < 0) throw new Error(`Bad save slot: ${slot}`);
  const pack = readPack(name);
  const report = path.join(packsRoot(), pack.name, 'report');
  // The last save of the reported session, or if it made none the one it was loaded from.
  let saves, save;
  for (const from of ['gamesave', 'gamesave/start', 'session/gamesave/start']) {
    saves = path.join(report, from);
    save = isDir(saves) ? fs.readdirSync(saves).find(f => /\.save$/i.test(f)) : null;
    if (save) break;
  }
  if (!save) throw new Error(`The report of pack ${pack.name} holds no game save.`);
  fs.mkdirSync(SANDBOX, { recursive: true });
  for (const f of fs.readdirSync(SANDBOX))
    if (new RegExp(`^slot${slot}(\\.save|_)`).test(f)) fs.rmSync(path.join(SANDBOX, f));
  const modDir = path.join(SANDBOX, `slot${slot}`);
  fs.rmSync(modDir, { recursive: true, force: true });
  fs.mkdirSync(modDir, { recursive: true });
  fs.copyFileSync(path.join(saves, save), path.join(SANDBOX, `slot${slot}.save`));

  // modsave.json is the save's members without the envelope the mod stores them in; version 1 of it held them flat.
  let crew = 'none in the report';
  const modsave = crewFile(report, 'modsave.json');
  if (modsave) {
    const data = JSON.parse(fs.readFileSync(modsave, 'utf8').replace(/^\ufeff/, ''));
    if (data.error) crew = `not usable: ${data.error}`;
    else {
      fs.writeFileSync(path.join(modDir, `${CREW_GUID}.save`), binaryFormatterString(JSON.stringify({ format: 'SailwindVirtualCrew', version: 1, data })));
      crew = 'restored';
    }
  }
  return { pack: pack.name, save, slot, crewSave: crew, ...(pack.earlierSession && !isDir(path.join(report, 'session', 'mods')) ? { warning: 'the save is from when the report was written, not from the session it is about' } : {}) };
}
