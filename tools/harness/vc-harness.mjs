#!/usr/bin/env node
// CLI for the Virtual Crew validation harness. See docs/ValidationTooling.md.
//
//   node tools/harness/vc-harness.mjs build [--no-mod]
//   node tools/harness/vc-harness.mjs deploy [--no-mod]
//   node tools/harness/vc-harness.mjs launch [--slot N | --fixture NAME [--slot N]] [--window minimized|bottom|offscreen|show] [--no-build] [--no-mod] [--restart] [--fps 40] [--unmute] [--visible]
//   node tools/harness/vc-harness.mjs play [--keep-sandbox] [--no-build] [--restart] [--no-gfx-jobs]   (Play-Sailwind.cmd: you play, start menu, real saves copied in)
//   node tools/harness/vc-harness.mjs play-persistent [--no-build] [--restart] [--no-gfx-jobs]   (Play-Sailwind-Persistent.cmd: as play, but saves go to the real save folder)
//   node tools/harness/vc-harness.mjs call <cmd> ['{"json":"args"}'] [--timeout 60]
//   node tools/harness/vc-harness.mjs status | ping | help
//   node tools/harness/vc-harness.mjs logs [--since N] [--contains text] [--level warning]
//   node tools/harness/vc-harness.mjs check [--tag cargo,sails]               (unit tests + quick scenarios + areas: every step)
//   node tools/harness/vc-harness.mjs checkpoint                              (everything, with and without windows, + perf)
//   node tools/harness/vc-harness.mjs reload [--settle 3]                     (rebuild the mod and hot-reload it into the running game)
//   node tools/harness/vc-harness.mjs reload --mod zorkfixes                  (rebuild ../ZorkFixes and hot-reload it)
//   node tools/harness/vc-harness.mjs reload --mod lanterntweaks              (rebuild ../LanternTweaks and hot-reload it)
//   node tools/harness/vc-harness.mjs reload --mod sailwindperformance        (rebuild ../SailwindPerformance and hot-reload it)
//   node tools/harness/vc-harness.mjs seed --from N [--to M] [--backup K]     (copy a real save into the sandbox)
//   node tools/harness/vc-harness.mjs fixture list
//   node tools/harness/vc-harness.mjs fixture install NAME [--slot 1]       (sandbox only; no launch)
//   node tools/harness/vc-harness.mjs fixture setup NAME                    (run setup steps in the running game)
//   node tools/harness/vc-harness.mjs fixture capture NAME [--slot N] [--no-save] [--description "..."] [--base NAME]
//   node tools/harness/vc-harness.mjs scenarios                              (list, from Harness/Scenarios)
//   node tools/harness/vc-harness.mjs run [NAME... | --tag smoke] [--no-build] [--no-mod] [--keep-open]
//       launch and run also take --plugin NAME=SOURCE (repeatable): another build of an installed plugin for this
//       launch (SOURCE a folder, .dll or .zip; nothing after = leaves the plugin out). The installed one goes back on exit.
//       The Mod Update Checker is switched off, as its window covers screenshots; launch --mod-updater keeps it on.
//   node tools/harness/vc-harness.mjs pack REPORT.zip [--name NAME] [--exact-only]   (a bug reporter's mods as a mod pack; downloads them)
//   node tools/harness/vc-harness.mjs pack [NAME]                                     (list the packs, or show one)
//       launch and run take --pack NAME: that pack's mods instead of the installed ones (--plugin then changes the pack's,
//       by folder or GUID). launch --pack NAME --report-save also loads the save from the report.
//   node tools/harness/vc-harness.mjs test [--filter NUnitFilter] [--no-mod]      (unit tests, no game)
//   node tools/harness/vc-harness.mjs quit

import * as h from './lib.mjs';
import * as packs from './packs.mjs';

function parseFlags(argv) {
  const flags = {}; const pos = [];
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i];
    if (a.startsWith('--')) {
      const key = a.slice(2);
      const next = argv[i + 1];
      let value = true;
      if (next !== undefined && !next.startsWith('--')) { value = next; i++; }
      if (key === 'plugin') (flags.plugin ||= []).push(value); else flags[key] = value;
    } else pos.push(a);
  }
  return { flags, pos };
}

