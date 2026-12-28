using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // A ship that finds no berth anchors where she can still trade (docs/flotilla/trading-anchorage.md).

    [Scenario("flotilla.trading_anchorage", "goldrock_dhow_moored", Tags = "flotilla,sailing,cargo", Dirties = true)]
    internal class FlotillaTradingAnchorage : DockScenario
    {
        public override string Description => "Short: at Gold Rock, where the flagship is made fast, every quay berth is taken. A sanbuq told to follow finds none she can get to, and creeps instead to an anchorage near the trader, where she lets go without touching anything. Reckoned from her anchor, her crew can reach the trader.";
        public override float TimeoutSec => 900f;

        // Whether her crew can get ashore anywhere, and the ship.
        protected virtual bool Landings => true;
        protected virtual string Boat => "BOAT dhow medium (20)";
        protected virtual Vector3 From => new Vector3(250f, 0f, -250f);

        private static bool NoLandings(ref List<Vector3> __result)
        {
            __result = new List<Vector3>();
            return false;
        }

        private const BindingFlags Statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly Assembly Mod = typeof(VirtualCrewManager).Assembly;
        private static Type ModType(string name) => Mod.GetType("SailwindVirtualCrew." + name);
        private static MethodInfo Method(string type, string name, params Type[] args) => ModType(type).GetMethod(name, Statics, null, args, null);

        private static List<MooredVessel> Taken => (List<MooredVessel>)ModType("FlotillaService").GetField("HarnessTaken", Statics).GetValue(null);
        private static bool NavMeshReady => (bool)ModType("ShoreNavMesh").GetProperty("IsReady", Statics).GetValue(null, null);

        private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        public override IEnumerator Run(ScenarioContext s)
        {
            var barred = new HarmonyLib.Harmony("vc.harness.no_landings");
            if (!Landings)
                barred.Patch(Method("ShoreNavMesh", "LandingsNear", typeof(Vector3), typeof(float), typeof(Vector3), typeof(Func<Vector3, bool>)),
                    prefix: new HarmonyLib.HarmonyMethod(typeof(FlotillaTradingAnchorage).GetMethod(nameof(NoLandings), Statics)));
            try
            {
                var steps = Steps(s);
                while (steps.MoveNext()) yield return steps.Current;
            }
            finally
            {
                barred.UnpatchSelf();
                Taken.Clear();
                GameState.currentShipyard = null;
                Time.timeScale = 1f;
            }
        }

        private IEnumerator Steps(ScenarioContext s)
        {
            yield return Bring(s, From, 315f, Boat);
            Touched = Ship.Top.gameObject.AddComponent<TouchCounter>();
            var flagship = TaskKit.ActiveTopBoat();
            s.Require(flagship.GetComponent<BoatMooringRopes>().ropes.Any(r => r && r.IsMoored()), "the flagship is made fast");
            PortDude dude = TaskKit.NearestPortDude(flagship.position, out float off);
            s.Require(dude != null && off < 150f, "the trader is " + off.ToString("F0") + " m from the flagship");
            yield return s.WaitUntil(() => NavMeshReady, 120f, "her crew have looked the shore over (NavMesh)");

            s.Step("the berths are full");
            // Offshore, so she lies out from the quays rather than onto them.
            float from = Mathf.Repeat(Mathf.Atan2(dude.transform.position.x - flagship.position.x, dude.transform.position.z - flagship.position.z) * Mathf.Rad2Deg, 360f);
            yield return s.Cmd("wind", new { from, speed = 5f });
            Taken.Clear();
            foreach (var dock in ((IEnumerable)TaskKit.Internal("MooringLocator", "KnownDocks")).Cast<Component>())
            {
                if (!dock || !dock.gameObject.activeInHierarchy || dock.GetComponentInParent<BoatMooringRopes>() || Flat(dock.transform.position, dude.transform.position) > 400f) continue;
                Vector3 p = dock.transform.position;
                // Wide enough that no gap between two of them is a berth.
                Taken.Add(new MooredVessel { X = p.x, Z = p.z, Heading = 0f, HalfLength = 12f, HalfWidth = 12f });
            }
            s.Require(Taken.Count > 0, "bollards to fill");
            s.Note("taken", Taken.Count + " bollards stood on by make-believe hulls; wind from " + from.ToString("F0"));

            s.Step("she follows in");
            if (!Ship.Order(s, "Follow", 0f, 30)) yield break;
            Time.timeScale = 3f;
            yield return Until(() => (bool)H.Get(Order, "berths"), 20f);
            s.Check((bool)H.Get(Order, "berths"), "she is to berth where the flagship does: " + H.Get(Order, "placeKey"));
            bool crept = false;
            yield return Until(() => { crept |= Stage == "Creeping"; return Arrived || OrderKind != "Follow"; }, 600f);
            Time.timeScale = 1f;
            Save(s);
            if (Landings) s.Check(crept, "she crept somewhere");
            s.Check(Arrived && Anchor.IsSet() && !(bool)H.Get(Order, "docked"), "she lies at anchor: " + State());
            s.Check(H.Get(Ship.Captain, "_trading") != null == Landings, Landings ? "at a trading anchorage, not just where she lay" : "where she lay, not at a trading anchorage");
            s.Check(Touched.Others.Count == 0, "nothing touched on the way: " + string.Join(", ", Touched.Others.ToArray()));
            if (!Anchor.IsSet()) yield break;
            var window = UnityEngine.Object.FindObjectOfType<FlotillaWindow>();
            foreach (var w in UnityEngine.Object.FindObjectsOfType<SailwindVirtualCrew.UI.KitWindow>())
                H.Call(w, "SetVisible", w == window);
            window.SetPosition(300f, 20f, 680f);
            H.Set("SailwindVirtualCrew.WindowLayoutUtility._modLayerVisible", true);
            yield return s.Seconds(1f);
            s.Check((bool)H.Get(Ship.Captain, "MayComeAlongside"), "she may be told to come alongside");
            yield return s.Screenshot("window", new { ui = true });
            H.Call(window, "SetVisible", false);

            s.Step("the flagship in a shipyard");
            // The game hauls in every anchor meanwhile.
            Vector3 lay = Anchor.transform.position;
            GameState.currentShipyard = Resources.FindObjectsOfTypeAll<Shipyard>().First();
            yield return Until(() => !Anchor.IsSet(), 6f);
            s.Check(Anchor.IsSet() && Anchor.GetRopeLength() > 0.01f && Flat(Anchor.transform.position, lay) < 2f, "she keeps her anchor: " + State());
            GameState.currentShipyard = null;
            yield return s.Seconds(1f);
            if (!Landings)
            {
                Finish(s);
                yield break;
            }

            s.Step("within reach of the trader");
            Vector3 anchor = Anchor.transform.position;
            float toTrader = Flat(anchor, dude.transform.position);
            s.Check(toTrader <= 150f, "her anchor is " + toTrader.ToString("F0") + " m from the trader");
            var landingArgs = new object[] { anchor, dude.transform.position, 40f, null };
            bool landed = (bool)Method("ShoreNavMesh", "TryFindLanding", typeof(Vector3), typeof(Vector3), typeof(float), typeof(Vector3).MakeByRefType()).Invoke(null, landingArgs);
            Vector3 landing = landed ? (Vector3)landingArgs[3] : Vector3.zero;
            s.Check(landed, "a landing " + (landed ? Flat(anchor, landing).ToString("F0") + " m from it" : "nowhere near it"));
            if (landed) s.Note("her middle", Flat(Ship.Top.position, landing).ToString("F0") + " m from the landing; the anchor " + Flat(anchor, landing).ToString("F0") + " m");
            yield return s.Screenshot("from-above", new { target = H.Path(Ship.Top.gameObject), distance = 110, elevation = 85, azimuth = 0 });
            yield return s.Screenshot("at-anchor", new { target = H.Path(Ship.Top.gameObject), distance = 50, elevation = 30, azimuth = 200 });

            s.Step("her crew can trade from there");
            object boat = TaskKit.Internal("CrewBoatContextResolver", "ResolveFor", Ship.Top);
            s.Require(boat != null, "her deck is known");
            var working = (IDisposable)Method("CrewBoatContextResolver", "For", ModType("CrewBoatContext")).Invoke(null, new[] { boat });
            bool held, nearTrader, routed;
            object route;
            try
            {
                held = (bool)TaskKit.Internal("ShoreRoute", "IsBoatHeld");
                var dudeArgs = new object[] { null };
                nearTrader = (bool)Method("SupercargoTradeService", "TryFindNearestPortDude", typeof(PortDude).MakeByRefType()).Invoke(null, dudeArgs);
                var routeArgs = new object[] { Ship.Top.position, null, null, false, true };
                routed = (bool)Method("ShoreRoute", "TryFind", typeof(Vector3), ModType("ShoreRoute").MakeByRefType(), typeof(Crewman), typeof(bool), typeof(bool)).Invoke(null, routeArgs);
                route = routeArgs[1];
            }
            finally
            {
                working.Dispose();
            }
            s.Check(held, "she counts as held");
            s.Check(nearTrader, "the trader is near enough, from her anchor");
            s.Check(routed, "her crew have a way ashore");
            if (route != null)
            {
                var deck = (Vector3)H.Get(route, "BoatAnchorWorld");
                var ashore = (Vector3)H.Get(route, "DockWorld");
                s.Note("way ashore", H.Get(route, "Label") + ", a " + Vector3.Distance(deck, ashore).ToString("F0") + " m jump from her deck");
            }

            s.Step("the flagship casts off in the yard");
            GameState.currentShipyard = Resources.FindObjectsOfTypeAll<Shipyard>().First();
            foreach (var r in flagship.GetComponent<BoatMooringRopes>().ropes.Where(r => r && r.IsMoored())) r.Unmoor();
            yield return Until(() => !(bool)H.Get(Order, "berths"), 5f);
            GameState.currentShipyard = null;
            float left = Time.time;
            Vector3 from0 = flagship.position;
            yield return Until(() => !(bool)H.Get(Order, "berths"), 45f);
            float took = Time.time - left, went = Flat(flagship.position, from0);
            s.Check(!(bool)H.Get(Order, "berths") && (took > 20f || went > 45f), "the flagship counts as gone after " + took.ToString("F0") + " s and " + went.ToString("F0") + " m, not at once");
            Finish(s);
        }
    }

    [Scenario("flotilla.anchors_where_she_lies", "goldrock_dhow_moored", Tags = "flotilla,sailing", Dirties = true)]
    internal sealed class FlotillaAnchorsWhereSheLies : FlotillaTradingAnchorage
    {
        public override string Description => "As flotilla.trading_anchorage, but nowhere her crew could get ashore either: the brig lets go where she lies, holds, and keeps her anchor while the flagship is in a shipyard.";
        protected override bool Landings => false;
        protected override string Boat => "BOAT medi medium (50)";
        // Nearer in, her bow is put down on the ledge off the port.
        protected override Vector3 From => new Vector3(330f, 0f, -330f);
    }

    [Scenario("flotilla.goto_no_docks", "at_sea_crewed", Tags = "flotilla,sailing", Dirties = true)]
    internal sealed class FlotillaGoToNoDocks : VoyageScenario
    {
        public override string Description => "Short: a sanbuq is sent to the nearest island without docks and put down a little way off the place she chose, in sight; the game sails her there and she anchors, and her anchor holds.";
        public override float TimeoutSec => 600f;

        private static IEnumerable<string> WithoutDocks(Vector3 from) => UnityEngine.Object.FindObjectsOfType<IslandHorizon>()
            .Where(i => i.islandIndex > 0).OrderBy(i => (i.transform.position - from).sqrMagnitude).Select(i => "scene:" + i.islandIndex)
            .Where(k => TaskKit.Internal("IslandNaming", "FindByKey", k) != null && !(bool)TaskKit.Internal("FlotillaPorts", "HasDocks", k));

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Bring(s, new Vector3(250f, 0f, -250f), 315f);

            s.Step("sent");
            string place = null;
            foreach (string key in WithoutDocks(Ship.Top.position).Take(5).ToList())
            {
                if (!Ship.Order(s, "GoTo", 0f, 30, place: key)) continue;
                yield return Until(() => Route != null || OrderKind == "Stop", 60f);
                if (Route == null || !Berth.Anchors) continue;
                place = key;
                break;
            }
            s.Require(place != null, "an island without docks that she can anchor at");
            var island = (IslandHorizon)TaskKit.Internal("IslandNaming", "FindByKey", place);
            s.Note("place", place + " " + island.name + ", " + (Route.Left / 1000).ToString("F1") + " km, " + Berth.Depth.ToString("F1") + " m deep");

            s.Step("the last of the way");
            Vector3 World(SeaPoint p) => (Vector3)TaskKit.Internal("FlotillaSea", "World", (float)p.X, (float)p.Z);
            // Along her route: the water there is known to be open.
            int legs = Route.Legs.Count;
            Vector3 corner = legs > 1 ? World(Route.Legs[legs - 2].To) : Ship.Top.position;
            Vector3 back = corner - World(Berth.At);
            back.y = 0f;
            float length = back.magnitude;
            back.Normalize();
            s.Note("last leg", length.ToString("F0") + " m, +-" + Route.Legs[legs - 1].HalfWidth.ToString("F0"));
            float y = TaskKit.ActiveTopBoat().position.y, hers = Ship.Top.position.y;
            float inward = Quaternion.LookRotation(-back).eulerAngles.y;
            Vector3 to = World(Berth.At) + back * 480f;
            to.y = y;
            yield return MoveFlagship(s, to, inward + 180f);
            yield return s.Cmd("wind", new { from = inward + 90f, speed = 6f });
            to = World(Berth.At) + back * Mathf.Min(length, 260f);
            to.y = hers;
            Ship.Put(to, inward);

            s.Step("stopped on the way");
            // As if no clear water were ahead of her: she lies there, but that is not where she was sent.
            H.Set(Ship.Captain, "_stuck", true);
            H.Set(Ship.Captain, "_stuckUntil", float.MaxValue);
            H.Call(Ship.Captain, "Lie", new object[] { null });
            Time.timeScale = 3f;
            yield return Until(() => H.Get(Ship.Captain, "_station") != null && (int)H.Get(H.Get(Ship.Captain, "Sails"), "SailsSet") == 0, 60f);
            s.Check(H.Get(Ship.Captain, "_station") != null, "she keeps her place: " + State());
            yield return Until(() => false, 5f);
            s.Check(!Arrived && (float)H.Get(Ship.Captain, "_dropSince") < 0f, "and neither lets go her anchor nor counts as arrived: " + State());
            H.Set(Ship.Captain, "_stuckUntil", 0f);

            s.Step("and there");
            Time.timeScale = 3f;
            yield return Until(() => Arrived || OrderKind != "GoTo", 400f);
            s.Check(Arrived && Anchor.IsSet(), "she anchors by herself: " + State());
            s.Equal("Live", Mode, "with the game sailing her");
            s.Check(AnchorOff() < 40f, "near the place chosen (" + AnchorOff().ToString("F0") + " m)");
            yield return Until(() => false, 15f);
            Time.timeScale = 1f;
            Save(s);
            s.Check(Anchor.IsSet() && AnchorOff() < 40f && Ship.Damage.hullDamage < 0.05f, "and stays there unhurt (" + Ship.Damage.hullDamage.ToString("F2") + "): " + State());
            yield return s.Screenshot("at-anchor", new { target = H.Path(Ship.Top.gameObject), distance = 70, elevation = 30, azimuth = 200 });
            Finish(s);
        }
    }
}
