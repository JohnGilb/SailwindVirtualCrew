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

`.harness/perf` holds the 4.7 GB game copy and can be deleted; the `Sailperf` save folder and registry key go with it.
