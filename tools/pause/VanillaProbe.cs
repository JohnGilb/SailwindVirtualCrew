// Reproduces the launch after a pause in a new game with no mods loaded. Started by vanilla.mjs; see docs/PauseJumps.md.
using System; using System.Collections; using System.IO; using System.Linq; using System.Reflection; using System.Text;
using BepInEx; using HarmonyLib; using UnityEngine;

[BepInPlugin("vc.vanillaprobe", "Vanilla Pause Probe", "1.0.0")]
public class VanillaProbe : BaseUnityPlugin
{
    const BindingFlags All = (BindingFlags)62;
    static string _out; static StartMenu _menu; static bool _arm, _rec; static int _step; static float _y0, _err, _vmax; static string _interp;
    static Rigidbody _rb; static Transform _b;

    void Awake()
    {
        string[] a = Environment.GetCommandLineArgs(); int i = Array.IndexOf(a, "-vanillaProbeOut");
        if (i < 0) return;                       // does nothing in a normal launch
        _out = a[i + 1];
        var h = new Harmony("vc.vanillaprobe");
        // No save may be written, whatever the sandbox does.
        h.Patch(AccessTools.Method(typeof(SaveLoadManager), "SaveGame"), new HarmonyMethod(typeof(VanillaProbe), nameof(Block)));
        h.Patch(AccessTools.Method(typeof(SaveSlots), "PushBackups"), new HarmonyMethod(typeof(VanillaProbe), nameof(Block)));
        h.Patch(AccessTools.Method(typeof(StartMenu), "LateUpdate"), postfix: new HarmonyMethod(typeof(VanillaProbe), nameof(MenuLate)));
        var g = new GameObject("VanillaProbe"); DontDestroyOnLoad(g); g.hideFlags = HideFlags.HideAndDontSave;
        var r = g.AddComponent<Runner>(); r.StartCoroutine(r.Guard()); r.StartCoroutine(r.Post());
    }
    static bool Block() => false;
    // Resumes at the point in the frame where the game itself does on Esc.
    static void MenuLate() { if (!_arm) return; _arm = false; _step = 0; _rec = true; Menu("SettingsToGame"); }
    static void Menu(string m) => AccessTools.Method(typeof(StartMenu), m).Invoke(_menu, null);
    static void Log(string s) => File.AppendAllText(_out, s + "\n");

