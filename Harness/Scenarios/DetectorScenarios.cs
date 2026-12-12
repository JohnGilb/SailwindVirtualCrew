using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>Crew speech, phase 7: the detectors (docs/CrewLinesCatalogue.md "Suggested order" step 4).</summary>
    [Scenario("speech.detectors", "at_sea_crewed", Tags = "chatter", Dirties = true)]
    public sealed class DetectorsScenario : Scenario
    {
        public override string Description => "The detectors make the crew speak: the pilot calls a large and a small turn in compass words; water in the bilge is noticed only by crew on the lowest deck; a sale session adds up sales at another port and is talked over on departure, with each crewman's own payout; a storm moved onto the ship is noticed; the Captain in the water beside the ship is spotted.";
        public override float TimeoutSec => 180f;

        private static bool Command(string method, params object[] args)
        {
            Type commands = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.CrewCommands", true);
            MethodInfo m = commands.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).First(x => x.Name == method && x.GetParameters().Length == args.Length);
            return (bool)m.Invoke(null, args);
        }

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("set up");
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", true);
            TaskKit.Internal("ChatterSystem", "ResetGate");
            yield return s.WaitUntil(() => (bool)TaskKit.Internal("AnimaleseBank", "IsReady", "light"), 15f, "voice samples loaded");
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            yield return s.Seconds(3f);
            string seen = TaskKit.Internal("ShipWatch", "Describe") as string;
            s.Note("detectors", seen);
            s.Check(seen != null && seen.Contains("wind") && seen.Contains("bilge"), "the detectors read the game");

            // ------------------------------------------------------------ the pilot's turns
            s.Step("pilot calls turns");
            if (mgr.ActivePilotTask != null) mgr.StopPilot();
            Crewman pilot = null;
            yield return s.ReadyCrew(ShipRole.Pilot, c => pilot = c);
            s.Check(Command("PostPilot", CommandSource.Harness, pilot), "pilot posted");
            yield return s.Seconds(1f);
            object ap = Services.Get("Autopilot");
            float heading = (float)Services.Call(ap, "GetCurrentHeading");
            s.Check(Command("SetHeading", CommandSource.Harness, heading), "heading held");
            yield return s.WaitUntil(() => Services.Read(ap, "steeringWheel") as UnityEngine.Object != null, 20f, "helm found");
            s.Check(Command("EngageAutopilot", CommandSource.Harness), "autopilot engaged");
            yield return s.Seconds(2f);

            TaskKit.Internal("ChatterSystem", "ResetGate");
            long mark = s.TraceMark();
            s.Check(Command("SetHeading", CommandSource.Harness, heading + 45f), "heading changed four points");
            yield return s.WaitUntil(() => Spoke(s, mark, "bark.helm.large_turn").Any(), 5f, "the pilot calls a large turn");
            var large = Spoke(s, mark, "bark.helm.large_turn").FirstOrDefault();
            if (large != null)
            {
                s.Note("large", large["text"]);
                s.Equal(pilot.Name, Data(large)["Name"] as string, "the pilot says it");
                string compass = CompassWords.Point16(heading + 45f + 90f);
                string lt = ((string)large["text"]).ToLowerInvariant();
                s.Check(lt.Contains(compass) || lt.Contains("gybing") || lt.Contains("about"),
                    "names the new heading (" + compass + ")");
            }

            TaskKit.Internal("ChatterSystem", "ResetGate");
            mark = s.TraceMark();
            s.Check(Command("SetHeading", CommandSource.Harness, heading + 45f + 11.25f), "heading changed one point");
            yield return s.WaitUntil(() => Spoke(s, mark, "bark.helm.small_turn").Any(), 5f, "the pilot calls a small turn");
            var small = Spoke(s, mark, "bark.helm.small_turn").FirstOrDefault();
            if (small != null)
            {
                s.Note("small", small["text"]);
                string t = ((string)small["text"]).ToLowerInvariant();
                s.Check(t.Contains("a point") || t.Contains("gybing") || t.Contains("about"), "said in points");
            }
            s.Check(Command("SetHeading", CommandSource.Harness, heading), "heading back");

            // ------------------------------------------------------------ bilge
            s.Step("water in the bilge");
            yield return s.Seconds(8f);
            TaskKit.Internal("ChatterSystem", "ResetGate");
            var lowest = mgr.Crew.Where(c => (bool)TaskKit.Internal("ChatterSystem", "CanTalk", c)).ToDictionary(c => c.Name, c => IsLowest(c));
            s.Note("lowest deck", lowest.Select(kv => kv.Key + (kv.Value ? " (lowest)" : "")).ToList());
            var top = CrewBoatContextResolverTop();
            var damage = top ? top.GetComponent<BoatDamage>() : null;
            s.Require(damage != null, "the boat has a BoatDamage");
            mark = s.TraceMark();
            damage.waterLevel = 0.3f;
            yield return s.WaitUntil(() => Spoke(s, mark, "react.bilge").Any() || !lowest.Values.Any(v => v), 10f, "someone on the lowest deck notices (or nobody is down there)");
            var bilge = Spoke(s, mark, "react.bilge").ToList();
            s.Note("bilge", bilge.Select(r => r["text"]).ToList());
            if (lowest.Values.Any(v => v))
                s.Check(bilge.Count > 0, "the bilge is noticed");
            s.Check(bilge.All(r => lowest.TryGetValue(Data(r)["Name"] as string ?? "", out bool low) && low), "only crew on the lowest deck mention it");
            damage.waterLevel = 0f;

            // ------------------------------------------------------------ the sale session
            s.Step("sale session");
            yield return s.Seconds(6f);
            TaskKit.Internal("ChatterSystem", "ResetGate");
            s.Equal("none", TaskKit.Internal("ShipWatch", "SimulateSale", "Neverdin", "Neverdin", 50, 2) as string, "sold where bought: no session");
            // With the trade screen open, as real sales are: the crew may not talk, but the sales must count.
            EconomyUI.instance.uiActive = true;
            TaskKit.Internal("ShipWatch", "SimulateSale", "Gold Rock City", "Neverdin", 120, 2);
            string session = TaskKit.Internal("ShipWatch", "SimulateSale", "Gold Rock City", "Neverdin", 40, 2) as string;
            s.Equal("Neverdin: 2 sales, profit 160", session, "two sales add up");
            mark = s.TraceMark();
            TaskKit.Internal("ShipWatch", "OnDeparting");
            yield return s.Seconds(2f);
            s.Check(!Spoke(s, mark, "react.sale").Any(), "the total is held while the trade screen is open");
            EconomyUI.instance.uiActive = false;
            yield return s.WaitUntil(() => Spoke(s, mark, "react.sale").Any(), 5f, "the profit is announced");
            var sale = Spoke(s, mark, "react.sale").FirstOrDefault();
            if (sale != null)
            {
                s.Note("sale", sale["text"]);
                s.Check(((string)sale["text"]).Contains("160 Crowns"), "the total, in the coin");
            }
            yield return s.WaitUntil(() => Spoke(s, mark, "react.sale.reply").Any(), 15f, "crew talk about their own share");
            s.Note("payouts", Spoke(s, mark, "react.sale.reply").Select(r => r["text"]).ToList());
            s.Check((TaskKit.Internal("ShipWatch", "SimulateSale", "x", "x", 1, 2) as string) == "none", "the session closed");

            // ------------------------------------------------------------ a storm
            s.Step("storm on the ship");
            yield return s.Seconds(8f);
            TaskKit.Internal("ChatterSystem", "ResetGate");
            var world = CrewBoatContextResolverWorld();
            var storm = WeatherStorms.instance != null ? WeatherStorms.instance.GetCurrentStorm() : null;
            if (storm == null || !world)
                s.Note("storm", "no storm object to move; skipped");
            else
            {
                Vector3 was = storm.transform.position;
                bool wasActive = storm.active;
                mark = s.TraceMark();
                storm.active = true;
                storm.transform.position = world.position;
                yield return s.WaitUntil(() => Spoke(s, mark, "react.storm_in").Any(), 10f, "someone notices the storm");
                s.Note("storm", Spoke(s, mark, "react.storm_in").Select(r => r["text"]).FirstOrDefault());
                s.Note("detectors in storm", TaskKit.Internal("ShipWatch", "Describe"));
                storm.transform.position = was;
                storm.active = wasActive;
            }

            // ------------------------------------------------------------ overboard
            s.Step("Captain overboard");
            yield return s.Seconds(8f);
            TaskKit.Internal("ChatterSystem", "ResetGate");
            if (!world)
                s.Note("overboard", "no boat; skipped");
            else
            {
                mark = s.TraceMark();
                // Open water off the side: the first of four directions with no part of the ship under it.
                Vector3 beside = world.position + world.right * 14f;
                foreach (var dir in new[] { world.right, -world.right, world.forward, -world.forward })
                {
                    Vector3 p = world.position + dir * 14f;
                    bool overShip = Physics.Raycast(p + Vector3.up * 30f, Vector3.down, out var hit, 60f, ~0, QueryTriggerInteraction.Ignore)
                        && hit.collider.transform.root == world.root;
                    if (!overShip) { beside = p; break; }
                }
                // At the waterline (the boat root floats there; the floating origin moves sea level off y = 0).
                beside.y = world.position.y;
                yield return s.Cmd("teleport", new { position = beside });
                for (int i = 0; i < 25 && !PlayerSwimming.swimming; i++)
                    yield return s.Seconds(0.2f);
                s.Note("swimming", PlayerSwimming.swimming);
                s.Note("detectors overboard", TaskKit.Internal("ShipWatch", "Describe"));
                yield return s.Seconds(1.2f);
                s.Note("detectors swimming", TaskKit.Internal("ShipWatch", "Describe"));
                if (PlayerSwimming.swimming)
                {
                    yield return s.WaitUntil(() => Spoke(s, mark, "react.player_overboard").Any(), 6f, "the crew spot the Captain in the water");
                    s.Note("overboard", Spoke(s, mark, "react.player_overboard").Select(r => r["text"]).FirstOrDefault());
                }
                else
                    s.Note("overboard", "the teleport didn't leave the player swimming; skipped");
            }
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", false);
        }

        private static bool IsLowest(Crewman c)
        {
            return (bool)TaskKit.Internal("ShipWatch", "OnLowestDeck", c);
        }

        private static Transform CrewBoatContextResolverTop() => TaskKit.Internal("CrewBoatContextResolver", "GetActiveTopBoat") as Transform;
        private static Transform CrewBoatContextResolverWorld() => TaskKit.Internal("CrewBoatContextResolver", "GetActiveWorldBoat") as Transform;

        private static IEnumerable<Dictionary<string, object>> Spoke(ScenarioContext s, long mark, string reason) =>
            s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke") && Equals(Data(r)["Reason"], reason));

        private static Dictionary<string, object> Data(Dictionary<string, object> r) =>
            r.TryGetValue("data", out var d) ? d as Dictionary<string, object> ?? new Dictionary<string, object>() : new Dictionary<string, object>();
    }
}
