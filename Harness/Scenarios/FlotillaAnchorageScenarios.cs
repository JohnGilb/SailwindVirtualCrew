using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // A ship that finds no berth anchors where she can still trade (docs/flotilla/trading-anchorage.md).

    [Scenario("flotilla.trading_anchorage", "goldrock_dhow_moored", Tags = "flotilla,sailing,cargo", Dirties = true)]
    internal sealed class FlotillaTradingAnchorage : DockScenario
    {
        public override string Description => "Short: at Gold Rock, where the flagship is made fast, every quay berth is taken. A sanbuq told to follow finds none she can get to, and creeps instead to an anchorage near the trader, where she lets go without touching anything. Reckoned from her anchor, her crew can reach the trader.";
        public override float TimeoutSec => 900f;

        private const BindingFlags Statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly Assembly Mod = typeof(VirtualCrewManager).Assembly;
        private static Type ModType(string name) => Mod.GetType("SailwindVirtualCrew." + name);
        private static MethodInfo Method(string type, string name, params Type[] args) => ModType(type).GetMethod(name, Statics, null, args, null);

        private static List<MooredVessel> Taken => (List<MooredVessel>)ModType("FlotillaService").GetField("HarnessTaken", Statics).GetValue(null);
        private static bool NavMeshReady => (bool)ModType("ShoreNavMesh").GetProperty("IsReady", Statics).GetValue(null, null);

        private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Bring(s, new Vector3(250f, 0f, -250f), 315f);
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
                Taken.Add(new MooredVessel { X = p.x, Z = p.z, Heading = 0f, HalfLength = 7f, HalfWidth = 7f });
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
            s.Check(crept, "she crept somewhere");
            s.Check(Arrived && Anchor.IsSet() && !(bool)H.Get(Order, "docked"), "she lies at anchor: " + State());
            s.Check(H.Get(Ship.Captain, "_trading") != null, "at a trading anchorage, not just where she lay");
            s.Check(Touched.Others.Count == 0, "nothing touched on the way: " + string.Join(", ", Touched.Others.ToArray()));
            if (!Anchor.IsSet()) yield break;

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
            Taken.Clear();
            Finish(s);
        }
    }
}