    class Runner : MonoBehaviour
    {
        public IEnumerator Post()
        {
            var w = new WaitForFixedUpdate();
            while (true) { yield return w; if (!_rec || !_rb) continue;
                if (++_step == 1) { _err = _rb.position.y - _y0; _interp = _rb.interpolation == RigidbodyInterpolation.None ? "off" : "on"; }
                _vmax = Mathf.Max(_vmax, Mathf.Abs(_rb.velocity.y)); }
        }
        static IEnumerator W(float s) { float t = Time.realtimeSinceStartup; while (Time.realtimeSinceStartup - t < s) yield return null; }
        public IEnumerator Guard()
        {
            var stack = new System.Collections.Generic.Stack<IEnumerator>(); stack.Push(Run());
            while (stack.Count > 0) { object cur;
                try { if (!stack.Peek().MoveNext()) { stack.Pop(); continue; } cur = stack.Peek().Current; }
                catch (Exception e) { Log("FAILED " + e); break; }
                if (cur is IEnumerator n) stack.Push(n); else yield return cur; }
            Log("END"); Application.Quit();
        }
        // While paused at an attitude that drifts: what moves the body? Setters and the ship's scripts called many times,
        // then real frames with parts of the ship switched off.
        IEnumerator Find()
        {
            Application.targetFrameRate = -1; QualitySettings.vSyncCount = 0; var rnd = new System.Random(3); Vector3 s0; Quaternion q0; float m, dr; Vector3 c;
            while (true)
            {
                _rb.angularVelocity = new Vector3((float)rnd.NextDouble() * 0.4f - 0.2f, 0.3f, (float)rnd.NextDouble() * 0.4f - 0.2f);
                yield return W(0.6f); Menu("GameToSettings"); yield return W(0.1f);
                s0 = _rb.position; q0 = _rb.rotation; m = _rb.mass; c = _rb.centerOfMass; dr = _rb.drag;
                for (int k = 0; k < 5000; k++) { _rb.mass = m; _rb.centerOfMass = c; }
                float pr = (_rb.position - s0).magnitude; _rb.position = s0; _rb.rotation = q0;
                if (pr > 2f) { Log($"attitude drifts {pr:F2} m in 5000 writes"); break; }
                Menu("SettingsToGame");
            }
            void Back() { _rb.position = s0; _rb.rotation = q0; }
            void Try(string n, int times, Action a) { Back(); try { for (int k = 0; k < times; k++) a(); } catch (Exception e) { Log(n + " threw " + (e.InnerException ?? e).Message); }
                float d = (_rb.position - s0).magnitude; if (times == 5000 || d > 0.0005f) Log($"  {n} x{times}: {d:F4} m"); Back(); }
            var col = _b.GetComponent<CapsuleCollider>();
            Try("mass", 5000, () => _rb.mass = m); Try("centerOfMass", 5000, () => _rb.centerOfMass = c); Try("drag", 5000, () => _rb.drag = dr);
            Try("capsule enabled", 5000, () => col.enabled = true); Try("interpolation", 5000, () => _rb.interpolation = RigidbodyInterpolation.None);
            Try("rotation", 5000, () => _rb.rotation = _rb.rotation); Try("SyncTransforms", 5000, Physics.SyncTransforms);
            var scripts = _b.GetComponentsInChildren<MonoBehaviour>().Where(x => x && x.isActiveAndEnabled).ToArray();
            IEnumerator Frames(string n) { Back(); yield return null; Vector3 a = _rb.position; for (int k = 0; k < 120; k++) yield return null; float d = (_rb.position - a).magnitude; if (d > 0f || n.StartsWith("every") || n.StartsWith("all")) Log($"  120 real frames, {n}: {d:F5} m"); }
            yield return Frames("everything on");
            var root = _b.GetComponents<MonoBehaviour>().Where(x => x.enabled).ToArray(); foreach (var x in root) x.enabled = false;
            yield return Frames("scripts on the ship's root off"); foreach (var x in root) x.enabled = true;
            foreach (var x in scripts) if (x) x.enabled = false;
            yield return Frames("all scripts on the ship off"); foreach (var x in scripts) if (x) x.enabled = true;
foreach (var x in scripts) if (x) x.enabled = false;
            foreach (var g in scripts.Where(x => x).GroupBy(x => x.GetType()))
            {
                foreach (var x in g) x.enabled = true;
                yield return Frames($"only {g.Key.Name} on ({g.Count()}: {string.Join(", ", g.Take(4).Select(x => x.name))})");
                foreach (var x in g) x.enabled = false;
            }
            Log($"{scripts.GroupBy(x => x.GetType()).Count()} types tried; those not listed moved her 0");
        }
        // ZorkFixes: what each fix has patched, by its Harmony id.
        const string Zork = "com.johngilb.zorkfixes";
        static string Patched() => string.Join("; ", Harmony.GetAllPatchedMethods().SelectMany(m => Harmony.GetPatchInfo(m).Owners.Where(o => o.StartsWith(Zork)).Select(o => new { o = o.Substring(Zork.Length).TrimStart('.'), n = m.DeclaringType.Name + "." + m.Name }))
            .GroupBy(x => x.o).OrderBy(g => g.Key).Select(g => g.Key + ": " + string.Join(", ", g.Select(x => x.n).OrderBy(x => x))));
        static BepInEx.Configuration.ConfigEntry<bool> Switch(string n) => (BepInEx.Configuration.ConfigEntry<bool>)BepInEx.Bootstrap.Chainloader.PluginInfos[Zork].Instance.Config["Fixes", n];
        IEnumerator Offsets(string label)
        {
            int bad = 0, n = 6; Application.targetFrameRate = 40; QualitySettings.vSyncCount = 0;
            for (int i = 0; i < n; i++)
            {
                yield return W(0.8f); var p0 = _b.position; _y0 = p0.y; Menu("GameToSettings"); yield return W(0.15f);
                _rb.position += Vector3.up * (i % 2 == 0 ? -3f : 3f);
                yield return W(0.05f + 0.007f * i); _vmax = 0; _arm = true; yield return W(0.5f); _rec = false; if (Mathf.Abs(_err) > 1f) bad++;
                _rb.position = p0; _rb.velocity = Vector3.zero; _rb.angularVelocity = Vector3.zero;
            }
            Log($"3 m offset by hand, PauseLaunch {label}: launched {bad} of {n}");
        }
        void Switches()
        {
            // Kept out of the settings file.
            BepInEx.Bootstrap.Chainloader.PluginInfos[Zork].Instance.Config.SaveOnConfigSet = false;
            var names = new[] { "FailedSaves", "CargoHighlights", "RoughSeasInPort", "SleepFlooding", "PauseLaunch" };
            Log("at start, " + string.Join(", ", names.Select(n => n + "=" + Switch(n).Value)) + "\n  " + Patched());
            foreach (var n in names) Switch(n).Value = true;
            string all = Patched(); Log("all turned on\n  " + all);
            foreach (var n in names)
            {
                Switch(n).Value = false; string off = Patched(); Switch(n).Value = true;
                string want = string.Join("; ", all.Split(new[] { "; " }, StringSplitOptions.None).Where(x => !x.StartsWith(n + ":")));
                Log($"{n} off: {(off == want && off != all ? "only its patches gone" : "WRONG: " + off)}; on again: {(Patched() == all ? "all back" : "WRONG: " + Patched())}");
            }
        }
        IEnumerator Run()
        {
            while (!(_menu = FindObjectOfType<StartMenu>())) yield return null;
            yield return W(12f);
            Log("game " + Application.version + "; plugins: " + string.Join(", ", BepInEx.Bootstrap.Chainloader.PluginInfos.Values.Select(p => p.Metadata.Name)));
            foreach (var m in Harmony.GetAllPatchedMethods().Where(m => new[] { "BoatMass", "BoatPhysicsSwitcher", "BoatHorizon", "RigidbodySafetyMonitor", "BoatKeel", "ShiftingRigidbody", "BoatProbes", "Rigidbody", "StartMenu", "Physics" }.Contains(m.DeclaringType?.Name)))
                Log("patched " + m.DeclaringType.Name + "." + m.Name + " by " + string.Join(",", Harmony.GetPatchInfo(m).Owners));
            bool switches = Environment.GetCommandLineArgs().Contains("-vanillaProbeSwitches"); if (switches) Switches();
            if (Environment.GetCommandLineArgs().Contains("-vanillaProbeAttach"))
            {
                while (!File.Exists(_out + ".go")) yield return null;
                if (!GameState.playing || !GameState.lastBoat) throw new Exception("no ship to test");
                _b = GameState.lastBoat; yield return W(3f);
            }
            else
            {
                SaveSlots.currentSlot = 5;
                Menu("StartNewGame");
                float t0 = Time.realtimeSinceStartup;
                while (!(GameState.playing && !GameState.justStarted)) { if (Time.realtimeSinceStartup - t0 > 120) throw new Exception("new game did not start"); yield return null; }
                yield return W(8f);
                var boats = (PurchasableBoat[])AccessTools.Field(typeof(StartMenu), "startingBoats").GetValue(_menu);
                _b = boats[0].transform;
            }
            _rb = _b.GetComponent<Rigidbody>();
            Log("lastBoat " + (GameState.lastBoat ? GameState.lastBoat.name : "none (set by the probe, as boarding does)"));
            if (!GameState.lastBoat) GameState.lastBoat = _b;
            yield return W(2f);
            Log($"boat {_b.name}, mass {_rb.mass:F0}, centre of mass {_rb.centerOfMass:F3}, kinematic {_rb.isKinematic}, at {_b.position:F1}; monitors enabled {Resources.FindObjectsOfTypeAll<RigidbodySafetyMonitor>().Count(x => x.enabled)} of {Resources.FindObjectsOfTypeAll<RigidbodySafetyMonitor>().Length}");
            if (_rb.isKinematic) throw new Exception("the boat is kinematic");

            if (switches) { yield return Offsets("on"); Switch("PauseLaunch").Value = false; yield return Offsets("off"); Switch("PauseLaunch").Value = true; yield return Offsets("on again"); yield break; }
            if (Environment.GetCommandLineArgs().Contains("-vanillaProbeFind")) { yield return Find(); yield break; }

            int on = 0, onBad = 0, off = 0, offBad = 0; Application.targetFrameRate = 40; QualitySettings.vSyncCount = 0;
            for (int i = 0; i < 14; i++)
            {
                yield return W(0.8f); var p0 = _b.position; _y0 = p0.y; Menu("GameToSettings"); yield return W(0.15f);
                _rb.position += Vector3.up * (i % 2 == 0 ? -3f : 3f);
                yield return W(0.05f + 0.007f * i); _vmax = 0; _arm = true; yield return W(0.5f); _rec = false;
                bool bad = Mathf.Abs(_err) > 1f; if (_interp == "off") { off++; if (bad) offBad++; } else { on++; if (bad) onBad++; }
                _rb.position = p0; _rb.velocity = Vector3.zero; _rb.angularVelocity = Vector3.zero;
            }
            Log($"3 m offset by hand: interpolation off launched {offBad} of {off}; on {onBad} of {on}");

            var rnd = new System.Random(3); int done = 0, launched = 0; string probes = ""; float t1 = Time.realtimeSinceStartup;
            while (done < 3 && launched < 2 && Time.realtimeSinceStartup - t1 < 170f)
            {
                _rb.angularVelocity = new Vector3((float)rnd.NextDouble() * 0.4f - 0.2f, 0.3f, (float)rnd.NextDouble() * 0.4f - 0.2f);
                yield return W(0.6f); _y0 = _b.position.y; Menu("GameToSettings"); yield return W(0.1f);
                // Would this attitude drift? Try the writes, then put the exact pose back.
                Vector3 s0 = _rb.position, c = _rb.centerOfMass; var q0 = _rb.rotation; float m = _rb.mass;
                for (int k = 0; k < 5000; k++) { _rb.mass = m; _rb.centerOfMass = c; }
                float pr = (_rb.position - s0).magnitude; _rb.position = s0; _rb.rotation = q0;
                for (int k = 0; k < 5000; k++) _rb.freezeRotation = false;
                float pf = (_rb.position - s0).magnitude; _rb.position = s0; _rb.rotation = q0; probes += $" {pr:F2}/{pf:F2}";
                if (pr < 0.3f) { Menu("SettingsToGame"); continue; }
                // From here only the game writes.
                Application.targetFrameRate = -1; int f0 = Time.frameCount; float p = Time.realtimeSinceStartup;
                var ships = FindObjectsOfType<BoatPhysicsSwitcher>().Select(x => x.GetComponent<Rigidbody>()).Where(x => x != _rb).ToArray(); var at = ships.Select(x => x.position).ToArray();
                while ((_rb.position - _b.position).magnitude < 3f && Time.realtimeSinceStartup - p < 35f) yield return null;
                float el = Time.realtimeSinceStartup - p; int fr = Time.frameCount - f0; var d = _rb.position - _b.position;
                string others = string.Join("; ", ships.Select((x, k) => new { x, m = (x.position - at[k]).magnitude }).OrderByDescending(o => o.m).Take(3).Select(o => $"{o.x.name}{(o.x.isKinematic ? " (kinematic)" : "")} {o.m:F3}"));
                Application.targetFrameRate = 25; yield return W(0.3f); _vmax = 0; _arm = true; yield return W(3f); _rec = false; Application.targetFrameRate = 40;
                bool bad = Mathf.Abs(_err) > 0.3f; done++; if (bad) launched++;
                Log($"real pause {el:F0} s, {fr} frames ({fr / el:F0} fps): body drifted ({d.x:F3},{d.y:F3},{d.z:F3}) m; resumed with interpolation {_interp}, first-step error {_err:F2} m, peak vertical speed {_vmax:F1} m/s: {(bad ? "LAUNCHED" : "put back")}; most drift of other ships, m: {others}");
            }
            Log($"real pauses {done}, launched {launched}; probe drift over 5000 writes, mass and centre/freezeRotation:{probes}");
        }
    }
}
