using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SailwindVirtualCrew.Harness
{
    internal sealed class Reply
    {
        public object Result;
        public string Error;
    }

    internal delegate IEnumerator CommandHandler(Args args, Reply reply);

    /// <summary>
    /// Harness commands. Every handler runs on the Unity main thread as a coroutine; set
    /// reply.Result or reply.Error. Coordinates are Unity world space (the floating-origin
    /// "shifting" space) unless a command says otherwise.
    /// </summary>
    internal static partial class Commands
    {
        public static readonly Dictionary<string, CommandHandler> All =
            new Dictionary<string, CommandHandler>(StringComparer.OrdinalIgnoreCase)
            {
                { "ping", Ping },
                { "help", Help },
                { "status", Status },
                { "loadSlot", LoadSlot },
                { "wait", Wait },
                { "teleport", Teleport },
                { "look", Look },
                { "find", Find },
                { "inspect", Inspect },
                { "screenshot", Screenshot },
                { "logs", Logs },
                { "window", Window },
                { "quit", Quit },
                { "reload", Reload },
                { "trace", TraceCmd },
                { "buffers", Buffers },
                { "blueprint", Blueprint },
                // Phase 1
                { "get", Get },
                { "set", Set },
                { "call", Call },
                { "methods", Methods },
                { "eval", EvalCmd },
                { "time", TimeCmd },
                { "wind", WindCmd },
                { "weather", WeatherCmd },
                { "speed", Speed },
                { "money", Money },
                { "boat", Boat },
                { "items", Items },
                { "spawnItem", SpawnItem },
                { "save", Save },
                { "crew", CrewCmd },
                { "orbit", Orbit },
                // Phase 2
                { "scenarios", ScenarioRunner.List },
                { "scenario", ScenarioRunner.RunOne },
                // Phase 3
                { "press", Press },
                { "pointer", Pointer },
                { "aim", Aim },
                { "interact", Interact },
                { "pose", Pose },
                { "texture", TextureCmd },
                { "placement", Placement },
            };

        private static readonly Dictionary<string, string> Docs = new Dictionary<string, string>
        {
            { "ping", "{} -> harness version, frame, sandbox" },
            { "help", "{} -> this list" },
            { "status", "{} -> game state flags, player/camera pose, scenes, fps, window" },
            { "loadSlot", "{slot:int, backup:int=0, timeoutSec:120, settleSec:3} -> loads a sandbox save from the start menu, waits until playing and boat items have loaded, then settles" },
            { "wait", "{until:'playing'|'menu'|'frames'|'seconds', n:number, timeoutSec:60}" },
            { "teleport", "{position:[x,y,z]} or {target:'GameObject name or path', offset:[x,y,z]=[0,1,0] | localOffset:[x,y,z] (target frame)}, lookAt:'GameObject'|[x,y,z]; disembarks first if aboard. Aboard without disembarking: {boatLocal:[x,y,z]} or {aboardNear:'GameObject on the boat', offset:[x,y,z] boat frame}" },
            { "look", "{yaw:deg, pitch:deg} body yaw (relative to the player's parent frame) and camera pitch (+ = up), or {at:'GameObject'|[x,y,z]}" },
            { "find", "{name:'substring', max:20, includeInactive:false} -> matching GameObjects" },
            { "inspect", "{target:'name or path'} -> transform, layer, components (MonoBehaviour enabled flags), children" },
            { "screenshot", "{name, width:1280, height:720, ui:false} main view; observer: {position:[..], lookAt:[..] | euler:[..]} or {target:'GameObject', targetOffset, distance:4, azimuth:0, elevation:20}; fov; flash:intensity (temporary point light at the camera, e.g. 2 for night/below deck); camera:'main'|'clone' -> PNG path" },
            { "logs", "{since:seq=0, contains, minLevel:'debug'|'info'|'warning'|'error', max:200} -> lines + next seq" },
            { "window", "{mode:'bottom'|'minimized'|'offscreen'|'show'}" },
            { "quit", "{} -> Application.Quit() without saving" },
            { "get", "{path:'Type.static.member[0].field' | target:'GameObject', component:'Type', path:'member…', depth:1, maxItems:50, methods:false} -> value; paths accept [3], [\"key\"], [Member=value]; private members OK" },
            { "set", "{path, value, target?, component?} assign (JSON -> field type; [x,y,z] for vectors, euler for quaternions, names for enums/GameObjects); structs are written back" },
            { "call", "{path:'….Method', args:[…], target?, component?, wait:true} invoke (private OK); IEnumerator results run to completion" },
            { "methods", "{path | target+component, filter} -> method signatures" },
            { "eval", "{code:'C#', depth:1, wait:true} compile+run with mcs on the main thread. Final expression is the value ('var b = GameState.currentBoat; b.name'). Declarations persist between calls. Return an IEnumerator (e.g. H.Seconds(2), H.WaitUntil(() => …)) to wait. Helpers: H.Find, H.Get/Set/Call (private members), H.Describe, H.Log, H.Result" },
            { "time", "{hour:local 0-24 | globalHour, day, freeze:bool, rate:multiplier} -> sun time state" },
            { "wind", "{from:compass deg wind blows from, speed:m/s | vector:[x,y,z], freeze:true|false|'release'} (freeze defaults to true when setting)" },
            { "weather", "{preset:'clear'|'cloudy'|'rain'|'storm'|'auto', instant:true} non-auto presets freeze storm-driven weather" },
            { "speed", "{timeScale} -> Time.timeScale (0 pauses physics)" },
            { "money", "{currency:index|name|symbol, amount | add} or {all:amount} -> balances" },
            { "boat", "{boat:'name'=current/last owned, position:[x,y,z] | near:'GameObject', offset, yaw, useY:false, unmoor:true} move/rotate the boat (keeps waterline)" },
            { "items", "{filter} -> prefab directory index: name" },
            { "spawnItem", "{item:index|name, position | target+offset, count:1} spawn a bought (sold=true) saveable item; default 1.5 m in front of the camera" },
            { "save", "{compressed:false} save the current sandbox slot and wait for the write" },
            { "crew", "{action:'list'|'add'|'remove'|'clear'|'wake'|'stamina'|'shift', role, count, shift, id, name, value:'max'|'zero'|minutes|'Day'|'Night'|'AdHoc'}; wake cancels sleep and restores stamina" },
            { "press", "{input:'PickUp'|'Activate'|'MoveUp'|… (GameInput InputName), frames:1 | seconds} virtual key press through the game's input layer -> pointer state after" },
            { "pointer", "{} -> what the crosshair points at (button, type, lookText), LookUI texts, held item, raw ray hit" },
            { "aim", "{target, point?} turn the camera onto a GameObject -> pointer state, onTarget, distance (reach is 1.8 m)" },
            { "interact", "{target, alt:false, input?, frames:1 | seconds, force:false} aim, then press PickUp (alt: Activate) -> pointer before/after" },
            { "pose", "{target:body, bed?, bones:false} -> rendered height, head/hips/feet, spineUp (1 standing, 0 lying), posture, hips vs bed" },
            { "texture", "{target, material:0, property?, name, maxSize:2048} save a renderer's texture (or a camera's RenderTexture) as PNG" },
            { "placement", "{target, probeDown:5} -> ground under the object (gap, slope) and solid colliders it overlaps" },
            { "scenarios", "{} -> registered scenarios with fixture, tags, fresh, description" },
            { "buffers", "{which:'log'|'vessel'|'flotilla'|'ship'|'sleep'|'player'|'events'='log' (the last four are Black Box's own), ship (flotilla: part of her key or name; the first ship without it), tail:200, contains, kinds:'s,o,r,a,f,m,mk,hdr' (vessel record kinds)} the Report Issue buffers in memory, newest last, without writing a report -> {total, matched, sizeKB, capacityMB, lines}. The log buffer holds every CrewDebugLog line (Debug included) as 'HH:mm:ss.fff L [Phase] text'; the vessel buffer holds the DiagnosticRecorder records (the header is long: leave 'hdr' out of kinds unless needed)" },
            { "blueprint", "{dir?} take the active vessel's blueprint (what Report Issue puts in vessel-blueprint.json: walk colliders, NavMesh, station verdicts, object tree with component fields, physics, origin plugins) and write it with its OBJ preview -> {summary, hash, ms, jsonKB, objKB, json, obj}" },
            { "trace", "{since:0, max:500, type?:'CrewFired'} the core's trace: events and commands the mod recorded -> {lastSeq, dropped, records:[{seq,g,t,cmd,kind,type,text,data}]}" },
            { "reload", "{mod:'crew'|'zorkfixes'|'lanterntweaks'|'sailwindperformance'='crew', path?: staged build, settleSec:3, ignore:'windowPositions,windowVisibility'} hot reload: capture state, tear the running generation down, load the build renamed per generation, restore state -> teardown report, leftovers, state diff. mod=zorkfixes or lanterntweaks reloads that peer plugin (no state to carry; staged at .harness/stage/<mod>)" },
            { "scenario", "{name} run one scenario in the current game (the runner loads its fixture first) -> result (also written to <runDir>/<ts>-<name>/result.json)" },
            { "orbit", "{target, targetOffset, count:4, distance:6, elevation:20, startAzimuth:0, tileWidth:640, tileHeight:360, columns:2, world:false, flash:0, fov, name} one contact-sheet PNG of shots around a target" },
        };

        // ---------------------------------------------------------------- basics

        private static IEnumerator Ping(Args a, Reply r)
        {
            r.Result = new Dictionary<string, object>
            {
                { "harness", HarnessPlugin.PLUGIN_VERSION },
                { "frame", Time.frameCount },
                { "realtime", Time.realtimeSinceStartup },
                { "pid", System.Diagnostics.Process.GetCurrentProcess().Id },
                { "sandbox", SandboxRedirect.SandboxPath },
                { "output", HarnessPlugin.Options.OutputDir },
                { "virtualCrewLoaded", BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("com.zorkinian.virtualcrew") },
                { "virtualCrewVersion", BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("com.zorkinian.virtualcrew", out var vc) ? vc.Metadata.Version.ToString() : null },
                { "gameVersion", Application.version },
            };
            yield break;
        }

        private static IEnumerator Help(Args a, Reply r)
        {
            r.Result = Docs;
            yield break;
        }

        private static IEnumerator Status(Args a, Reply r)
        {
            var d = new Dictionary<string, object>
            {
                { "frame", Time.frameCount },
                { "realtime", Time.realtimeSinceStartup },
                { "fps", HarnessPlugin.SmoothedFps },
                { "timeScale", Time.timeScale },
                { "phase", Phase() },
                { "playing", GameState.playing },
                { "currentlyLoading", GameState.currentlyLoading },
                { "justStarted", GameState.justStarted },
                { "sleeping", GameState.sleeping },
                { "recovering", GameState.recovering },
                { "currentBoat", GameState.currentBoat ? GameState.currentBoat.name : null },
                { "currentSlot", SaveSlots.currentSlot },
                { "scenes", LoadedScenes() },
                { "window", new Dictionary<string, object>
                    {
                        { "mode", WindowGuard.Mode },
                        { "foreground", WindowGuard.IsForeground() },
                        { "minimized", WindowGuard.IsMinimized() },
                        { "focusRestores", WindowGuard.FocusRestores },
                        { "screen", new[] { Screen.width, Screen.height } },
                    }
                },
            };

            Transform player = Refs.charController ? Refs.charController.transform : null;
            if (player)
            {
                var p = new Dictionary<string, object>
                {
                    { "position", player.position },
                    { "euler", player.eulerAngles },
                    { "parent", player.parent ? Path(player.parent) : null },
                };
                if (FloatingOriginManager.instance)
                {
                    Vector3 g = FloatingOriginManager.instance.GetGlobeCoords(player);
                    p["globe"] = new Dictionary<string, object> { { "lat", g.z }, { "lon", g.x } };
                }
                d["player"] = p;
            }

            Camera cam = Camera.main;
            if (cam)
            {
                d["camera"] = new Dictionary<string, object>
                {
                    { "name", cam.name },
                    { "position", cam.transform.position },
                    { "forward", cam.transform.forward },
                    { "euler", cam.transform.eulerAngles },
                    { "fov", cam.fieldOfView },
                };
            }
            r.Result = d;
            yield break;
        }

        private static string Phase()
        {
            if (GameState.playing && !GameState.justStarted && !GameState.currentlyLoading) return "playing";
            if (GameState.currentlyLoading || GameState.justStarted) return "loading";
            if (UnityEngine.Object.FindObjectOfType<StartMenu>() != null) return "menu";
            return "starting";
        }

        private static List<object> LoadedScenes()
        {
            var list = new List<object>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene s = SceneManager.GetSceneAt(i);
                list.Add(s.name + (s.isLoaded ? "" : " (loading)"));
            }
            return list;
        }

        // ---------------------------------------------------------------- load / wait

        private static IEnumerator LoadSlot(Args a, Reply r)
        {
            int slot = a.Int("slot", -1);
            int backup = a.Int("backup", 0);
            float timeout = a.Float("timeoutSec", 120f);
            if (slot < 0) { r.Error = "'slot' is required"; yield break; }
            if (GameState.playing || GameState.currentlyLoading) { r.Error = "a game is already loaded; quit and relaunch to load another slot"; yield break; }

            string path = backup > 0 ? SaveSlots.GetBackupPath(slot, backup) : SaveSlots.GetSlotSavePath(slot);
            if (!File.Exists(path)) { r.Error = "no save at " + path; yield break; }
            string unsafeReason = SandboxRedirect.Check();
            if (unsafeReason != null) { r.Error = "sandbox check failed: " + unsafeReason; yield break; }

            float deadline = Time.realtimeSinceStartup + timeout;
            StartMenu menu = null;
            while (Time.realtimeSinceStartup < deadline)
            {
                menu = UnityEngine.Object.FindObjectOfType<StartMenu>();
                if (menu && Traverse.Create(menu).Field("animsPlaying").GetValue<int>() == 0) break;
                yield return null;
            }
            if (!menu) { r.Error = "start menu not found"; yield break; }

            if (SaveSlots.slotsActive != null && slot < SaveSlots.slotsActive.Length) SaveSlots.slotsActive[slot] = true;
            SaveSlots.currentSlot = slot;
            menu.selectedContinue = true;
            Traverse.Create(menu).Method("LoadGame", new[] { typeof(int) }).GetValue(backup);

            // The load sequence ends on a "press F to continue" disclaimer; press it for the player.
            while (Time.realtimeSinceStartup < deadline)
            {
                var t = Traverse.Create(menu);
                if (t.Field("waitingForFInput").GetValue<bool>()) t.Field("fPressed").SetValue(true);
                if (GameState.playing && !GameState.justStarted && !GameState.currentlyLoading) break;
                yield return null;
            }
            if (!(GameState.playing && !GameState.justStarted))
            {
                r.Error = "timed out after " + timeout + "s waiting for the game to finish loading (phase=" + Phase() + ")";
                yield break;
            }

            // "playing" arrives before boats finish instantiating their local items. Moving a boat (or
            // the player) during that window strands half-loaded items and can blow up the physics, so
            // settle first: wait for the items, then a little real time.
            while (GameState.loadingBoatLocalItems && Time.realtimeSinceStartup < deadline) yield return null;
            float settleUntil = Time.realtimeSinceStartup + a.Float("settleSec", 3f);
            while (Time.realtimeSinceStartup < settleUntil) yield return null;
            yield return HarnessPlugin.Instance.RenewWindow();
            r.Result = new Dictionary<string, object> { { "slot", slot }, { "backup", backup }, { "path", path }, { "phase", Phase() } };
        }

        private static IEnumerator Wait(Args a, Reply r)
        {
            string until = a.Str("until", "frames");
            float timeout = a.Float("timeoutSec", 60f);
            float deadline = Time.realtimeSinceStartup + timeout;
            int startFrame = Time.frameCount;
            float startTime = Time.realtimeSinceStartup;
            double n = a.Num("n", 1);

            Func<bool> done;
            switch (until.ToLowerInvariant())
            {
                case "playing": done = () => Phase() == "playing"; break;
                case "menu": done = () => Phase() == "menu"; break;
                case "frames": done = () => Time.frameCount - startFrame >= n; break;
                case "seconds": done = () => Time.realtimeSinceStartup - startTime >= n; break;
                default: r.Error = "unknown 'until': " + until; yield break;
            }

            while (!done())
            {
                if (Time.realtimeSinceStartup > deadline) { r.Error = "timed out waiting for " + until; yield break; }
                yield return null;
            }
            r.Result = new Dictionary<string, object>
            {
                { "until", until },
                { "frames", Time.frameCount - startFrame },
                { "seconds", Time.realtimeSinceStartup - startTime },
                { "phase", Phase() },
            };
        }

        // ---------------------------------------------------------------- player

        private static IEnumerator Teleport(Args a, Reply r)
        {
            if (!Refs.charController) { r.Error = "no player (load a save first)"; yield break; }
            Transform player = Refs.charController.transform;

            if (a.Has("boatLocal") || a.Has("aboardNear"))
            {
                yield return TeleportAboard(a, r);
                yield break;
            }

            Vector3 destination;
            string resolved = null;
            string targetName = a.Str("target");
            if (targetName != null)
            {
                GameObject go = ResolveObject(targetName);
                if (!go) { r.Error = "no GameObject matches '" + targetName + "'"; yield break; }
                // offset is world-space; localOffset is in the target's frame (e.g. [0,1,2] = 2 m in front).
                destination = a.Has("localOffset")
                    ? go.transform.position + go.transform.rotation * a.Vec3("localOffset").Value
                    : go.transform.position + (a.Vec3("offset") ?? new Vector3(0f, 1f, 0f));
                resolved = Path(go.transform);
            }
            else
            {
                Vector3? p = a.Vec3("position");
                if (p == null) { r.Error = "give 'position' or 'target'"; yield break; }
                destination = p.Value;
            }

            // Sailwind's player is three objects: the controller (walks on a boat's "walk col" copy while
            // aboard), the observer (camera, mirrors the controller into the real world) and the embarker
            // (trigger that decides embark/disembark, follows the observer). Disembark first, then move all
            // three together; otherwise the embarker is still inside the old boat's embark trigger and
            // immediately re-embarks, dragging the controller back through walk-col space.
            Vector3 from = player.position;
            var embarker = UnityEngine.Object.FindObjectOfType<PlayerEmbarkerNew>();
            bool wasAboard = GameState.currentBoat != null;
            if (wasAboard && embarker) Traverse.Create(embarker).Method("PlayerDisembark").GetValue();

            bool ccEnabled = Refs.charController.enabled;
            Refs.charController.enabled = false;
            player.position = destination;
            if (Refs.observerMirror) Refs.observerMirror.transform.position = destination;
            if (embarker) embarker.transform.position = destination;
            Physics.SyncTransforms();
            Refs.charController.enabled = ccEnabled;

            // Let a couple of physics steps run so embark triggers and grounding settle.
            yield return new WaitForFixedUpdate();
            yield return new WaitForFixedUpdate();
            yield return null;

            if (a.Has("lookAt"))
            {
                Vector3? at = LookTarget(a.Raw("lookAt"), out string lookError);
                if (at == null) { r.Error = lookError; yield break; }
                YawPitchTowards(at.Value, out float yaw, out float pitch);
                ApplyLook(yaw, pitch, out lookError);
                yield return null;
            }

            r.Result = new Dictionary<string, object>
            {
                { "from", from },
                { "requested", destination },
                { "target", resolved },
                { "position", player.position },
                { "disembarked", wasAboard },
                { "currentBoat", GameState.currentBoat ? GameState.currentBoat.name : null },
            };
        }

        private static IEnumerator Look(Args a, Reply r)
        {
            float? yaw = a.Has("yaw") ? a.Float("yaw") : (float?)null;
            float? pitch = a.Has("pitch") ? a.Float("pitch") : (float?)null;
            if (a.Has("at"))
            {
                Vector3? at = LookTarget(a.Raw("at"), out string err);
                if (at == null) { r.Error = err; yield break; }
                YawPitchTowards(at.Value, out float y, out float p);
                yaw = y; pitch = p;
            }
            List<object> touched = ApplyLook(yaw, pitch, out string error);
            if (error != null) { r.Error = error; yield break; }
            yield return null;
            Camera cam = Camera.main;
            r.Result = new Dictionary<string, object>
            {
                { "cameraForward", cam ? (object)cam.transform.forward : null },
                { "cameraEuler", cam ? (object)cam.transform.eulerAngles : null },
                { "components", touched },
            };
        }

        /// <summary>A look target given as [x,y,z] or a GameObject name/path.</summary>
        private static Vector3? LookTarget(object raw, out string error)
        {
            error = null;
            if (raw is List<object> l && l.Count == 3)
                return new Vector3(Convert.ToSingle(l[0]), Convert.ToSingle(l[1]), Convert.ToSingle(l[2]));
            GameObject go = ResolveObject(Convert.ToString(raw));
            if (!go) { error = "no GameObject matches '" + raw + "'"; return null; }
            Renderer rend = go.GetComponentInChildren<Renderer>();
            return rend ? rend.bounds.center : go.transform.position;
        }

        /// <summary>Body yaw (in the player's parent frame) and camera pitch that aim the camera at a point.</summary>
        private static void YawPitchTowards(Vector3 point, out float yaw, out float pitch)
        {
            Camera cam = Camera.main;
            Transform player = Refs.charController.transform;
            Vector3 eye = cam ? cam.transform.position : player.position;
            Vector3 dir = (point - eye).normalized;
            // The camera views the real world through the observer; aboard a boat the controller lives in
            // walk-col space, so express the direction in the frame that the controller's yaw is set in.
            Transform observerFrame = Refs.observerMirror ? Refs.observerMirror.transform.parent : null;
            Vector3 local = observerFrame ? observerFrame.InverseTransformDirection(dir) : dir;
            yaw = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
            pitch = Mathf.Asin(Mathf.Clamp(local.y, -1f, 1f)) * Mathf.Rad2Deg;
        }

        private static List<object> ApplyLook(float? yaw, float? pitch, out string error)
        {
            error = null;
            // Only the enabled components drive the view. The observer rig carries a disabled
            // MouseXAndY look (VR/debug); writing to it would stack a second pitch onto the camera.
            MouseLook[] looks = UnityEngine.Object.FindObjectsOfType<MouseLook>().Where(l => l.isActiveAndEnabled).ToArray();
            if (looks.Length == 0) { error = "no enabled MouseLook components (load a save first)"; return null; }

            var touched = new List<object>();
            foreach (MouseLook look in looks)
            {
                touched.Add(Path(look.transform) + " axes=" + look.axes);
                if (look.axes == MouseLook.RotationAxes.MouseX && yaw.HasValue)
                {
                    Vector3 e = look.transform.localEulerAngles;
                    look.transform.localEulerAngles = new Vector3(e.x, yaw.Value, e.z);
                }
                else if (look.axes == MouseLook.RotationAxes.MouseY && pitch.HasValue)
                {
                    float p = Mathf.Clamp(pitch.Value, look.minimumY, look.maximumY);
                    Traverse.Create(look).Field("rotationY").SetValue(p);
                    Vector3 e = look.transform.localEulerAngles;
                    look.transform.localEulerAngles = new Vector3(-p, e.y, 0f);
                }
                else if (look.axes == MouseLook.RotationAxes.MouseXAndY)
                {
                    float p = pitch.HasValue ? Mathf.Clamp(pitch.Value, look.minimumY, look.maximumY) : Traverse.Create(look).Field("rotationY").GetValue<float>();
                    float y = yaw ?? look.transform.localEulerAngles.y;
                    Traverse.Create(look).Field("rotationY").SetValue(p);
                    look.transform.localEulerAngles = new Vector3(-p, y, 0f);
                }
            }
            return touched;
        }

        // ---------------------------------------------------------------- scene queries

        private static IEnumerator Find(Args a, Reply r)
        {
            string name = a.Str("name");
            if (string.IsNullOrEmpty(name)) { r.Error = "'name' is required"; yield break; }
            int max = a.Int("max", 20);
            bool includeInactive = a.Bool("includeInactive", false);

            var hits = new List<object>();
            int total = 0;
            foreach (Transform t in AllSceneTransforms(includeInactive))
            {
                if (t.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0) continue;
                total++;
                if (hits.Count >= max) continue;
                hits.Add(new Dictionary<string, object>
                {
                    { "path", Path(t) },
                    { "position", t.position },
                    { "active", t.gameObject.activeInHierarchy },
                    { "scene", t.gameObject.scene.name },
                });
            }
            r.Result = new Dictionary<string, object> { { "total", total }, { "matches", hits } };
        }

        private static IEnumerator Inspect(Args a, Reply r)
        {
            GameObject go = ResolveObject(a.Str("target") ?? "");
            if (!go) { r.Error = "no GameObject matches '" + a.Str("target") + "'"; yield break; }
            Transform t = go.transform;
            var components = new List<object>();
            foreach (Component c in go.GetComponents<Component>())
            {
                if (!c) { components.Add("<missing script>"); continue; }
                string label = c.GetType().FullName;
                if (c is Behaviour b) label += b.enabled ? "" : " (disabled)";
                if (c is MouseLook ml) label += " axes=" + ml.axes;
                if (c is Camera cam) label += " depth=" + cam.depth + " cullingMask=0x" + cam.cullingMask.ToString("x") + " far=" + cam.farClipPlane;
                components.Add(label);
            }
            var children = new List<object>();
            for (int i = 0; i < t.childCount && i < 100; i++) children.Add(t.GetChild(i).name);
            r.Result = new Dictionary<string, object>
            {
                { "path", Path(t) },
                { "active", go.activeInHierarchy },
                { "layer", LayerMask.LayerToName(go.layer) },
                { "position", t.position },
                { "euler", t.eulerAngles },
                { "localPosition", t.localPosition },
                { "localEuler", t.localEulerAngles },
                { "lossyScale", t.lossyScale },
                { "components", components },
                { "childCount", t.childCount },
                { "children", children },
            };
        }

        private static IEnumerable<Transform> AllSceneTransforms(bool includeInactive)
        {
            foreach (Transform t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (t == null || t.hideFlags != HideFlags.None || !t.gameObject.scene.IsValid()) continue;
                if (!includeInactive && !t.gameObject.activeInHierarchy) continue;
                yield return t;
            }
        }

        /// <summary>
        /// Accepts a full path ("A/B/C"), or a name / substring of a name. Name matches prefer visible
        /// objects: Sailwind keeps invisible collider copies of boats under "walk cols" (high above the
        /// sea), which are almost never what a caller means.
        /// </summary>
        internal static GameObject ResolveObject(string query)
        {
            if (query.Contains("/"))
            {
                // Full path, or a trailing part of one ("island 1 A (gold rock)/port dude") so callers
                // need not spell out roots like "_shifting world" that the floating origin owns.
                // Several can match ("port dude/..." exists at every port): prefer active, then nearest the camera.
                var suffixMatches = new List<Transform>();
                string suffix = "/" + query.TrimStart('/');
                foreach (Transform t in AllSceneTransforms(true))
                {
                    string p = Path(t);
                    if (p.Equals(query, StringComparison.OrdinalIgnoreCase)) return t.gameObject;
                    if (p.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) suffixMatches.Add(t);
                }
                Vector3 eye = Camera.main ? Camera.main.transform.position : Vector3.zero;
                Transform bestSuffix = suffixMatches
                    .OrderBy(t => t.gameObject.activeInHierarchy ? 0 : 1)
                    .ThenBy(t => IsWalkCol(t) ? 1 : 0)
                    .ThenBy(t => (t.position - eye).sqrMagnitude)
                    .FirstOrDefault();
                return bestSuffix ? bestSuffix.gameObject : null;
            }
            Transform best = AllSceneTransforms(false)
                .Where(t => t.name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(t => t.name.Equals(query, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(t => IsWalkCol(t) ? 1 : 0)
                .ThenBy(t => t.GetComponentInChildren<Renderer>() ? 0 : 1)
                .ThenBy(t => Camera.main ? (t.position - Camera.main.transform.position).sqrMagnitude : 0f)
                .FirstOrDefault();
            return best ? best.gameObject : null;
        }

        private static bool IsWalkCol(Transform t)
        {
            for (; t != null; t = t.parent)
                if (t.parent == null && t.name == "walk cols") return true;
            return false;
        }

        internal static string Path(Transform t)
        {
            var parts = new List<string>();
            for (; t != null; t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        // ---------------------------------------------------------------- screenshots

        private static int _shotCounter;

        /// <summary>Set while a scenario runs so its screenshots land in the scenario's folder.</summary>
        internal static string ShotDirOverride;
        internal static string ShotDir => ShotDirOverride ?? HarnessPlugin.Options.OutputDir;

        private static IEnumerator Screenshot(Args a, Reply r)
        {
            int width = a.Int("width", 1280);
            int height = a.Int("height", 720);
            bool ui = a.Bool("ui", false);
            string name = SanitizeFileName(a.Str("name", "shot"));
            Directory.CreateDirectory(ShotDir);
            string file = System.IO.Path.Combine(ShotDir,
                DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + (++_shotCounter).ToString("000") + "-" + name + ".png");

            if (ui)
            {
                // Back buffer, including IMGUI windows. A minimized window has no back buffer, so restore it
                // (bottom of the z-order, never activated) for the capture and minimize it again afterwards.
                bool wasMinimized = WindowGuard.IsMinimized();
                if (wasMinimized)
                {
                    WindowGuard.Apply("bottom");
                    for (int i = 0; i < 5; i++) yield return null;
                }
                yield return new WaitForEndOfFrame();
                Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
                if (wasMinimized) WindowGuard.Apply("minimized");
                File.WriteAllBytes(file, shot.EncodeToPNG());
                r.Result = new Dictionary<string, object> { { "path", file }, { "width", shot.width }, { "height", shot.height }, { "source", "backbuffer" } };
                UnityEngine.Object.Destroy(shot);
                yield break;
            }

            Camera main = Camera.main;
            if (!main) { r.Error = "no main camera"; yield break; }

            bool observer = a.Has("position") || a.Has("target");
            // "main" re-poses the real main camera for this one render (keeps its post-processing and
            // light scattering); "clone" renders from a bare copy (no image effects).
            bool cloneCamera = string.Equals(a.Str("camera", "main"), "clone", StringComparison.OrdinalIgnoreCase);
            Camera cam = main;
            GameObject temp = null;
            string targetPath = null;
            Vector3 shotPos = Vector3.zero;
            Quaternion shotRot = Quaternion.identity;
            if (observer)
            {
                Vector3? lookAt = a.Vec3("lookAt");
                GameObject target = a.Has("target") ? ResolveObject(a.Str("target")) : null;
                if (a.Has("target") && !target) { UnityEngine.Object.Destroy(temp); r.Error = "no GameObject matches '" + a.Str("target") + "'"; yield break; }
                if (target)
                {
                    lookAt = target.transform.position + (a.Vec3("targetOffset") ?? Vector3.zero);
                    targetPath = Path(target.transform);
                }

                Vector3 pos;
                if (a.Has("position")) pos = a.Vec3("position").Value;
                else
                {
                    // Orbit the target: azimuth/elevation in degrees, distance in metres.
                    // Positive elevation puts the camera above the target looking down.
                    float dist = a.Float("distance", 4f);
                    Quaternion orbit = Quaternion.Euler(a.Float("elevation", 20f), a.Float("azimuth", 0f), 0f);
                    pos = lookAt.Value + orbit * Vector3.back * dist;
                }
                shotPos = pos;
                if (lookAt.HasValue) shotRot = Quaternion.LookRotation(lookAt.Value - pos, Vector3.up);
                else if (a.Has("euler")) shotRot = Quaternion.Euler(a.Vec3("euler").Value);
                else shotRot = main.transform.rotation;

                if (cloneCamera)
                {
                    temp = new GameObject("VCHarness.ObserverCamera");
                    cam = temp.AddComponent<Camera>();
                    cam.CopyFrom(main);
                    cam.enabled = false;
                    cam.transform.SetPositionAndRotation(shotPos, shotRot);
                }
            }

            yield return new WaitForEndOfFrame();

            var rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            List<Camera> drawnAfter = CamerasDrawnAfter(cam);
            RenderTexture prevTarget = cam.targetTexture;
            float prevAspect = cam.aspect;
            float prevFov = cam.fieldOfView;
            Vector3 prevPos = cam.transform.position;
            Quaternion prevRot = cam.transform.rotation;
            bool reposedMain = observer && !cloneCamera;
            RenderTexture prevActive = RenderTexture.active;
            Texture2D tex = null;
            Vector3 cameraPosition = observer ? shotPos : cam.transform.position;
            GameObject flashLight = a.Float("flash", 0f) > 0f ? CreateFlash(cameraPosition, a.Float("flash")) : null;
            try
            {
                if (reposedMain) cam.transform.SetPositionAndRotation(shotPos, shotRot);
                if (observer && a.Has("fov")) cam.fieldOfView = a.Float("fov");
                cam.targetTexture = rt;
                cam.aspect = (float)width / height;
                cam.Render();
                RenderTexture.active = rt;
                tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                File.WriteAllBytes(file, tex.EncodeToPNG());
            }
            finally
            {
                cam.targetTexture = prevTarget;
                RestoreDrawOrder(drawnAfter);
                if (cam == main) cam.ResetAspect(); else cam.aspect = prevAspect;
                cam.fieldOfView = prevFov;
                if (reposedMain) cam.transform.SetPositionAndRotation(prevPos, prevRot);
                RenderTexture.active = prevActive;
                RenderTexture.ReleaseTemporary(rt);
                if (tex) UnityEngine.Object.Destroy(tex);
                if (temp) UnityEngine.Object.Destroy(temp);
                if (flashLight) UnityEngine.Object.DestroyImmediate(flashLight);
            }

            r.Result = new Dictionary<string, object>
            {
                { "path", file },
                { "width", width },
                { "height", height },
                { "source", !observer ? "main" : cloneCamera ? "observer-clone" : "observer" },
                { "cameraPosition", cameraPosition },
                { "target", targetPath },
            };
        }

        private static string SanitizeFileName(string s)
        {
            foreach (char c in System.IO.Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Length > 60 ? s.Substring(0, 60) : s;
        }

        // ---------------------------------------------------------------- logs / window / quit

        private static IEnumerator Logs(Args a, Reply r)
        {
            long next;
            bool truncated;
            var entries = HarnessPlugin.Logs.Read(
                (long)a.Num("since", 0),
                a.Str("contains"),
                LogCapture.ParseLevel(a.Str("minLevel", "debug")),
                a.Int("max", 200),
                out next, out truncated);
            r.Result = new Dictionary<string, object>
            {
                { "next", next },
                { "truncated", truncated },
                { "lines", entries.Select(e => (object)new Dictionary<string, object>
                    {
                        { "seq", e.Seq }, { "t", Math.Round(e.Realtime, 3) }, { "frame", e.Frame },
                        { "level", e.Level.ToString() }, { "source", e.Source }, { "text", e.Text },
                    }).ToList() },
            };
            yield break;
        }

        // The mod's ReportBuffers (the rings the Report Issue button dumps), read live from the current generation.
        private static IEnumerator Buffers(Args a, Reply r)
        {
            string which = (a.Str("which", "log") ?? "log").ToLowerInvariant();
            Type buffers = ModAssembly.GetType("SailwindVirtualCrew.ReportBuffers");
            string fieldName = which == "vessel" ? "Vessel" : "Log";
            if (which == "ship" || which == "sleep" || which == "player" || which == "events")
            {
                object game = Scenarios.BlackBoxKit.GameBuffer(which);
                if (game == null) { r.Error = "no Black Box that records the game is loaded"; yield break; }
                BufferLines(a, r, which, (List<string>)H.Call(game, "Lines"), (long)H.Get(game, "Size"), (long)H.Get(game, "Ring.Capacity"));
                yield break;
            }
            var field = buffers?.GetField(fieldName,
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            object ring = which == "flotilla" ? H.CallStatic("SailwindVirtualCrew.RemoteLog", "Ring", a.Str("ship", "")) : field?.GetValue(null);
            if (ring == null && which == "flotilla") { r.Error = "no such ship has a record (none has had orders yet?)"; yield break; }
            if (ring == null) { r.Error = "the mod has no ReportBuffers." + fieldName; yield break; }

            Type ringType = ring.GetType();
            var all = (List<string>)ringType.GetMethod("Snapshot", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).Invoke(ring, null);
            long size = (long)ringType.GetProperty("Size", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).GetValue(ring, null);
            long capacity = (long)ringType.GetProperty("Capacity", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).GetValue(ring, null);
            BufferLines(a, r, which, all, size, capacity);
        }

        private static void BufferLines(Args a, Reply r, string which, List<string> all, long size, long capacity)
        {
            IEnumerable<string> lines = all;
            string contains = a.Str("contains");
            if (!string.IsNullOrEmpty(contains))
                lines = lines.Where(l => l.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0);
            string kinds = a.Str("kinds");
            if (which != "log" && !string.IsNullOrEmpty(kinds))
            {
                var prefixes = kinds.Split(',').Select(k => "{\"k\":\"" + k.Trim() + "\"").ToArray();
                lines = lines.Where(l => prefixes.Any(p => l.StartsWith(p, StringComparison.Ordinal)));
            }
            var matched = lines.ToList();
            int tail = Math.Max(1, a.Int("tail", 200));

            r.Result = new Dictionary<string, object>
            {
                { "which", which },
                { "total", all.Count },
                { "matched", matched.Count },
                { "sizeKB", size / 1024 },
                { "capacityMB", capacity / (1024 * 1024) },
                { "lines", matched.Skip(Math.Max(0, matched.Count - tail)).Cast<object>().ToList() },
            };
        }

        private static IEnumerator Blueprint(Args a, Reply r)
        {
            Type type = ModAssembly.GetType("SailwindVirtualCrew.VesselBlueprint");
            var capture = type?.GetMethod("Capture", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
                null, Type.EmptyTypes, null);
            if (capture == null) { r.Error = "the mod has no VesselBlueprint.Capture"; yield break; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            object bp = capture.Invoke(null, null);
            sw.Stop();
            if (bp == null) { r.Error = "no blueprint (no active vessel?) - see harness_buffers contains=Blueprint"; yield break; }

            const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            object Get(string name) => (object)type.GetField(name, F)?.GetValue(bp) ?? type.GetProperty(name, F)?.GetValue(bp, null);
            string json = (string)Get("Json");
            string obj = (string)Get("Obj");
            string hash = (string)Get("Hash");

            string dir = a.Str("dir") ?? System.IO.Path.Combine(HarnessPlugin.Options.OutputDir, "blueprints");
            System.IO.Directory.CreateDirectory(dir);
            string jsonPath = System.IO.Path.Combine(dir, "vessel-blueprint-" + hash + ".json");
            string objPath = System.IO.Path.Combine(dir, "vessel-preview-" + hash + ".obj");
            System.IO.File.WriteAllText(jsonPath, json);
            System.IO.File.WriteAllText(objPath, obj);

            r.Result = new Dictionary<string, object>
            {
                { "summary", Get("Summary") },
                { "hash", hash },
                { "ms", sw.ElapsedMilliseconds },
                { "jsonKB", json.Length / 1024 },
                { "objKB", obj.Length / 1024 },
                { "json", jsonPath },
                { "obj", objPath },
            };
            yield break;
        }

        private static IEnumerator Window(Args a, Reply r)
        {
            // Also becomes the mode the startup focus guard re-asserts.
            HarnessPlugin.Options.WindowMode = a.Str("mode", "bottom");
            WindowGuard.Apply(HarnessPlugin.Options.WindowMode);
            yield return null;
            r.Result = new Dictionary<string, object>
            {
                { "mode", WindowGuard.Mode },
                { "foreground", WindowGuard.IsForeground() },
                { "minimized", WindowGuard.IsMinimized() },
            };
        }

        private static IEnumerator Quit(Args a, Reply r)
        {
            r.Result = "quitting";
            HarnessPlugin.Instance.QuitSoon();
            yield break;
        }
    }
}
