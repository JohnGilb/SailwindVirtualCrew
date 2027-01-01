using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // Voyages of the Captain's other ships (docs/Flotilla.md, Go to and home). The clock is run fast while she is reckoned: she
    // sails by it.

    internal abstract class VoyageScenario : Scenario
    {
        protected SecondShip Ship;
        private float _start, _log;
        private readonly List<string> _trace = new List<string>();

        protected string Mode => H.Get(Ship.Captain, "Mode").ToString();
        protected float Away => Vector3.Distance(Ship.Top.position, Camera.main.transform.position);
        protected object Order => TaskKit.Internal("FlotillaService", "OrderOf", Ship.Key);
        protected bool Arrived => Order != null && (bool)H.Get(Order, "arrived");
        protected string OrderKind => Order == null ? "none" : H.Get(Order, "kind").ToString();
        protected Anchor Anchor => Ship.Top.GetComponent<BoatMooringRopes>().anchor;
        protected RouteFollower Route => Ship.Captain == null ? null : (RouteFollower)H.Get(Ship.Captain, "Route");
        protected Berth Berth => (Berth)H.Get(Ship.Captain, "BerthChosen");

        protected IEnumerator Bring(ScenarioContext s, Vector3 off, float heading, string boat = "BOAT dhow medium (20)")
        {
            yield return SecondShip.Bring(s, boat, off, heading, x => Ship = x);
            _start = Time.time;
            yield return s.Cmd("time", new { hour = 10f, rate = 1f });
        }

        protected IEnumerator Until(System.Func<bool> done, float seconds, float each = 5f)
        {
            for (float until = Time.realtimeSinceStartup + seconds; Time.realtimeSinceStartup < until && !done();)
            {
                yield return null;
                if (Ship.Captain == null || Time.realtimeSinceStartup < _log) continue;
                _log = Time.realtimeSinceStartup + each;
                _trace.Add(State());
            }
        }

        protected IEnumerator Routed(ScenarioContext s)
        {
            yield return Until(() => Route != null || OrderKind == "Stop", 60f);
            s.Require(Route != null, "she has a route (" + OrderKind + ", " + (Order == null ? "" : H.Get(Order, "why")) + ")");
            s.Note("route", (Route.Left / 1000).ToString("F1") + " km, " + string.Join("; ", Route.Legs.Select(l => l.To.X.ToString("F0") + "," + l.To.Z.ToString("F0") + " +-" + l.HalfWidth.ToString("F0")).ToArray())
                + "; berth " + Berth.Depth.ToString("F1") + " m" + (Berth.Anchors ? "" : ", lying to"));
        }

        protected float AnchorOff()
        {
            var at = (Vector2)TaskKit.Internal("FlotillaSea", "Place", Anchor.transform.position);
            return new Vector2(at.x - (float)Berth.At.X, at.y - (float)Berth.At.Z).magnitude;
        }

        protected string State() => Ship.State(_start) + " | " + Mode + " at " + ((float)H.Get(Ship.Captain, "Speed")).ToString("F2") + ", " + Away.ToString("F0") + " m off, order " + OrderKind
            + (Route == null ? "" : ", leg " + Route.Leg + ", " + Route.Left.ToString("F0") + " m left, " + Route.Off.ToString("F0") + " m aside") + ", anchor " + (Anchor.IsSet() ? "set " : "") + Anchor.GetRopeLength().ToString("F2")
            + ", avoiding " + (H.Get(Ship.Captain, "Avoiding") ?? "-");

        protected void Finish(ScenarioContext s)
        {
            Save(s);
            foreach (var c in Ship.Crew) s.Mgr.RemoveFromRoster(c);
        }

        protected void Save(ScenarioContext s) => System.IO.File.WriteAllLines(System.IO.Path.Combine(s.Dir, "trace.txt"), _trace.ToArray());

        // The flagship, the Captain and the world's origin all go; the game then has to catch up.
        protected IEnumerator MoveFlagship(ScenarioContext s, Vector3 to, float yaw)
        {
            GameState.recovering = true;
            yield return s.Cmd("boat", new { position = new[] { to.x, to.y, to.z }, yaw });
            for (int i = 0; i < 30; i++) yield return new WaitForFixedUpdate();
            yield return s.WaitUntil(() => !GameState.waitingForShift, 20f, "the world has moved along");
            GameState.recovering = false;
            yield return s.Seconds(3f);
        }
    }

    [Scenario("flotilla.goto", "at_sea_crewed", Tags = "flotilla,sailing", Dirties = true)]
    internal sealed class FlotillaGoTo : VoyageScenario
    {
        public override string Description => "Phase 4, short: a sanbuq is sent to Gold Rock, finds her way and anchors off the port while frozen; the Captain comes by and she rides to her anchor; sent off and back again, she weighs and anchors with the game sailing her.";
        public override float TimeoutSec => 900f;

        public override IEnumerator Run(ScenarioContext s)
        {
            // Her berth is to be out of reach of the game.
            yield return MoveFlagship(s, TaskKit.ActiveTopBoat().position + new Vector3(450f, 0f, -450f), 135f);
            yield return Bring(s, new Vector3(250f, 0f, -250f), 315f);

            s.Step("to Gold Rock");
            if (!Ship.Order(s, "GoTo", 0f, 30, place: "scene:1")) yield break;
            s.Check((double)H.Get(Order, "endsAtHours") == 0, "a port has no time limit");
            yield return Routed(s);
            Time.timeScale = 3f;
            yield return Until(() => Mode == "Reckoned" || Arrived, 240f);
            Time.timeScale = 1f;
            Save(s);
            s.Note("sailed", State());
            s.Equal("Reckoned", Mode, "she is out of the game's hands");
            yield return s.Cmd("time", new { rate = 8f });
            yield return Until(() => Arrived || OrderKind != "GoTo", 180f);
            yield return s.Cmd("time", new { rate = 1f });
            s.Check(Arrived, "she is there: " + State());
            yield return Until(() => false, 2f);
            Save(s);
            s.Check(Anchor.IsSet(), "at anchor, " + AnchorOff().ToString("F0") + " m from the place chosen");
            s.Check((bool)H.Get(Order, "atPort"), "which is as good as in port");
            s.Equal("moored", Ship.Doing, "what she does: Gold Rock has quays");
            if (!Anchor.IsSet()) yield break;
            Vector3 World(SeaPoint p) => (Vector3)TaskKit.Internal("FlotillaSea", "World", (float)p.X, (float)p.Z);

            // It is the anchoring that is tried here: she isn't to go alongside.
            H.Set(Order, "moored", false);
            H.Set(Order, "docked", true);
            s.Step("the Captain comes by");
            Vector3 berth = World(Berth.At), out_ = (TaskKit.ActiveTopBoat().position - berth);
            out_.y = 0f;
            Vector3 to = berth + out_.normalized * 260f;
            to.y = TaskKit.ActiveTopBoat().position.y;
            yield return MoveFlagship(s, to, 135f);
            yield return Until(() => !Ship.Body.isKinematic, 60f);
            s.Check(!Ship.Body.isKinematic, "the game has her again, " + Away.ToString("F0") + " m off");
            yield return Until(() => false, 30f);
            float off = AnchorOff();
            s.Check(Anchor.IsSet() && off < 3f, "her anchor holds (" + off.ToString("F1") + " m)");
            s.Check(Mathf.Abs(Ship.Heel) < 15f && Ship.Body.velocity.magnitude < 1.6f, "and she rides to it: " + State());
            if (Physics.Raycast(Anchor.transform.position + Vector3.up * 3f, Vector3.down, out var hit, 30f, 1 << 14 | 1)) s.Note("ground", (Anchor.transform.position.y - hit.point.y).ToString("F2") + " m under the anchor: " + hit.collider.name);
            yield return s.Screenshot("at-anchor", new { target = H.Path(Ship.Top.gameObject), distance = 80, elevation = 30, azimuth = 220 });

            s.Step("away and back, with the game sailing her");
            Ship.Order(s, "HoldHeading", 135f, 30);
            Time.timeScale = 3f;
            yield return Until(() => Anchor.GetRopeLength() < 0.05f && Ship.Speed > 1f, 200f);
            s.Check(!Anchor.IsSet(), "her anchor is up: " + State());
            yield return Until(() => false, 15f);
            Ship.Order(s, "GoTo", 0f, 30, place: "scene:1");
            H.Set(Order, "docked", true);
            yield return Routed(s);
            yield return Until(() => Arrived || OrderKind != "GoTo", 300f);
            Save(s);
            Time.timeScale = 1f;
            s.Check(Arrived && Anchor.IsSet(), "she anchors by herself: " + State());
            s.Check(AnchorOff() < 40f, "near the place chosen (" + AnchorOff().ToString("F0") + " m)");
            yield return Until(() => false, 25f);
            s.Check(Anchor.IsSet() && Ship.Damage.hullDamage < 0.05f, "and stays there unhurt (" + Ship.Damage.hullDamage.ToString("F2") + ")");
            Finish(s);
        }
    }

    [Scenario("flotilla.home", "at_sea_crewed", Tags = "flotilla,sailing", Dirties = true)]
    internal sealed class FlotillaHome : VoyageScenario
    {
        public override string Description => "Phase 4, short: a sanbuq whose time runs out beyond the Captain's sight makes for her home port round the islands between, and lies there at anchor, with days run by in minutes; one told to go where she can't says why.";
        public override float TimeoutSec => 900f;

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Bring(s, new Vector3(250f, 0f, -250f), 135f);
            s.Check(Ship.Order(s, "HoldHeading", 135f, 1), "a day's order");
            yield return Until(() => Ship.Captain != null, 10f);

            s.Step("home");
            string home = (string)TaskKit.Internal("FlotillaHomes", "Of", Ship.Key);
            s.Note("home by itself", home ?? "none: no port visited");
            object[] args = { CommandSource.Harness, Ship.Key, "scene:7" };
            s.Check((bool)TaskKit.Internal("CrewCommands", "SetHomePort", args), "Alchemist's Island is her home");

            s.Step("out of sight");
            Vector3 way = Quaternion.Euler(0f, 135f, 0f) * Vector3.forward;
            Vector3 at = TaskKit.ActiveTopBoat().position + way * 2600f;
            at.y = Ship.Top.position.y;
            Ship.Put(at, 135f);
            yield return Until(() => false, 3f);
            s.Equal("Reckoned", Mode, "frozen");
            // A day in a minute.
            yield return s.Cmd("time", new { rate = 40f });
            yield return Until(() => OrderKind != "HoldHeading", 120f);
            Save(s);
            s.Equal("ReturnHome", OrderKind, "her day is over, and she makes for home (" + Away.ToString("F0") + " m off)");
            yield return s.Cmd("time", new { rate = 1f });
            yield return Routed(s);
            yield return s.Cmd("time", new { rate = 40f });
            yield return Until(() => Arrived || OrderKind != "ReturnHome", 300f, 2f);
            yield return s.Cmd("time", new { rate = 1f });
            Save(s);
            s.Check(Arrived && Anchor.IsSet(), "she is home: " + State());
            if (Arrived) s.Check((bool)H.Get(Order, "atPort"), "and stays");
            yield return Until(() => false, 5f);
            var news = H.Get(H.Get(Ship.Captain, "State"), "news");
            s.Note("news", news ?? "none");
            s.Check(news != null, "she has news for the Captain");
            Finish(s);
        }
    }

    [Scenario("flotilla.dispatch", "goldrock_dhow_moored", Tags = "flotilla,sailing", Dirties = true)]
    internal sealed class FlotillaDispatch : VoyageScenario
    {
        public override string Description => "Phase 5, short: from Gold Rock the Captain writes to a sanbuq 3.5 km off: one sent at night is held until her crew are up; one told to join them, dictated to the trader, brings her to the port; an order in person overtakes the last.";
        public override float TimeoutSec => 600f;

        private bool Send(ScenarioContext s, string kind, bool join, out string why)
        {
            var args = new object[] { CommandSource.Harness, Ship.Key, System.Enum.Parse(typeof(FlotillaOrderKind), kind), join, 90f, null, 30, null };
            bool sent = (bool)TaskKit.Internal("CrewCommands", "SendDispatch", args);
            why = args[7] as string;
            return sent;
        }

        private string Line() => TaskKit.Internal("DispatchOffice", "Line", Ship.Key) as string;
        private static string Dialog(int? answer = null) => (string)(answer.HasValue ? TaskKit.Internal("DispatchDialog", "HarnessAnswer", answer.Value) : TaskKit.Internal("DispatchDialog", "State"));

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Bring(s, new Vector3(550f, 0f, -550f), 135f);
            s.Check(!Send(s, "Stop", false, out string why), "refused in sight: " + why);
            Vector3 at = TaskKit.ActiveTopBoat().position + new Vector3(2500f, 0f, -2500f);
            at.y = Ship.Top.position.y;
            Ship.Put(at, 135f);
            yield return s.Seconds(3f);

            s.Step("at night");
            yield return s.Cmd("time", new { hour = 22.5f, rate = 1f });
            s.Check(Send(s, "Stop", false, out why), "sent: " + why);
            s.Note("told", Line());
            yield return s.Cmd("time", new { rate = 60f });
            yield return s.WaitUntil(() => Order != null, 60f, "she reads it");
            yield return s.Cmd("time", new { rate = 1f });
            float hour = Sun.sun.localTime;
            s.Check(hour > 5.4f && hour < 7.5f, "once the day watch is up (" + hour.ToString("F1") + "; it came about " + ((22.5f + 6.4f) % 24f).ToString("F1") + ")");
            s.Equal("Stop", OrderKind, "her order");
            s.Check(Line() != null, "nobody tells the Captain: " + Line());

            s.Step("to the trader");
            yield return s.Cmd("time", new { hour = 9f });
            yield return s.Cmd("teleport", new { target = "island 1 A (gold rock)/port dude", localOffset = new[] { 0f, 1.2f, 2f }, lookAt = "island 1 A (gold rock)/port dude" });
            string hint = null;
            yield return Until(() => (hint = (string)TaskKit.Internal("CrewLookHint", "Showing")) != null && hint.Contains("dispatch"), 15f);
            s.Check(hint != null && hint.Contains("dispatch"), "looking at the trader offers it: " + hint);
            s.Equal("asking", (string)TaskKit.Internal("DispatchDialog", "AskFor", new object[] { null }), "asked");
            s.Note("which ship", Dialog());
            yield return s.Seconds(0.5f);
            yield return s.Screenshot("ship", new { ui = true });
            var ships = Dialog().Split('|').Skip(1).ToList();
            s.Note("what", Dialog(ships.FindIndex(x => !x.Contains(" - "))));
            s.Note("where", Dialog(1));
            H.Call(Object.FindObjectsOfType<MonoBehaviour>().First(m => m.GetType().Name == "DispatchDialog"), "Back");
            yield return s.Seconds(0.5f);
            yield return s.Screenshot("what", new { ui = true });
            string confirm = Dialog(0);
            s.Check(confirm.Contains("join you at") && confirm.Contains("should reach her"), "join me here: " + confirm);
            yield return s.Seconds(0.5f);
            yield return s.Screenshot("confirm", new { ui = true });
            s.Equal("closed", Dialog(0), "sent");
            s.Equal("Stop", OrderKind, "she knows nothing of it yet");

            s.Step("saved on its way");
            var saved = TaskKit.Internal("ModSaveIO", "Capture");
            string json = (string)TaskKit.Internal("ModSaveIO", "ToJson", saved);
            var back = (VirtualCrewSaveData)TaskKit.Internal("ModSaveIO", "FromJson", json);
            s.Check(back.dispatches != null && back.dispatches.Any(d => d.join && !d.over), "it is in the save");
            TaskKit.Internal("DispatchOffice", "Restore", back.dispatches);

            s.Step("she comes");
            yield return s.Cmd("time", new { rate = 40f });
            yield return Until(() => OrderKind == "GoTo", 60f, 2f);
            s.Equal("GoTo", OrderKind, "she has read it");
            yield return Until(() => Away < 1400f || Arrived, 60f, 1f);
            yield return s.Cmd("time", new { rate = 1f });
            Save(s);
            s.Check(Away < 2300f, "and is coming: " + State());
            yield return s.Seconds(2f);
            s.Check(Line() == null, "what came of it can be seen: " + Line());

            s.Step("overtaken");
            yield return s.Cmd("time", new { hour = 9f, rate = 1f });
            Ship.Put(at, 135f);
            yield return s.Seconds(3f);
            s.Check(Send(s, "ReturnHome", false, out why), "another is sent: " + why);
            at = TaskKit.ActiveTopBoat().position + new Vector3(1200f, 0f, -1200f);
            at.y = Ship.Top.position.y;
            Ship.Put(at, 135f);
            yield return s.Seconds(2f);
            Ship.Order(s, "Stop", 0f, 30);
            yield return s.Cmd("time", new { rate = 40f });
            yield return s.Seconds(20f);
            yield return s.Cmd("time", new { rate = 1f });
            s.Equal("Stop", OrderKind, "the order in person stands");
            Finish(s);
        }
    }

    internal abstract class DockScenario : VoyageScenario
    {
        protected TouchCounter Touched;
        protected BoatMooringRopes Ropes => Ship.Top.GetComponent<BoatMooringRopes>();
        protected int Fast => Ropes.ropes.Count(r => r && r.IsMoored());
        protected string Stage => (string)H.Get(Ship.Captain, "DockingStage");

        protected bool OnHerWay => Stage == "Creeping" || Stage == "Sailing";

        // From when she lies off the port to when she lies quiet alongside.
        protected IEnumerator In(ScenarioContext s)
        {
            var seen = new List<string>();
            System.Action look = () => { if (!seen.Contains(Ship.Doing)) seen.Add(Ship.Doing); };
            Time.timeScale = 3f;
            yield return Until(() => { look(); return OnHerWay || OrderKind != "GoTo"; }, 150f);
            s.Check(OnHerWay, "she has found a way alongside: " + Stage + ", " + State());
            if (!OnHerWay) yield break;
            s.Note("by", Stage);
            float since = Time.time;
            // The long way in is minutes of the same: she is put down further along it, and has to find her way from there.
            var path = (List<SailwindVirtualCrew.Core.Docking.CreepPoint>)H.Get(H.Get(Ship.Captain, "_dockPlan"), "Path");
            float length = SailwindVirtualCrew.Core.Docking.CreepPlanner.Length(path);
            s.Note("way", length.ToString("F0") + " m by " + path.Count + " corners");
            // Under sail she does all of it.
            if (length > 140f && Stage == "Creeping")
            {
                var p = SailwindVirtualCrew.Core.Docking.CreepPlanner.Along(path, 1, path[0].X, path[0].Z, length - 120f);
                Vector3 to = ((IslandHorizon)H.Get(Ship.Captain, "_dockAt")).transform.position + new Vector3(p.X, 0f, p.Z);
                to.y = Ship.Top.position.y;
                Ship.Put(to, p.Heading);
                yield return Until(() => false, 2f);
                yield return Until(() => Stage == "Creeping", 30f);
            }
            Touched.Forget();
            yield return Until(() => { look(); return Stage == "Sliding" || Fast > 0; }, 400f);
            s.Note("to the berth", (Time.time - since).ToString("F0") + " s");
            s.Check(Touched.Others.Count == 0, "nothing touched on the way: " + string.Join(", ", Touched.Others.ToArray()));
            yield return Until(() => { look(); return (bool)H.Get(Order, "docked"); }, 120f);
            Time.timeScale = 1f;
            Save(s);
            s.Note("told", string.Join("; ", seen.ToArray()));
            s.Check((bool)H.Get(Order, "docked") && Fast >= 2, "she is made fast by " + Fast + " lines: " + State());
            s.Equal("moored", Ship.Doing, "what she does");
            s.Check((bool)H.Get(Order, "atPort"), "she is in port");
            yield return Until(() => false, 15f);
            s.Check(Fast >= 2 && Ship.Damage.hullDamage < 0.02f && Ship.Body.velocity.magnitude < 0.5f, "and lies quiet, unhurt (" + Ship.Damage.hullDamage.ToString("F2") + ", " + Ship.Body.velocity.magnitude.ToString("F2") + " m/s)");
            yield return s.Screenshot("alongside", new { target = H.Path(Ship.Top.gameObject), distance = 45, elevation = 35, azimuth = 220 });
            yield return s.Screenshot("from-above", new { target = H.Path(Ship.Top.gameObject), distance = 70, elevation = 85, azimuth = 0 });
        }
    }

    [Scenario("flotilla.docks", "goldrock_dhow_moored", Tags = "flotilla,sailing", Dirties = true)]
    internal sealed class FlotillaDocks : DockScenario
    {
        public override string Description => "Phase 6, short: off Gold Rock, where the flagship lies, a sanbuq is sent in: she goes alongside a free quay, under sail if she can, without touching anything and makes fast; ordered away, she casts off and gets out to open water.";
        public override float TimeoutSec => 900f;

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Bring(s, new Vector3(550f, 0f, -550f), 315f);
            Touched = Ship.Top.gameObject.AddComponent<TouchCounter>();

            s.Step("in");
            if (!Ship.Order(s, "GoTo", 0f, 30, place: "scene:1")) yield break;
            yield return Routed(s);
            yield return In(s);

            s.Step("sent where she is");
            Ship.Order(s, "GoTo", 0f, 30, place: "scene:1");
            yield return s.Seconds(3f);
            s.Check((bool)H.Get(Order, "docked") && Fast >= 2 && Stage == "None", "she stays at her quay: " + State());

            s.Step("and out");
            s.Check(Ship.Order(s, "HoldHeading", 135f, 30), "she takes an order at the quay");
            Time.timeScale = 3f;
            yield return Until(() => Fast == 0, 60f);
            s.Check(Fast == 0, "her lines are in: " + State());
            yield return Until(() => false, 10f);
            Touched.Forget();
            yield return Until(() => Stage == "None" && Ship.Speed > 1.5f || OrderKind != "HoldHeading", 300f);
            Time.timeScale = 1f;
            Save(s);
            s.Check(Stage == "None" && Ship.Speed > 1.5f && OrderKind == "HoldHeading", "she is out and sailing: " + State());
            s.Check(Touched.Others.Count == 0, "without touching: " + string.Join(", ", Touched.Others.ToArray()));
            Finish(s);
        }
    }

    [Scenario("flotilla.follow_docks", "goldrock_dhow_moored", Tags = "flotilla,sailing", Dirties = true)]
    internal sealed class FlotillaFollowDocks : DockScenario
    {
        public override string Description => "Short: off Gold Rock, where the flagship is made fast, a sanbuq is told to follow: she goes alongside another quay without touching anything; the flagship casts off and is moved away, and she casts off too and follows.";
        public override float TimeoutSec => 900f;

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Bring(s, new Vector3(250f, 0f, -250f), 315f);
            Touched = Ship.Top.gameObject.AddComponent<TouchCounter>();
            var flagship = TaskKit.ActiveTopBoat();
            s.Require(flagship.GetComponent<BoatMooringRopes>().ropes.Any(r => r && r.IsMoored()), "the flagship is made fast");

            s.Step("in");
            if (!Ship.Order(s, "Follow", 0f, 30)) yield break;
            Time.timeScale = 3f;
            yield return Until(() => (bool)H.Get(Order, "berths"), 20f);
            s.Check((bool)H.Get(Order, "berths") && (string)H.Get(Order, "placeKey") == "scene:1", "she is to berth where the flagship does: " + H.Get(Order, "placeKey"));
            yield return Until(() => Stage == "Creeping" && Ship.Body.velocity.magnitude > 0.3f || Arrived || OrderKind != "Follow", 300f);
            if (Stage == "Creeping")
            {
                // The game holds every ship still meanwhile.
                Vector3 was = Ship.Top.position;
                float least = was.y, most = was.y;
                GameState.currentShipyard = Resources.FindObjectsOfTypeAll<Shipyard>().First();
                yield return Until(() => { float y = Ship.Top.position.y; least = Mathf.Min(least, y); most = Mathf.Max(most, y); return false; }, 6f);
                GameState.currentShipyard = null;
                float went = new Vector2(Ship.Top.position.x - was.x, Ship.Top.position.z - was.z).magnitude;
                s.Check(went > 3f && was.y - least < 0.8f && most - was.y < 0.8f, "she creeps on while the flagship is in a shipyard: " + went.ToString("F1") + " m, " + (least - was.y).ToString("F2") + " to " + (most - was.y).ToString("F2") + " m in height");
            }
            else s.Note("creeping", "she did not creep, so the shipyard was not tried");
            yield return Until(() => Arrived || OrderKind != "Follow", 500f);
            Time.timeScale = 1f;
            Save(s);
            s.Check((bool)H.Get(Order, "docked") && Fast >= 2, "she is made fast by " + Fast + " lines: " + State());
            s.Check(Touched.Others.Count == 0, "nothing touched on the way: " + string.Join(", ", Touched.Others.ToArray()));
            yield return s.Screenshot("from-above", new { target = H.Path(Ship.Top.gameObject), distance = 90, elevation = 85, azimuth = 0 });
            if (Fast == 0) yield break;

            s.Step("the flagship shifts her lines");
            var ropes = flagship.GetComponent<BoatMooringRopes>();
            ropes.UnmoorAllRopes();
            yield return s.Seconds(10f);
            s.Check(Fast >= 2, "she stays for now");

            s.Step("and leaves");
            Vector3 to = flagship.position + new Vector3(1f, 0f, -1f).normalized * 600f;
            yield return MoveFlagship(s, to, 135f);
            Time.timeScale = 3f;
            yield return Until(() => Fast == 0, 60f);
            s.Check(Fast == 0 && !(bool)H.Get(Order, "berths"), "her lines are in: " + State());
            yield return Until(() => Stage == "None" && Ship.Speed > 1.5f || OrderKind != "Follow", 300f);
            Time.timeScale = 1f;
            Save(s);
            s.Check(Stage == "None" && Ship.Speed > 1.5f && OrderKind == "Follow", "she is out and following: " + State());
            Finish(s);
        }
    }

    [Scenario("flotilla.flagship_port", "goldrock_dhow_moored", Tags = "flotilla", Dirties = true)]
    internal sealed class FlotillaFlagshipPort : DockScenario
    {
        public override string Description => "Short: with no ship under orders the flagship's berth and port are forgotten, as she may leave for another unseen; the next ship told to follow finds them anew.";
        public override float TimeoutSec => 180f;

        private static string Port => (string)H.Get("SailwindVirtualCrew.FlotillaService.FlagshipPort");

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Bring(s, new Vector3(250f, 0f, -250f), 315f);
            s.Step("the first time");
            if (!Ship.Order(s, "Follow", 0f, 30)) yield break;
            yield return Until(() => (bool)H.Get(Order, "berths"), 20f);
            string first = Port, place = (string)H.Get(Order, "placeKey");
            s.Check(!string.IsNullOrEmpty(first) && place == "scene:1", "the flagship's port is known: " + first + ", she is to berth at " + place);

            s.Step("no orders");
            // As when the Captain boards her: her captain and her order go at once.
            H.CallStatic("SailwindVirtualCrew.FlotillaService", "Dismiss", Ship.Captain);
            H.Set(H.Call(H.Get(VirtualCrewManager.Instance, "Vessels"), "GetOrCreate", Ship.Key), "flotillaOrder", null);
            yield return Until(() => Port == null, 10f);
            s.Check(Port == null, "it is forgotten: " + (Port ?? "none"));

            s.Step("again");
            if (!Ship.Order(s, "Follow", 0f, 30)) yield break;
            yield return Until(() => (bool)H.Get(Order, "berths"), 20f);
            s.Check(Port == first && (string)H.Get(Order, "placeKey") == place, "and found anew: " + Port + ", " + H.Get(Order, "placeKey"));
        }
    }

    [Scenario("flotilla.leaves_asleep", "goldrock_dhow_moored", Tags = "flotilla,sailing", Dirties = true)]
    internal sealed class FlotillaLeavesAsleep : DockScenario
    {
        public override string Description => "Short: a sanbuq lies made fast at Gold Rock with the flagship; it leaves, and the Captain falls asleep at once: she casts off in the night and makes for the flagship, rather than lie there until morning.";
        public override float TimeoutSec => 900f;

        private float Room => Vector3.Distance(TaskKit.ActiveTopBoat().position, Ship.Top.position);

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Bring(s, new Vector3(250f, 0f, -250f), 315f);
            var flagship = TaskKit.ActiveTopBoat();
            if (!Ship.Order(s, "Follow", 0f, 30)) yield break;
            Time.timeScale = 3f;
            yield return Until(() => Arrived || OrderKind != "Follow", 500f);
            Time.timeScale = 1f;
            s.Require(Fast >= 2, "she is made fast by " + Fast + " lines: " + State());

            s.Step("the flagship leaves, and the Captain sleeps");
            flagship.GetComponent<BoatMooringRopes>().UnmoorAllRopes();
            yield return MoveFlagship(s, flagship.position + new Vector3(1f, 0f, -1f).normalized * 800f, 135f); // Nearer than she would be frozen awake.
            s.Check(Fast >= 2, "she is still at her quay");
            float room = Room;
            try
            {
                Sleep.instance.FallAsleep();
                yield return Until(() => GameState.sleeping, 15f);
                s.Require(GameState.sleeping, "asleep");
                yield return Until(() => Fast == 0 || !GameState.sleeping, 120f);
                s.Check(Fast == 0 && GameState.sleeping, "she casts off in the night: " + State());
                yield return Until(() => Room < room - 200f || !GameState.sleeping, 300f);
                s.Check(Room < room - 200f && GameState.sleeping, "and comes on while the Captain sleeps, from " + room.ToString("F0") + " to " + Room.ToString("F0") + " m: " + State());
            }
            finally
            {
                if (GameState.sleeping) Sleep.instance.WakeUp();
            }
            Save(s);
            s.Check(OrderKind == "Follow" && !(bool)H.Get(Ship.Captain, "Lost"), "she still follows: " + State());
            Finish(s);
        }
    }

    [Scenario("flotilla.docks_waiting", "goldrock_dhow_moored", Tags = "flotilla,sailing", Dirties = true)]
    internal sealed class FlotillaDocksWaiting : DockScenario
    {
        public override string Description => "Short: a sanbuq following the flagship into Gold Rock is on her way to her berth when the Captain lets time run: she goes on along the same way, frozen; time runs normally again and she goes on live; it runs once more and she is made fast.";
        public override float TimeoutSec => 600f;

        private readonly object _wait = new object();
        private float _leap;

        // Her longest step in a frame, against what she could sail in it.
        private IEnumerator Watch(System.Func<bool> done, float seconds)
        {
            Vector2 was = (Vector2)TaskKit.Internal("FlotillaSea", "Place", Ship.Top.position);
            yield return Until(() =>
            {
                var now = (Vector2)TaskKit.Internal("FlotillaSea", "Place", Ship.Top.position);
                _leap = Mathf.Max(_leap, (now - was).magnitude - 8f * Time.deltaTime);
                was = now;
                return done();
            }, seconds, 2f);
        }

        private string Berthing()
        {
            var berth = H.Get(H.Get(Ship.Captain, "_dockPlan"), "Berth");
            return ((float)H.Get(berth, "LieX")).ToString("F0") + ", " + ((float)H.Get(berth, "LieZ")).ToString("F0");
        }

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Bring(s, new Vector3(250f, 0f, -250f), 315f);
            if (!Ship.Order(s, "Follow", 0f, 30)) yield break;
            yield return s.WaitUntil(() => Ship.Captain != null, 10f, "her captain takes over");
            Time.timeScale = 3f;
            yield return Until(() => OnHerWay, 200f);
            Time.timeScale = 1f;
            s.Require(OnHerWay, "she is on her way in: " + Stage + ", " + State());
            string stage = Stage, berth = Berthing();
            s.Note("by", stage + " to " + berth);
            try
            {
                s.Step("the Captain waits");
                s.Require((bool)TaskKit.Internal("PlayerWaitingState", "Begin", _wait), "time runs");
                yield return Watch(() => Mode == "Reckoned", 5f);
                s.Equal("Reckoned", Mode, "she is frozen");
                Vector3 from = Ship.Top.position;
                yield return Watch(() => false, 3f);
                s.Check(Stage != "None" && Berthing() == berth, "and goes on to the same berth: " + Stage + ", " + State());
                s.Check((Ship.Top.position - from).magnitude > 5f, "she has moved on " + (Ship.Top.position - from).magnitude.ToString("F0") + " m");

                s.Step("and no longer");
                TaskKit.Internal("PlayerWaitingState", "End", _wait);
                yield return Watch(() => Mode == "Live" || Arrived, 30f);
                s.Check(Mode == "Live" || Arrived, "she is let go: " + State());
                yield return Watch(() => Arrived, 10f);
                s.Check(Arrived || Stage != "None", "and still on her way: " + Stage + ", " + State());

                if (!Arrived)
                {
                    s.Step("and again");
                    s.Require((bool)TaskKit.Internal("PlayerWaitingState", "Begin", _wait), "time runs");
                    yield return Watch(() => Arrived || OrderKind != "Follow", 150f);
                }
            }
            finally
            {
                TaskKit.Internal("PlayerWaitingState", "End", _wait);
            }
            Save(s);
            s.Check(Arrived && (bool)H.Get(Order, "docked") && Fast >= 2, "she is made fast by " + Fast + " lines: " + State());
            s.Check(_leap < 3f, "she never leapt (" + _leap.ToString("F1") + " m further in a frame than she could sail)");
            yield return Until(() => false, 15f);
            s.Check(Fast >= 2 && Ship.Damage.hullDamage < 0.02f && Ship.Body.velocity.magnitude < 0.5f, "and lies quiet, unhurt (" + Ship.Damage.hullDamage.ToString("F2") + ", " + Ship.Body.velocity.magnitude.ToString("F2") + " m/s)");
            yield return s.Screenshot("alongside", new { target = H.Path(Ship.Top.gameObject), distance = 45, elevation = 35, azimuth = 220 });
            Finish(s);
        }
    }

    [Scenario("flotilla.dock_broken_off", "goldrock_dhow_moored", Tags = "flotilla,sailing", Dirties = true)]
    internal sealed class FlotillaDockBrokenOff : DockScenario
    {
        public override string Description => "Phase 6, short: a sanbuq at anchor off Gold Rock weighs to go alongside, and the Captain sails out of reach: she goes back to her anchorage.";
        public override float TimeoutSec => 600f;

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Bring(s, new Vector3(550f, 0f, -550f), 315f);
            if (!Ship.Order(s, "GoTo", 0f, 30, place: "scene:1")) yield break;
            H.Set(Order, "docked", true); // She is to anchor first.
            yield return Routed(s);
            Vector3 berth = (Vector3)TaskKit.Internal("FlotillaSea", "World", (float)Berth.At.X, (float)Berth.At.Z);
            berth.y = Ship.Top.position.y;
            Ship.Put(berth, 315f);
            Time.timeScale = 3f;
            yield return Until(() => Arrived && Anchor.IsSet(), 300f);
            s.Check(Arrived && Anchor.IsSet(), "at anchor: " + State());
            H.Set(Order, "docked", false);
            yield return Until(() => OnHerWay, 120f);
            Time.timeScale = 1f;
            s.Check(OnHerWay, "she has weighed: " + Stage + ", " + State());
            s.Check(!Anchor.IsSet(), "her anchor is up");

            s.Step("the Captain leaves");
            Vector3 to = Ship.Top.position + new Vector3(1f, 0f, -1f).normalized * 1800f;
            to.y = TaskKit.ActiveTopBoat().position.y;
            yield return MoveFlagship(s, to, 135f);
            yield return Until(() => Mode == "Reckoned", 30f);
            yield return s.Cmd("time", new { rate = 8f });
            yield return Until(() => Arrived && Anchor.IsSet() || OrderKind != "GoTo", 120f);
            yield return s.Cmd("time", new { rate = 1f });
            s.Check(Arrived && Anchor.IsSet() && OrderKind == "GoTo", "she lies at anchor again: " + State());
            Finish(s);
        }
    }

    [Scenario("flotilla.moored_far", "at_sea_crewed", Tags = "flotilla,sailing", Dirties = true)]
    internal sealed class FlotillaMooredFar : DockScenario
    {
        public override string Description => "Short: a sanbuq comes in to Gold Rock with the Captain far away and counts as moored; when the Captain comes near she lies at a quay, made fast; and Report Issue has her record.";
        public override float TimeoutSec => 900f;

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return MoveFlagship(s, TaskKit.ActiveTopBoat().position + new Vector3(450f, 0f, -450f), 135f);
            yield return Bring(s, new Vector3(250f, 0f, -250f), 315f);
            if (!Ship.Order(s, "GoTo", 0f, 30, place: "scene:1")) yield break;
            yield return Routed(s);
            Time.timeScale = 3f;
            yield return Until(() => Mode == "Reckoned" || Arrived, 240f);
            Time.timeScale = 1f;
            yield return s.Cmd("time", new { rate = 8f });
            yield return Until(() => Arrived || OrderKind != "GoTo", 180f);
            yield return s.Cmd("time", new { rate = 1f });
            s.Check(Arrived && (bool)H.Get(Order, "moored") && (bool)H.Get(Order, "atPort"), "she counts as moored: " + State());
            s.Equal("moored", Ship.Doing, "what she does");
            s.Check(Fast == 0, "by no line yet");

            s.Step("the Captain comes near");
            Vector3 berth = (Vector3)TaskKit.Internal("FlotillaSea", "World", (float)Berth.At.X, (float)Berth.At.Z), out_ = TaskKit.ActiveTopBoat().position - berth;
            out_.y = 0f;
            Vector3 to = berth + out_.normalized * 260f;
            to.y = TaskKit.ActiveTopBoat().position.y;
            yield return MoveFlagship(s, to, 135f);
            yield return Until(() => (bool)H.Get(Order, "docked") || !(bool)H.Get(Order, "moored"), 120f);
            Save(s);
            s.Check((bool)H.Get(Order, "docked") && Fast >= 2, "she lies at a quay by " + Fast + " lines: " + State());
            s.Check(!Anchor.IsSet(), "her anchor is stowed");
            Vector3 put = Ship.Top.position;
            yield return Until(() => !Ship.Body.isKinematic, 60f);
            yield return Until(() => false, 20f);
            s.Check(Fast >= 2 && Ship.Damage.hullDamage < 0.02f && Ship.Body.velocity.magnitude < 0.5f && Mathf.Abs(Ship.Heel) < 10f, "and stays there quiet, unhurt: " + State());
            s.Note("moved", (Ship.Top.position - put).ToString("F1"));
            yield return s.Screenshot("alongside", new { target = H.Path(Ship.Top.gameObject), distance = 45, elevation = 35, azimuth = 220 });

            s.Step("the report");
            string path = null;
            yield return BlackBoxKit.Write(s, "flotilla scenario", p => path = p);
            using (var zip = System.IO.Compression.ZipFile.OpenRead(path))
            {
                string Read(System.IO.Compression.ZipArchiveEntry e)
                {
                    using (var reader = new System.IO.StreamReader(e.Open())) return reader.ReadToEnd();
                }
                var hers = zip.Entries.FirstOrDefault(e => e.FullName.StartsWith(BlackBoxKit.Ours + "flotilla/") && e.FullName.EndsWith(".jsonl"));
                s.Check(hers != null, "her record is in it");
                var lines = hers == null ? new string[0] : Read(hers).Split('\n').Where(l => l.Length > 0).ToArray();
                s.Note("record", lines.Length + " lines");
                s.Check(lines.Length > 0 && lines[0].StartsWith("{\"k\":\"hdr\""), "it starts with her header");
                s.Check(lines.Any(l => l.Contains("\"md\":\"Live\"")) && lines.Any(l => l.Contains("\"md\":\"Reckoned\"")), "with snapshots near and far");
                s.Check(lines.Any(l => l.Contains("set down alongside")), "and what befell her");
                s.Check(lines.All(l => { try { Core.Json.JsonData.Parse(l); return true; } catch { return false; } }), "every line is JSON");
                string summary = Read(zip.GetEntry(BlackBoxKit.Ours + "summary.txt"));
                s.Check(summary.Contains(Ship.Key) && summary.Contains("order: "), "the summary lists her");
                s.Note("summary", summary.Substring(Mathf.Max(0, summary.IndexOf("flotilla ("))).Split('\n').Take(8).ToArray());
            }
            Finish(s);
        }
    }

    internal abstract class DocksElsewhere : DockScenario
    {
        public override float TimeoutSec => 900f;
        protected abstract string Boat { get; }
        protected abstract string Port { get; }

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Bring(s, new Vector3(250f, 0f, -250f), 135f, Boat);
            Touched = Ship.Top.gameObject.AddComponent<TouchCounter>();
            s.Step("there");
            if (!Ship.Order(s, "GoTo", 0f, 30, place: Port)) yield break;
            yield return Routed(s);
            // Over the sea in one go, to where she means to anchor, and the Captain beside her.
            Vector3 berth = (Vector3)TaskKit.Internal("FlotillaSea", "World", (float)Berth.At.X, (float)Berth.At.Z);
            var port = ((IslandHorizon)H.CallStatic("SailwindVirtualCrew.IslandNaming", "FindByKey", Port)).transform.position;
            Vector3 out_ = berth - port;
            out_.y = 0f;
            Vector3 to = berth + out_.normalized * 220f;
            to.y = TaskKit.ActiveTopBoat().position.y;
            float y = Ship.Top.position.y;
            SeaPoint at = Berth.At;
            yield return MoveFlagship(s, to, 135f);
            berth = (Vector3)TaskKit.Internal("FlotillaSea", "World", (float)at.X, (float)at.Z) + out_.normalized * 70f;
            berth.y = y;
            Ship.Put(berth, 0f);
            yield return s.Seconds(5f);
            s.Step("in");
            yield return In(s);
            Finish(s);
        }
    }

    [Scenario("flotilla.docks_fort", "at_sea_crewed", Tags = "flotilla,sailing", Dirties = true)]
    internal sealed class FlotillaDocksFort : DocksElsewhere
    {
        public override string Description => "Phase 6, short: a brig is brought off Fort Aestrin and goes alongside there.";
        protected override string Boat => "BOAT medi medium (50)";
        protected override string Port => "scene:15";
    }

    [Scenario("flotilla.docks_large", "at_sea_crewed", Tags = "flotilla,sailing", Dirties = true)]
    internal sealed class FlotillaDocksLarge : DocksElsewhere
    {
        public override string Description => "Phase 6, short: a jong is brought off New Port and goes alongside there.";
        protected override string Boat => "BOAT junk large (70)";
        protected override string Port => "scene:12";
    }

    /// <summary>Notes what her hull meets, her own parts and the water apart.</summary>
    internal sealed class TouchCounter : MonoBehaviour
    {
        internal readonly List<string> Others = new List<string>();

        internal void Forget() => Others.Clear();

        private void OnCollisionStay(Collision c) => OnCollisionEnter(c);

        private void OnCollisionEnter(Collision c)
        {
            if (c.transform.IsChildOf(transform) || Others.Count >= 8) return;
            string name = c.collider.name + " of " + c.transform.root.name;
            if (Others.Any(o => o.StartsWith(name))) return;
            var at = c.GetContact(0);
            Others.Add(name + " (her " + at.thisCollider.name + ", " + transform.InverseTransformPoint(at.point).ToString("F1") + " aboard, " + at.point.y.ToString("F1") + " high, frame " + Time.frameCount + ", " + c.relativeVelocity.magnitude.ToString("F1") + " m/s)");
        }
    }
}
