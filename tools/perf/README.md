# Performance tools

Findings: [docs/Performance.md](../../docs/Performance.md). Everything runs on a mod-free copy of the game in `.harness/perf/retail` (product name `Sailperf`, so its saves and settings are separate), except `modded.mjs`, which runs the installed game through the harness on sandbox saves. All scripts refuse to start while Sailwind is running.

Build the probe: `dotnet build PerfProbe.csproj -c Release -v q`

| Script | Use |
|---|---|
| `perf.mjs` | `launch '{"variant":"retail","affinity":5591040,"args":["-force-gfx-jobs","legacy"]}'`, `load '{"slot":2}'`, `newgame '{"region":1}'`, `measure`, `shot`, `eval`, `quit` |
| `matrix.mjs` | all scenes for one launch setup: `node matrix.mjs best 8 '<launch json>' opt` |
| `survey.mjs`, `ab*.mjs` | single scenes with stage times; live on/off comparisons |
| `record.mjs`, `analyze.mjs` | engine captures from the development player, read by the Unity 2019.1.10 editor |
| `modded.mjs` | `node modded.mjs <label> <seconds> <mask or 0> [profile or probe] [-- engine switches]` |
| `build-vc.mjs`, `build-mod.sh` | build VirtualCrew or another mod into the modded test copies (`modretail`, `moddev`), never the real game |
| `ab-mods.mjs`, `opt-mod.mjs` | modded baseline; each SailwindPerformance switch on and off, with frozen before/after pictures |
| `perfmod-check.mjs` | outlines, cleaning and zoom with SailwindPerformance off and on |
| `newparts.mjs` | SailwindPerformance's one mesh per person, cheaper ropes and resting items: each alone, then together |
| `newparts-check.mjs` | the same three: merged people close up against their parts, rope shape, heeled cargo, waking, redressing and copying (`life` as second argument skips the cargo part) |
| `instancing.mjs` | how many things on screen are copies, which shaders can draw copies in one go, and what that saves (nothing) |
| `scripts.mjs`, `inside.mjs` | every script's share of a frame, the game's and the mods'; one script's time by method (name a few types: timing a whole assembly can crash or hang the game) |
| `script-ceilings.mjs`, `script-more.mjs` | what each costly script saves when switched off, no profiler; the second ends in a long stability run |
| `parts.mjs`, `items.mjs`, `people.mjs` | facts about people, ropes and items; the most each could save; what people still cost once merged |
| `mods.mjs`, `gui.mjs` | each mod's cost split into OnGUI, frame, physics and patches; cost of each window while open |
| `vc-systems.mjs`, `vc-town.mjs` | VirtualCrew's cost by system, and by method with the worst single calls |
| `gap.mjs`, `gap-who.mjs` | what stands between a scene and 144 FPS, each suspect alone and then cumulatively; whose body parts and ropes are drawn |
| `same-results.mjs` | the old and new PhysicsTuning on the same sails |
| `old-new-scenarios.sh` | harness scenarios in the modded copy with the old, then the new VirtualCrew |
| `loadprof/` | launch and save loading: `run.mjs <label> [deep] [islands]` (`islands`: the steps of the three island mods, and how far each island is) in the copy `.harness/perf/loadprof`, `report.mjs` for the breakdown, `recompress.mjs` turns that copy's LZMA bundles into LZ4 |
| `limits.mjs`, `tiny.mjs`, `who.mjs`, `left.mjs`, `lamps.mjs`, `particles.mjs`, `rise.mjs` | one-question tests: what switching something off saves |

`.harness/perf` holds the 4.7 GB game copy and can be deleted; the `Sailperf` save folder and registry key go with it.
