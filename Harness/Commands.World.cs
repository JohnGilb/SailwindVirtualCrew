using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>State setters: time, wind, weather, game speed, money, boat pose, items, crew, save.</summary>
    internal static partial class Commands
    {
        // ---------------------------------------------------------------- time

        private static IEnumerator TimeCmd(Args a, Reply r)
        {
            Sun sun = Sun.sun;
            if (!sun) { r.Error = "no Sun (load a save first)"; yield break; }
            if (a.Has("day")) GameState.day = a.Int("day");
            if (a.Has("hour") || a.Has("globalHour"))
            {
                float global;
                if (a.Has("globalHour")) global = a.Float("globalHour");
                else
                {
                    // 'hour' is local solar time at the player's longitude (what the sun shows).
                    float lon = FloatingOriginManager.instance ? FloatingOriginManager.instance.GetGlobeCoords(Refs.observerMirror.transform).x : 0f;
                    global = a.Float("hour") - lon / 15f;
                }
                global %= 24f;
                if (global < 0f) global += 24f;
                if (Mathf.Abs(Mathf.DeltaAngle(global * 15f, sun.globalTime * 15f)) / 15f > 0.01f)
                {
                    sun.globalTime = global;
                    // The mod turns elapsed game time into stamina drain and treats any backward step as a
                    // midnight rollover (+24 h), so a jump would exhaust the crew. Make it re-baseline.
                    // Likewise the shift schedule fires when local time crosses 06:05/18:05; a jump would fire it by
                    // accident. Re-baselining both makes 'time' a pure jump: only time that passes has effects.
                    try
                    {
                        H.Set(VirtualCrewManager.Instance, "_lastGlobalTime", -1f);
                        ((SailwindVirtualCrew.Core.WatchClock)H.Get(VirtualCrewManager.Instance, "_watchClock")).Reset();
                        ((SailwindVirtualCrew.Core.DailyAlarm)H.Get(VirtualCrewManager.Instance, "_rouseAlarm")).Reset();
                    }
                    catch (Exception e) { HarnessPlugin.Log.LogWarning("time: could not reset the mod's time baseline: " + e.Message); }
                }
            }
            if (a.Has("freeze") || a.Has("rate"))
            {
                if (!WorldControl.OriginalSunTimescale.HasValue) WorldControl.OriginalSunTimescale = sun.initialTimescale;
                float rate = a.Bool("freeze", false) ? 0f : a.Float("rate", 1f);
                sun.initialTimescale = WorldControl.OriginalSunTimescale.Value * rate;
            }
            yield return null; // let Sun.Update recompute localTime and the sun's position
            r.Result = TimeState();
        }

        private static Dictionary<string, object> TimeState()
        {
            Sun sun = Sun.sun;
            return new Dictionary<string, object>
            {
                { "globalTime", sun.globalTime },
                { "localTime", sun.localTime },
                { "day", GameState.day },
                { "sunTimescale", sun.timescale },
                { "rate", WorldControl.OriginalSunTimescale.HasValue && WorldControl.OriginalSunTimescale.Value > 0f ? sun.initialTimescale / WorldControl.OriginalSunTimescale.Value : 1f },
                { "realSecondsPerGameHour", sun.timescale > 0f ? 1f / sun.timescale : -1f },
                { "night", sun.GetNightLerp() },
            };
        }

        // ---------------------------------------------------------------- wind / weather / speed

        private static IEnumerator WindCmd(Args a, Reply r)
        {
            if (!Wind.instance) { r.Error = "no Wind (load a save first)"; yield break; }
            Vector3? v = a.Vec3("vector");
            if (v == null && (a.Has("from") || a.Has("speed")))
            {
                // Meteorological convention: 'from' is the compass bearing the wind blows FROM (0 = north = +z).
                float speed = a.Float("speed", Wind.currentWind.magnitude);
                float from = a.Has("from") ? a.Float("from") : Quaternion.LookRotation(-Wind.currentWind.normalized).eulerAngles.y;
                v = Quaternion.Euler(0f, from, 0f) * Vector3.back * speed;
            }
            bool release = a.Str("freeze") == "release" || (a.Has("freeze") && !a.Bool("freeze"));
            if (release) WorldControl.FrozenWind = null;
            if (v.HasValue)
            {
                if (a.Bool("freeze", true) && !release) WorldControl.FrozenWind = v;
                else Wind.instance.ForceNewWind(v.Value);
            }
            yield return null;
            Vector3 w = Wind.currentWind;
            r.Result = new Dictionary<string, object>
            {
                { "vector", w },
                { "speed", w.magnitude },
                { "from", w.sqrMagnitude > 0.0001f ? (object)Quaternion.LookRotation(-w.normalized).eulerAngles.y : null },
                { "frozen", WorldControl.FrozenWind.HasValue },
            };
        }

        private static IEnumerator WeatherCmd(Args a, Reply r)
        {
            Weather weather = Weather.instance;
            if (!weather || !weather.currentRegion) { r.Error = "no Weather/region (load a save first)"; yield break; }
            string preset = a.Str("preset", "").ToLowerInvariant();
            WeatherSet set = null;
            switch (preset)
            {
                case "": break;
                case "auto": WorldControl.WeatherFrozen = false; break;
                case "clear": set = weather.currentRegion.clearWeather; break;
                case "cloudy": set = weather.currentRegion.cloudyWeather; break;
                case "rain": set = weather.currentRegion.rainWeather; break;
                case "storm": set = weather.currentRegion.stormWeather; break;
                default: r.Error = "preset must be clear|cloudy|rain|storm|auto"; yield break;
            }
            if (set != null)
            {
                WorldControl.WeatherFrozen = true;
                weather.ChangeWeather(set);
                if (a.Bool("instant", true)) Traverse.Create(weather).Field("lerp").SetValue(weather.currentTargetLerp);
            }
            yield return null;
            r.Result = new Dictionary<string, object>
            {
                { "region", weather.currentRegion.name },
                { "target", weather.targetWeatherSet ? weather.targetWeatherSet.name : null },
                { "frozen", WorldControl.WeatherFrozen },
                { "rainIntensity", GameState.rainIntensity },
            };
        }

        private static IEnumerator Speed(Args a, Reply r)
        {
            if (a.Has("timeScale")) Time.timeScale = Mathf.Max(0f, a.Float("timeScale"));
            yield return null;
            r.Result = new Dictionary<string, object> { { "timeScale", Time.timeScale }, { "fixedDeltaTime", Time.fixedDeltaTime } };
        }

        // ---------------------------------------------------------------- money

        private static IEnumerator Money(Args a, Reply r)
        {
            if (PlayerGold.currency == null) { r.Error = "no currency array (load a save first)"; yield break; }
            if (a.Has("currency"))
            {
                int idx = CurrencyIndex(a.Str("currency"));
                if (idx < 0 || idx >= PlayerGold.currency.Length) { r.Error = "unknown currency '" + a.Str("currency") + "'"; yield break; }
                if (a.Has("amount")) PlayerGold.currency[idx] = a.Int("amount");
                if (a.Has("add")) PlayerGold.currency[idx] += a.Int("add");
            }
            else if (a.Has("all")) for (int i = 0; i < PlayerGold.currency.Length; i++) PlayerGold.currency[i] = a.Int("all");
            var d = new Dictionary<string, object>();
            for (int i = 0; i < PlayerGold.currency.Length; i++) d[i + " " + PlayerGold.GetCurrencyName(i)] = PlayerGold.currency[i];
            r.Result = new Dictionary<string, object> { { "currency", d }, { "currentCurrency", GameState.currentCurrency } };
        }

        private static int CurrencyIndex(string s)
        {
            if (int.TryParse(s, out int i)) return i;
            for (int c = 0; c < 4; c++)
                if (PlayerGold.GetCurrencyName(c).IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    PlayerGold.GetCurrencySymbol(c).Equals(s, StringComparison.OrdinalIgnoreCase)) return c;
            return -1;
        }

        // ---------------------------------------------------------------- boat

        private static Transform ResolveBoat(string name)
        {
            Transform t = null;
            if (!string.IsNullOrEmpty(name)) { GameObject go = ResolveObject(name); t = go ? go.transform : null; }
            else t = GameState.currentBoat ? GameState.currentBoat : GameState.lastOwnedBoat;
            if (!t) return null;
            var ropes = t.GetComponentInParent<BoatMooringRopes>();
            return ropes ? ropes.transform : t;
        }

        private static IEnumerator Boat(Args a, Reply r)
        {
            Transform boat = ResolveBoat(a.Str("boat"));
            if (!boat) { r.Error = a.Has("boat") ? "no boat matches '" + a.Str("boat") + "'" : "no current or last-owned boat"; yield break; }
            // Never move a boat while its local items are still being instantiated (strands them).
            float itemsDeadline = Time.realtimeSinceStartup + 30f;
            while (GameState.loadingBoatLocalItems && Time.realtimeSinceStartup < itemsDeadline) yield return null;
            var rb = boat.GetComponent<Rigidbody>();
            var ropes = boat.GetComponent<BoatMooringRopes>();
            Vector3 from = boat.position;
            Quaternion fromRot = boat.rotation;

            Vector3? dest = a.Vec3("position");
            string nearPath = null;
            if (a.Has("near"))
            {
                GameObject near = ResolveObject(a.Str("near"));
                if (!near) { r.Error = "no GameObject matches '" + a.Str("near") + "'"; yield break; }
                nearPath = Path(near.transform);
                dest = near.transform.position + (a.Vec3("offset") ?? Vector3.zero);
            }
            else if (dest.HasValue && a.Has("offset")) dest += a.Vec3("offset");
            else if (!dest.HasValue && a.Has("offset")) dest = from + a.Vec3("offset").Value;

            bool moving = dest.HasValue || a.Has("yaw");
            bool wasMoored = ropes && ropes.AnyRopeMoored();
            if (moving && ropes && a.Bool("unmoor", true))
            {
                ropes.UnmoorAllRopes();
                var anchor = ropes.GetAnchorController();
                if (anchor) anchor.ResetAnchor();
            }

            if (moving)
            {
                Vector3 p = dest ?? from;
                if (dest.HasValue && !a.Bool("useY", false)) p.y = from.y; // keep the boat's waterline
                Quaternion rot = a.Has("yaw") ? Quaternion.Euler(0f, a.Float("yaw"), 0f) : fromRot;
                if (rb) { rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
                boat.SetPositionAndRotation(p, rot);
                if (rb) { rb.position = p; rb.rotation = rot; }
                Physics.SyncTransforms();
                SafetyMonitor.Moved(rb);
                yield return new WaitForFixedUpdate();
                yield return new WaitForFixedUpdate();
                if (rb) { rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
                yield return null;
            }

            r.Result = new Dictionary<string, object>
            {
                { "boat", Path(boat) },
                { "from", from },
                { "position", boat.position },
                { "euler", boat.eulerAngles },
                { "near", nearPath },
                { "wasMoored", wasMoored },
                { "moored", ropes && ropes.AnyRopeMoored() },
                { "playerAboard", GameState.currentBoat ? Path(GameState.currentBoat) : null },
            };
        }

        // ---------------------------------------------------------------- items

        private static IEnumerator Items(Args a, Reply r)
        {
            if (!PrefabsDirectory.instance) { r.Error = "no PrefabsDirectory (load a save first)"; yield break; }
            string filter = a.Str("filter");
            var list = new List<object>();
            GameObject[] dir = PrefabsDirectory.instance.directory;
            for (int i = 0; i < dir.Length; i++)
            {
                if (!dir[i]) continue;
                string n = ItemName(dir[i]);
                if (filter != null && n.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 && dir[i].name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                list.Add(i + ": " + n + (n != dir[i].name ? " (" + dir[i].name + ")" : ""));
            }
            r.Result = list;
        }

        private static string ItemName(GameObject prefab)
        {
            var si = prefab.GetComponent<ShipItem>();
            return si && !string.IsNullOrEmpty(si.name) ? si.name : prefab.name;
        }

        private static IEnumerator SpawnItem(Args a, Reply r)
        {
            if (!PrefabsDirectory.instance) { r.Error = "no PrefabsDirectory (load a save first)"; yield break; }
            GameObject[] dir = PrefabsDirectory.instance.directory;
            int index = -1;
            string item = a.Str("item");
            if (item == null) { r.Error = "'item' (index or name) is required"; yield break; }
            if (!int.TryParse(item, out index))
            {
                index = -1;
                for (int i = 0; i < dir.Length && index < 0; i++)
                    if (dir[i] && (ItemName(dir[i]).Equals(item, StringComparison.OrdinalIgnoreCase) || dir[i].name.Equals(item, StringComparison.OrdinalIgnoreCase))) index = i;
                for (int i = 0; i < dir.Length && index < 0; i++)
                    if (dir[i] && ItemName(dir[i]).IndexOf(item, StringComparison.OrdinalIgnoreCase) >= 0) index = i;
            }
            if (index < 0 || index >= dir.Length || !dir[index]) { r.Error = "no item prefab matches '" + item + "' (see 'items')"; yield break; }

            Vector3 pos;
            if (a.Has("position")) pos = a.Vec3("position").Value;
            else if (a.Has("target"))
            {
                GameObject t = ResolveObject(a.Str("target"));
                if (!t) { r.Error = "no GameObject matches '" + a.Str("target") + "'"; yield break; }
                pos = t.transform.position + (a.Vec3("offset") ?? Vector3.up);
            }
            else
            {
                Transform cam = Camera.main ? Camera.main.transform : Refs.observerMirror.transform;
                pos = cam.position + cam.forward * 1.5f;
            }

            int count = Mathf.Clamp(a.Int("count", 1), 1, 50);
            var spawned = new List<object>();
            for (int i = 0; i < count; i++)
            {
                GameObject go = UnityEngine.Object.Instantiate(dir[index], pos + Vector3.up * 0.4f * i, Quaternion.identity);
                var si = go.GetComponent<ShipItem>();
                if (si) si.sold = true;
                // Every game spawn path does this: Good.missionIndex serializes as 0, which would tie the item to mission slot 0.
                var good = go.GetComponent<Good>();
                if (good) good.RegisterAsMissionless();
                var sp = go.GetComponent<SaveablePrefab>();
                if (sp) sp.RegisterToSave();
                spawned.Add(Path(go.transform));
            }
            yield return new WaitForFixedUpdate();
            r.Result = new Dictionary<string, object> { { "prefabIndex", index }, { "name", ItemName(dir[index]) }, { "position", pos }, { "spawned", spawned } };
        }

        // ---------------------------------------------------------------- save

        private static IEnumerator Save(Args a, Reply r)
        {
            string unsafeReason = SandboxRedirect.Check();
            if (unsafeReason != null) { r.Error = "sandbox check failed, refusing to save: " + unsafeReason; yield break; }
            SaveLoadManager slm = SaveLoadManager.instance;
            if (!slm || !GameState.playing) { r.Error = "no game loaded"; yield break; }
            if (!SaveLoadManager.readyToSave) { r.Error = "game reports not ready to save"; yield break; }
            if (GameState.inBed) { r.Error = "cannot save while in bed"; yield break; }
            if (GameState.currentShipyard) { r.Error = "cannot save in a shipyard"; yield break; }

            string path = SaveSlots.GetCurrentSavePath();
            DateTime before = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            slm.SaveGame(a.Bool("compressed", false));
            var t = Traverse.Create(slm).Field("busy");
            float deadline = Time.realtimeSinceStartup + a.Float("timeoutSec", 60f);
            yield return null;
            while (t.GetValue<bool>())
            {
                if (Time.realtimeSinceStartup > deadline) { r.Error = "timed out waiting for the save to finish"; yield break; }
                yield return null;
            }
            // Mod data (ModSaveBackups) is written on the same save call; give file handles a frame to close.
            yield return null;
            DateTime after = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            if (after <= before) { r.Error = "save did not write " + path; yield break; }
            r.Result = new Dictionary<string, object> { { "slot", SaveSlots.currentSlot }, { "path", path }, { "bytes", new FileInfo(path).Length } };
        }

        // ---------------------------------------------------------------- crew

        private static IEnumerator CrewCmd(Args a, Reply r)
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr?.Crew == null) { r.Error = "Virtual Crew manager not initialised (load a save first)"; yield break; }
            string action = a.Str("action", "list").ToLowerInvariant();
            var changed = new List<object>();
            switch (action)
            {
                case "list": break;
                case "add":
                {
                    ShipRole role = (ShipRole)Enum.Parse(typeof(ShipRole), a.Str("role", "Deckhand"), true);
                    int count = Mathf.Clamp(a.Int("count", 1), 1, 20);
                    for (int i = 0; i < count; i++)
                    {
                        Crewman c = mgr.CreateRandomCrewman(role);
                        if (a.Has("shift")) c.SetShift((CrewShift)Enum.Parse(typeof(CrewShift), a.Str("shift"), true));
                        mgr.AddToRoster(c);
                        changed.Add(c.Id + " " + c.Name + " (" + c.Role + ")");
                    }
                    break;
                }
                case "remove":
                {
                    foreach (Crewman c in SelectCrew(mgr, a).ToList())
                    {
                        mgr.FireCrew(c);
                        changed.Add(c.Id + " " + c.Name);
                    }
                    break;
                }
                case "clear":
                    foreach (Crewman c in mgr.Roster.All.ToList()) { mgr.FireCrew(c); changed.Add(c.Id + " " + c.Name); }
                    break;
                case "stamina":
                {
                    string value = a.Str("value", "max");
                    foreach (Crewman c in SelectCrew(mgr, a))
                    {
                        if (value == "max") c.SetStaminaToMax();
                        else if (value == "zero") c.SetStaminaToZero();
                        else
                        {
                            c.SetStaminaToZero();
                            c.RestoreStamina(float.Parse(value, System.Globalization.CultureInfo.InvariantCulture));
                        }
                        changed.Add(c.Id + " " + c.Name + " stamina=" + c.CurrentStamina);
                    }
                    break;
                }
                case "wake":
                {
                    // Cancel sleep through the mod, top up stamina (sleep only ends at full stamina, which a
                    // frozen clock never reaches), and optionally move them to a shift that keeps them up.
                    CrewShift? shift = a.Has("shift") ? (CrewShift)Enum.Parse(typeof(CrewShift), a.Str("shift"), true) : (CrewShift?)null;
                    foreach (Crewman c in SelectCrew(mgr, a).ToList())
                    {
                        if (shift.HasValue) c.SetShift(shift.Value);
                        if (c.CurrentTask is SleepTask sleep) { mgr.CancelSleepRequest(sleep, "harness"); changed.Add(c.Name + " woken"); }
                        c.SetStaminaToMax();
                    }
                    break;
                }
                case "shift":
                {
                    var shift = (CrewShift)Enum.Parse(typeof(CrewShift), a.Str("value", "AdHoc"), true);
                    foreach (Crewman c in SelectCrew(mgr, a)) { c.SetShift(shift); changed.Add(c.Id + " " + c.Name + " shift=" + shift); }
                    break;
                }
                default:
                    r.Error = "action must be list|add|remove|clear|wake|stamina|shift"; yield break;
            }
            if (changed.Count > 0) yield return null;

            List<GameObject> bodies = H.FindAll("VC_VisualCrew_").Where(g => g.transform.parent && !g.name.StartsWith("VC_VisualCrew_Torso")).ToList();
            var crew = mgr.Crew.Select(c =>
            {
                // Bodies are named after the crewman (CrewNavigationCoordinator.SafeName: letters and digits only).
                string safe = new string((c.Name ?? "").Where(char.IsLetterOrDigit).ToArray());
                GameObject body = bodies.FirstOrDefault(b => b.name == "VC_VisualCrew_" + safe);
                return (object)new Dictionary<string, object>
                {
                    { "id", c.Id }, { "name", c.Name }, { "role", c.Role.ToString() }, { "shift", c.Shift.ToString() },
                    { "stamina", Mathf.Round(c.CurrentStamina) }, { "maxStamina", c.MaxStamina }, { "exhausted", c.IsExhausted },
                    { "task", c.CurrentTask?.GetType().Name },
                    { "body", body ? Path(body.transform) : null },
                    { "position", body ? (object)body.transform.position : null },
                };
            }).ToList();
            r.Result = new Dictionary<string, object>
            {
                { "changed", changed },
                { "crew", crew },
                { "availableAtPort", mgr.AvailableAtPort?.Select(c => (object)(c.Name + " (" + c.Role + ")")).ToList() },
                { "currentPort", mgr.CurrentPort ? mgr.CurrentPort.GetPortName() : null },
            };
        }

        /// <summary>Crew selected by {id} / {name} / {role}; all crew when none is given.</summary>
        private static IEnumerable<Crewman> SelectCrew(VirtualCrewManager mgr, Args a)
        {
            IEnumerable<Crewman> q = mgr.Crew;
            if (a.Has("id")) q = q.Where(c => c.Id == a.Str("id"));
            if (a.Has("name")) q = q.Where(c => c.Name.Equals(a.Str("name"), StringComparison.OrdinalIgnoreCase));
            if (a.Has("role")) q = q.Where(c => c.Role.ToString().Equals(a.Str("role"), StringComparison.OrdinalIgnoreCase));
            return q;
        }

        // ---------------------------------------------------------------- eval

        private static IEnumerator EvalCmd(Args a, Reply r)
        {
            string code = a.Str("code");
            if (string.IsNullOrWhiteSpace(code)) { r.Error = "'code' is required"; yield break; }
            Eval.Compiled compiled = null;
            string error = null;
            yield return Eval.Compile(code, c => compiled = c, e => error = e);
            if (compiled == null) { r.Error = error ?? "compile failed"; yield break; }

            H.Result = null;
            object value;
            try { value = compiled.Entry.Invoke(null, null); }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException != null)
            {
                r.Error = "runtime " + e.InnerException.GetType().Name + ": " + e.InnerException.Message + "\n" + e.InnerException.StackTrace;
                yield break;
            }
            bool ranCoroutine = false;
            if (value is IEnumerator routine && a.Bool("wait", true))
            {
                H.Result = null;
                ranCoroutine = true;
                yield return routine;
                value = H.Result;
            }
            r.Result = new Dictionary<string, object>
            {
                { "value", ranCoroutine && value == null ? "<coroutine completed>" : Reflect.Describe(value, a.Int("depth", 1), a.Int("maxItems", 50)) },
                { "type", value?.GetType().FullName },
                { "form", compiled.Form },
                { "compileSeconds", compiled.CompileSeconds },
                { "warnings", compiled.Warnings },
            };
        }
    }
}
