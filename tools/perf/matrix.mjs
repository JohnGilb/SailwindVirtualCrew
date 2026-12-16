// Stock launch against the best launch, with and without the code changes, over several places and hours.
// node matrix.mjs <label> <seconds> '<launch json>' [opt|-] [load|newgame]
import { call, launch, quit } from './perf.mjs';
import { SCENES, row } from './survey.mjs';
const [, , label, secs, cfg, opt, only] = process.argv; const seconds = Number(secs);
const setOpt = on => `Opt.All(${on}); Opt.Rope = Opt.Weather = false; yield return P.Seconds(1f);`;
async function measure(name) {
  if (opt === 'opt') { await call('eval', { code: setOpt(false) }); console.log(row(`${label} ${name} launch only`, await call('measure', { seconds }))); await call('eval', { code: setOpt(true) }); }
  console.log(row(`${label} ${name}${opt === 'opt' ? ' +code' : ''}`, await call('measure', { seconds })));
  await call('shot', { name: label + '_' + name });
}
const at = hour => `P.FreezeWorld(45f, 5f, ${hour}f); yield return P.Seconds(5f);`;
const games = [['load', { slot: 2 }, ['sea', 'storm', 'goldrock_day', 'goldrock_night']], ['newgame', { region: 1 }, ['emerald_day', 'emerald_night']], ['newgame', { region: 2 }, ['aestrin_day', 'aestrin_night']]];
for (const [cmd, args, scenes] of games.filter(g => !only || g[0] === only)) {
  console.log((await launch(JSON.parse(cfg))).out);
  try {
    await call(cmd, args, 300);
    for (const s of scenes) {
      const code = SCENES[s] ?? (s === 'storm' ? 'var w = Weather.instance; w.ChangeWeather(w.currentRegion.stormWeather); P.Set(w, "lerp", w.currentTargetLerp); yield return P.Seconds(15f); P.Result = w.currentRegion.name;' : at(s.endsWith('night') ? 22 : 10));
      await call('eval', { code }, 300);
      await measure(s);
    }
  } catch (e) { console.log('FAILED', e.message.slice(0, 300)); }
  await quit();
}
