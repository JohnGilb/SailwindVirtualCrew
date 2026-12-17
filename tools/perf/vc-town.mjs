// Where VirtualCrew's remaining town time goes: node vc-town.mjs [types] [scene]
import { call } from './perf.mjs'; import { inScenes, TUNED } from './ab-mods.mjs';
const [, , types = 'Citizen,CrewNavigation,RuntimeActor,ProxyLogic,PlayerModelCrewBody,PortRecruits,ShoreLeaveSpots,CrewNameTags,LookoutReport,LookoutVis,LocatorUtils,VirtualCrewManager', scene = 'goldrock_day'] = process.argv;
await inScenes({ variant: 'modretail', ...TUNED }, [scene], async () => {
  console.log(await call('eval', { code: `yield return AsmProf.Run("SailwindVirtualCrew", 10f, 40, "${types}");` }, 400));
  console.log(await call('eval', { code: 'var T = AccessTools.TypeByName("SailwindVirtualCrew.Citizens"); var d = (IDictionary)AccessTools.Method(T, "Describe").Invoke(null, null); var sb = new StringBuilder(); foreach (DictionaryEntry k in d) sb.AppendLine(k.Key + ": " + (k.Value is IEnumerable<string> ? string.Join("\\n   ", ((IEnumerable<string>)k.Value).ToArray()) : k.Value)); P.Result = sb.ToString();' }).catch(e => e.message.slice(0, 400)));
});