/** --plugin NAME=SOURCE flags as launch's plugins option (NAME= alone leaves the plugin out). */
function pluginFlags(flags) {
  if (!flags.plugin) return null;
  const plugins = {};
  for (const f of flags.plugin) {
    const m = typeof f === 'string' && f.match(/^([^=]+)=(.*)$/);
    if (!m) throw new Error(`--plugin wants NAME=SOURCE, got ${f}`);
    plugins[m[1]] = m[2] || null;
  }
  return plugins;
}

/** Engine switches for a play session: graphics jobs (docs/Performance.md), which only the command line can turn on. */
const playArgs = flags => flags['no-gfx-jobs'] ? [] : ['-force-gfx-jobs', 'legacy'];

/** --pack NAME, or null. */
function packFlag(flags) {
  if (flags.pack === true) throw new Error('--pack wants the name of a pack (see: pack)');
  return flags.pack || null;
}

const print = v => process.stdout.write((typeof v === 'string' ? v : JSON.stringify(v, null, 2)) + '\n');

async function main() {
  const [command, ...rest] = process.argv.slice(2);
  const { flags, pos } = parseFlags(rest);
  const mod = !flags['no-mod'];
  switch (command) {
    case 'build': return print(h.build({ mod }));
    case 'deploy': return print(h.deploy({ mod }));
    case 'launch':
      return print(await h.launch({
        slot: flags.slot ?? null,
        fixture: typeof flags.fixture === 'string' ? flags.fixture : null,
        window: flags.window || 'minimized',
        buildFirst: !flags['no-build'],
        mod,
        restart: !!flags.restart,
        fps: flags.fps ? Number(flags.fps) : 40,
        mute: !flags.unmute,
        hidden: !flags.visible,
        noWindows: !!flags['no-windows'],
        port: flags.port ? Number(flags.port) : h.DEFAULT_PORT,
        plugins: pluginFlags(flags),
        pack: packFlag(flags),
        reportSave: !!flags['report-save'],
        modUpdater: !!flags['mod-updater'],
      }));
    case 'play': {
      // Double-click entry point (Play-Sailwind.cmd): copy the real saves into the sandbox, then launch a
      // normal-looking game at the start menu with the harness listening, so Claude can attach any time.
      const seeded = flags['keep-sandbox'] ? null : h.seedAllRealSlots();
      if (seeded) process.stderr.write(`Copied real save slots ${seeded.slots.join(', ')} into ${seeded.sandbox}\n`);
      return print(await h.launch({
        interactive: true,
        gameArgs: playArgs(flags),
        buildFirst: !flags['no-build'],
        mod,
        restart: !!flags.restart,
        port: flags.port ? Number(flags.port) : h.DEFAULT_PORT,
      }));
    }
    case 'play-persistent': {
      // Double-click entry point (Play-Sailwind-Persistent.cmd) for long playtests: as 'play', but the game reads
      // and writes the real save folder, so progress persists across sessions. Backs the real slots up first.
      const backup = h.backupRealSaves();
      if (backup) process.stderr.write(`Backed up ${backup.entries} real save entries to ${backup.backup}\n`);
      return print(await h.launch({
        interactive: true,
        gameArgs: playArgs(flags),
        realSaves: true,
        buildFirst: !flags['no-build'],
        mod,
        restart: !!flags.restart,
        port: flags.port ? Number(flags.port) : h.DEFAULT_PORT,
      }));
    }
    case 'reload':
      if (flags.mod && h.PEER_MODS[flags.mod]) {
        const built = h.buildPeerMod(flags.mod);
        return print(await h.call('reload', { mod: flags.mod, path: built, settleSec: Number(flags.settle || 0.5) }, { timeoutSec: Number(flags.timeout || 60) }));
      }
      if (flags.mod && flags.mod !== 'crew') throw new Error(`unknown --mod ${flags.mod} (crew, ${Object.keys(h.PEER_MODS).join(', ')})`);
      // Build the mod into the stage folder (the game has the deployed copy locked), then swap it in.
      h.build({ mod: true, harness: false });
      // The new generation reads the lines and voice samples afresh from the plugin folder.
      h.deployData();
      return print(await h.call('reload', { settleSec: Number(flags.settle || 3) }, { timeoutSec: Number(flags.timeout || 180) }));
    case 'call': {
      const [cmd, json] = pos;
      if (!cmd) throw new Error('usage: call <cmd> [json-args]');
      return print(await h.call(cmd, json ? JSON.parse(json) : {}, { timeoutSec: Number(flags.timeout || 60) }));
    }
    case 'status': case 'ping': case 'help':
      return print(await h.call(command, {}));
    case 'logs':
      return print(await h.call('logs', {
        since: Number(flags.since || 0), contains: flags.contains, minLevel: flags.level || 'debug', max: Number(flags.max || 200),
      }));
    case 'seed':
      if (flags.from === undefined) throw new Error('usage: seed --from N [--to M] [--backup K]');
      return print(h.seedFromRealSlot({ from: Number(flags.from), to: Number(flags.to ?? flags.from), backup: Number(flags.backup || 0) }));
    case 'fixture': {
      const [action, name] = pos;
      switch (action) {
        case 'list': return print(h.listFixtures());
        case 'install': return print(h.installFixture(name, Number(flags.slot || 1)));
        case 'setup': return print(await h.runFixtureSetup(name));
        case 'capture':
          if (!name) throw new Error('usage: fixture capture NAME');
          return print(await h.captureFixture(name, {
            slot: flags.slot !== undefined ? Number(flags.slot) : null, save: !flags['no-save'],
            description: typeof flags.description === 'string' ? flags.description : undefined,
            base: typeof flags.base === 'string' ? flags.base : undefined,
          }));
        default: throw new Error('usage: fixture list|install|setup|capture');
      }
    }
    case 'scenarios': return print(h.listScenarios());
    case 'run': {
      if (flags['dry-run']) return print(h.planLaunches({ names: pos, tag: typeof flags.tag === 'string' ? flags.tag : null, excludeTag: typeof flags['exclude-tag'] === 'string' ? flags['exclude-tag'] : null }));
      const s = await h.runScenarios({
        names: pos, tag: typeof flags.tag === 'string' ? flags.tag : null,
        excludeTag: typeof flags['exclude-tag'] === 'string' ? flags['exclude-tag'] : null,
        buildFirst: !flags['no-build'], mod, keepOpen: !!flags['keep-open'], noWindows: !!flags['no-windows'],
        plugins: pluginFlags(flags), pack: packFlag(flags),
      });
      print(h.formatSummary(s));
      process.exitCode = s.failed ? 1 : 0;
      return;
    }
    case 'pack': {
      const [what] = pos;
      if (!what) return print(packs.listPacks());
      if (!/\.zip$/i.test(what)) return print(packs.formatPack(packs.readPack(what)));
      return print(packs.formatPack(await packs.createPack(what, { name: typeof flags.name === 'string' ? flags.name : null, exactOnly: !!flags['exact-only'] })));
    }
    case 'absent': {
      // The Crew API's sample mod with Virtual Crew left out: one launch, to the start menu.
      const r = await h.absent({});
      print(r);
      process.exitCode = r.ok ? 0 : 1;
      return;
    }
    case 'check': {
      // Unit tests + quick scenarios (+ area tags): after every change or step.
      if (flags['dry-run']) return print(h.planLaunches({ tag: ['quick', ...(typeof flags.tag === 'string' ? flags.tag.split(',') : [])], excludeTag: ['needs-fixture', 'perf'] }));
      const t = await h.check({ tags: typeof flags.tag === 'string' ? flags.tag.split(',') : [] });
      print(h.formatTier(t));
      process.exitCode = t.ok ? 0 : 1;
      return;
    }
    case 'checkpoint': {
      // Everything, with and without windows, plus perf: major checkpoints only.
      if (flags['dry-run']) return print(h.CHECKPOINT_RUNS.map(r => ({ run: r.label, launches: h.planLaunches(r) })));
      const t = await h.checkpoint({});
      print(h.formatTier(t));
      process.exitCode = t.ok ? 0 : 1;
      return;
    }
    case 'test': {
      const t = h.unitTests({ mod, filter: typeof flags.filter === 'string' ? flags.filter : null });
      print(t.output);
      print(`unit tests: ${t.passed ?? '?'} passed, ${t.failed ?? '?'} failed, ${t.skipped ?? '?'} skipped`);
      process.exitCode = t.ok ? 0 : 1;
      return;
    }
    case 'quit': return print(await h.quit({}));
    case 'state': return print({ state: h.readState(), running: h.gamePids(), sandboxSlots: h.sandboxSlots() });
    default:
      print('commands: build, deploy, launch, reload, check, checkpoint, absent, call, status, ping, help, logs, seed, fixture, scenarios, run, pack, test, quit, state');
      process.exitCode = command ? 1 : 0;
  }
}

main().catch(e => { process.stderr.write('error: ' + e.message + '\n'); process.exitCode = 1; });
