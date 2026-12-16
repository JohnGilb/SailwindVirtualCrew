var sb = new System.Text.StringBuilder();
sb.AppendLine("cameras: " + string.Join(", ", Camera.allCameras.Select(c => c.name + "(" + c.pixelWidth + "x" + c.pixelHeight + " rt=" + (c.targetTexture ? c.targetTexture.name : "-") + ")").ToArray()));
var lights = Object.FindObjectsOfType<Light>().Where(l => l.isActiveAndEnabled).ToArray();
var rends = Object.FindObjectsOfType<Renderer>();
sb.AppendLine("lights " + lights.Length + " shadowed " + lights.Count(l => l.shadows != LightShadows.None) + "; renderers " + rends.Length + " visible " + rends.Count(r => r.isVisible) + "; rigidbodies " + Object.FindObjectsOfType<Rigidbody>().Length + "; behaviours " + Object.FindObjectsOfType<MonoBehaviour>().Length);
sb.AppendLine("fixedDt " + Time.fixedDeltaTime + " maxDt " + Time.maximumDeltaTime + " timeScale " + Time.timeScale + " solver " + Physics.defaultSolverIterations + "/" + Physics.defaultSolverVelocityIterations + " shadows " + QualitySettings.shadowDistance + " x" + QualitySettings.shadowCascades + " pixelLights " + QualitySettings.pixelLightCount);
var all = Object.FindObjectsOfType<MonoBehaviour>().Where(b => b.enabled && !b.GetType().FullName.Contains("Harness")).ToArray();
var gui = all.Where(b => b.GetType().GetMethod("OnGUI", AccessTools.all) != null).ToArray();
sb.AppendLine("OnGUI: " + string.Join(", ", gui.GroupBy(b => b.GetType().Assembly.GetName().Name).Select(g => g.Key + "=" + g.Count()).ToArray()));
var shadowed = lights.Where(l => l.type != LightType.Directional).ToArray(); var extraCams = Camera.allCameras.Where(c => c != Camera.main).ToArray();
// each: switch off, measure, switch back
var tests = new List<KeyValuePair<string, Action<bool>>> {
  new KeyValuePair<string, Action<bool>>("OnGUI scripts", on => { foreach (var b in gui) if (b) b.enabled = on; }),
  new KeyValuePair<string, Action<bool>>("lamps", on => { foreach (var l in shadowed) if (l) l.enabled = on; }),
};
foreach (var c in extraCams) { var cam = c; tests.Add(new KeyValuePair<string, Action<bool>>("camera " + c.name, on => cam.enabled = on)); }
foreach (var g in all.GroupBy(b => b.GetType().Assembly.GetName().Name).Where(g => !g.Key.StartsWith("Assembly-CSharp") && !g.Key.StartsWith("Unity") && g.Key != "Crest" && !g.Key.StartsWith("BepInEx") && "SailwindVirtualCrew KiteMod EconomyOverhaul BreathingLateens BetterStorm BetterLanternsAndLights TerraIncognita SailwindPlayerModel ConfigurationManager".Split(' ').Contains(g.Key))) { var l = g.ToArray(); tests.Add(new KeyValuePair<string, Action<bool>>("scripts of " + g.Key + " (" + l.Length + ")", on => { foreach (var b in l) if (b) b.enabled = on; })); }
Func<object, double> f = o => Convert.ToDouble(((Dictionary<string, object>)o)["meanMs"]);
foreach (var t in tests)
{
  double off = 0, on = 0; string err = "";
  for (int i = 0; i < 2; i++)
  {
    yield return P.Seconds(0.5f); yield return P.Measure(2f); on += f(P.Result) / 2;
    try { t.Value(false); } catch (Exception e) { err = e.Message; }
    yield return P.Seconds(0.5f); yield return P.Measure(2f); off += f(P.Result) / 2;
    try { t.Value(true); } catch (Exception e) { err = e.Message; }
  }
  sb.AppendLine(t.Key.PadRight(44) + " on " + on.ToString("0.00") + " off " + off.ToString("0.00") + " costs " + (on - off).ToString("0.00") + " ms " + err);
}
H.Result = sb.ToString();
