// What each mod's window costs while it is open, and where that time goes. node gui.mjs [scene]
import { call } from './perf.mjs'; import { ab } from './ab.mjs'; import { inScenes, TUNED } from './ab-mods.mjs';
const s = process.argv[2] || 'sea';
const flag = (type, field) => v => `var T = HarmonyLib.AccessTools.TypeByName("${type}") ?? HarmonyLib.AccessTools.AllTypes().First(t => t.Name == "${type}"); var f = HarmonyLib.AccessTools.Field(T, "${field}"); if (f == null) throw new Exception("no field; has " + string.Join(", ", T.GetFields(HarmonyLib.AccessTools.all).Select(x => x.FieldType.Name + " " + x.Name).ToArray())); if (f.IsStatic) f.SetValue(null, ${v}); else { foreach (var o in Resources.FindObjectsOfTypeAll(T)) f.SetValue(o, ${v}); }`;
const prop = (type, p) => v => `var T = HarmonyLib.AccessTools.AllTypes().First(t => t.FullName == "${type}"); foreach (var o in Resources.FindObjectsOfTypeAll(T)) HarmonyLib.AccessTools.Property(T, "${p}").SetValue(o, ${v}, null);`;
const windows = [
  ['CargoController', 'CargoController', flag('CargoControllerUI', 'm_visible')],
  ['Breathing Lateens tuning', 'BreathingLateens', flag('TuningWindow', '_visible')],
  ['Mod updater', 'SailwindModUpdater', flag('SailwindModUpdater.Plugin', '_show')],
  ['Configuration Manager', 'ConfigurationManager', prop('ConfigurationManager.ConfigurationManager', 'DisplayingWindow')],
];
await inScenes({ variant: 'modretail', ...TUNED }, [s], async () => {
  console.log('== ' + s);
  for (const [name, asm, set] of windows.filter(w => !process.argv[3] || w[1] === process.argv[3])) {
    try {
      await ab(name + ' window open', set(true), set(false), { rounds: 2, seconds: 4 });
      await call('eval', { code: set(false) }); const a = await call('measure', { seconds: 4 }); await call('eval', { code: set(true) }); const b = await call('measure', { seconds: 4 });
      console.log(`   garbage ${a.allocKBPerFrame} -> ${b.allocKBPerFrame} KB a frame`); await call('shot', { name: 'gui_' + asm, ui: true });
      console.log((await call('eval', { code: `yield return AsmProf.Run("${asm}", 5f, 16);` }, 200)).split('\n').slice(0, 14).join('\n'));
      await call('eval', { code: set(false) });
    } catch (e) { console.log(name, 'FAILED', e.message.slice(0, 900)); }
  }
  console.log(await call('eval', { code: 'var T = HarmonyLib.AccessTools.AllTypes().First(t => t.Name == "LateenTrimState"); var w = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 100; i++) Object.FindObjectsOfType(T); P.Result = "one FindObjectsOfType<LateenTrimState>: " + (w.Elapsed.TotalMilliseconds / 100).ToString("0.000") + " ms";' }));
});
