using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// Crew API 1.1, for a charting mod: the navigator's readings, chart and dead reckoning (CrewNavigator) and the
    /// pilot's orders (CrewPilot), read back and announced by their events.
    /// </summary>
    [Scenario("api.navigator_pilot", "at_sea_crewed", Tags = "api,navigation", Dirties = true)]
    public sealed class ApiNavigatorPilotScenario : Scenario
    {
        public override string Description => "Crew API 1.1: a fix and a chip log reading reach CrewNavigatorReading, start and extend a reckoning chain (CrewNavigatorRecordsChanged) and set CrewNavigator.Position; an island sight and a strike show in CrewNavigator.Island and its events; heading, wind angle and destination orders show in CrewPilot.Order and CrewPilotOrderChanged.";
        public override float TimeoutSec => 180f;

        private const string IslandKey = "scenario:api_island";

        private static bool Invoke(string method, params object[] args)
        {
            Type commands = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.CrewCommands", true);
            MethodInfo m = commands.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).First(x => x.Name == method && x.GetParameters().Length == args.Length);
            return (bool)m.Invoke(null, args);
        }

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Check(VirtualCrewApi.ApiVersion >= new Version(1, 1), "API version " + VirtualCrewApi.ApiVersion);
            var readings = new List<CrewNavigatorReading>();
            var records = new List<CrewNavigatorRecordsChanged>();
            var orders = new List<CrewPilotOrderChanged>();
            var subs = new List<IDisposable>
            {
                VirtualCrewApi.Events.Subscribe<CrewNavigatorReading>(readings.Add),
                VirtualCrewApi.Events.Subscribe<CrewNavigatorRecordsChanged>(records.Add),
                VirtualCrewApi.Events.Subscribe<CrewPilotOrderChanged>(orders.Add),
            };
            try
            {
                s.Step("a fix at sea");
                yield return s.Cmd("time", new { globalHour = 10f });
                mgr.CancelBoardTasks<NavigateTask>("scenario setup");
                int day = GameState.day;
                const float lat = 31.25f, lon = -1.5f;
                mgr.RecordNavigationResult(new NavigationResult(NavigationMethod.Chronocompass, day, 12f, true, lat, true, lon) { TakerClaimedIntelligence = 3 });
                var fix = readings.LastOrDefault();
                s.Require(fix != null, "CrewNavigatorReading for the fix");
                s.Check(fix.Instrument == NavigatorInstrument.Chronocompass && fix.HasLatitude && fix.HasLongitude
                    && Math.Abs(fix.Latitude - lat) < 1e-3 && Math.Abs(fix.Longitude - lon) < 1e-3, "the fix as read (" + fix.Latitude + ", " + fix.Longitude + ")");
                s.Check(fix.At.Value > 0 && fix.IslandKey == null, "dated (" + fix.At + "), no island at sea");
                s.Check(Math.Abs(fix.ErrorDegrees - 0.75) < 1e-4, "the fix is good to ±0.75° by its taker's claimed Intelligence 3 (" + fix.ErrorDegrees + ")");
                var started = records.LastOrDefault(r => r.Change == NavigatorRecordChange.ReckoningStarted);
                s.Check(started != null && started.ChainId != 0, "a reckoning chain started from the fix (" + string.Join(", ", records.Select(r => r.Change.ToString()).ToArray()) + ")");
                var pos = CrewNavigator.Position();
                s.Require(pos != null, "CrewNavigator.Position()");
                s.Check(Math.Abs(pos.Latitude - lat) < 1e-3 && Math.Abs(pos.Longitude - lon) < 1e-3, "position at the fix (" + pos.Latitude + ", " + pos.Longitude + ", reckoned " + pos.Reckoned + ")");
                s.Check(!pos.Reckoned && Math.Abs(pos.ErrorDegrees - 0.75) < 1e-4, "a plain fix has its error too (±" + pos.ErrorDegrees + ")");
                s.Check(CrewNavigator.Track().Any(d => d.HasLatitude && d.HasLongitude), "the track has the day");

                s.Step("a chip log reading");
                // The fixture's clock stands still: move it on an hour so the leg has time to run.
                yield return s.Cmd("time", new { globalHour = 11f });
                yield return s.Seconds(1f);
                bool compass = (bool)typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.DeadReckoningService", true)
                    .GetMethod("HasHeadingInstrument", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
                s.Note("compassAboard", compass);
                int recordsBefore = records.Count;
                mgr.RecordNavigationResult(NavigationResult.Speed(day, 12.5f, 5f, false));
                s.Check(readings.Last().Instrument == NavigatorInstrument.ChipLog && readings.Last().HasSpeed && Math.Abs(readings.Last().Knots - 5) < 1e-3, "CrewNavigatorReading for the chip log, 5 kn");
                var chain = CrewNavigator.Reckoning().LastOrDefault();
                s.Require(chain != null && chain.Open && started != null && chain.Id == started.ChainId, "the open chain is the one the fix started");
                s.Check(chain.HasStartPosition && Math.Abs(chain.StartLatitude - lat) < 1e-3, "it starts at the fix");
                if (compass)
                {
                    s.Check(records.Skip(recordsBefore).Any(r => r.Change == NavigatorRecordChange.ReckoningLeg && r.ChainId == chain.Id), "CrewNavigatorRecordsChanged(ReckoningLeg)");
                    s.Require(chain.Legs.Count == 1 && Math.Abs(chain.Legs[0].Knots - 5) < 1e-3 && chain.Legs[0].HasEndPosition, "one leg at 5 kn (" + chain.Legs.Count + ")");
                    var leg = chain.Legs[0];
                    s.Note("leg", leg.HeadingDegrees + "° " + leg.From + " -> " + leg.To + " ends " + leg.EndLatitude + ", " + leg.EndLongitude);
                    pos = CrewNavigator.Position();
                    s.Check(pos != null && pos.Reckoned && Math.Abs(pos.Latitude - leg.EndLatitude) < 1e-4 && pos.ErrorDegrees > 0,
                        "the position is now reckoned at the leg's end (" + pos?.Latitude + ", " + pos?.Longitude + " ±" + pos?.ErrorDegrees + ")");
                }
                else
                    s.Check(chain.Legs.Count == 0 && chain.BlindSince.Value > 0, "no compass aboard: no leg, and the chain is blind");

                s.Step("an island on the chart");
                recordsBefore = records.Count;
                mgr.NavigatorLog.AddIslandSight(IslandKey, "Scenario Isle", new IslandSight
                {
                    Day = day, Hours = GameHours.Now.Value, HasLatitude = true, Latitude = lat + 0.5f, HasLongitude = true, Longitude = lon + 0.25f,
                    Navigator = "Scenario", ClaimedIntelligence = 5, Method = "Chronocompass",
                });
                s.Check(records.Skip(recordsBefore).Any(r => r.Change == NavigatorRecordChange.IslandSighted && r.IslandKey == IslandKey), "CrewNavigatorRecordsChanged(IslandSighted)");
                var isle = CrewNavigator.Island(IslandKey);
                s.Require(isle != null, "CrewNavigator.Island");
                s.Check(isle.Name == "Scenario Isle" && isle.HasPosition && Math.Abs(isle.Latitude - (lat + 0.5f)) < 1e-3 && isle.Sights.Count == 1 && isle.IslandIndex == -1,
                    "charted as sighted (" + isle.Name + " " + isle.Latitude + ", " + isle.Longitude + ", trust " + isle.TrustDegrees + ")");
                s.Check(CrewNavigator.Islands().Any(i => i.Key == IslandKey), "in CrewNavigator.Islands()");

                s.Step("a pilot and a heading");
                if (mgr.ActivePilotTask != null) mgr.StopPilot();
                Crewman pilot = null;
                yield return s.ReadyCrew(ShipRole.Pilot, c => pilot = c);
                s.Require(pilot != null, "a pilot");
                s.Check(Invoke("PostPilot", CommandSource.Harness, pilot), "pilot posted");
                yield return s.Seconds(1f);
                object ap = Services.Get("Autopilot");
                yield return s.WaitUntil(() => Services.Read(ap, "steeringWheel") as UnityEngine.Object != null, 20f, "helm found");
                float helm = (float)Services.Call(ap, "GetCurrentHeading");
                double compassHeading = PilotController.Normalize(helm + 90f);
                s.Check(Invoke("SetHeading", CommandSource.Harness, helm), "heading ordered");
                Invoke("EngageAutopilot", CommandSource.Harness);
                yield return s.Seconds(1f);
                var order = CrewPilot.Order();
                s.Require(order != null, "CrewPilot.Order()");
                s.Check(order.Mode == PilotOrderMode.Heading && Math.Abs(Math.IEEERemainder(order.HeadingDegrees - compassHeading, 360)) < 0.5,
                    "heading order " + order.HeadingDegrees + " (ship's head " + compassHeading.ToString("0.0") + ")");
                s.Check(order.CourseDegrees.HasValue && Math.Abs(Math.IEEERemainder(order.CourseDegrees.Value - order.HeadingDegrees, 360)) < 0.5, "course is the heading (" + order.CourseDegrees + ")");
                s.Check(order.Engaged && order.PilotId == pilot.Id, "engaged, " + pilot.Name + " at the helm");
                s.Check(orders.Any(o => o.Mode == PilotOrderMode.Heading && Math.Abs(Math.IEEERemainder(o.HeadingDegrees - compassHeading, 360)) < 0.5), "CrewPilotOrderChanged(Heading)");

                s.Step("a wind angle");
                s.Check(Invoke("SetWindAngle", CommandSource.Harness, -90f), "wind angle ordered");
                yield return s.Seconds(1f);
                order = CrewPilot.Order();
                s.Check(order.Mode == PilotOrderMode.WindAngle && Math.Abs(order.WindAngleDegrees + 90) < 0.5 && order.CourseDegrees.HasValue,
                    "wind angle order " + order.WindAngleDegrees + ", course " + order.CourseDegrees);
                s.Check(orders.Any(o => o.Mode == PilotOrderMode.WindAngle && Math.Abs(o.WindAngleDegrees + 90) < 0.5), "CrewPilotOrderChanged(WindAngle)");

                s.Step("a destination");
                bool set = Invoke("SetDestination", CommandSource.Harness, IslandKey, "Scenario Isle", lat + 0.5f, lon + 0.25f, null);
                s.Check(set, "destination ordered");
                yield return s.Seconds(2f);
                order = CrewPilot.Order();
                s.Note("destinationOrder", order.Mode + " " + order.DestinationKey + " course " + order.CourseDegrees);
                s.Check(order.Mode == PilotOrderMode.Destination && order.DestinationKey == IslandKey && order.DestinationName == "Scenario Isle", "steering for the island");
                s.Check(order.HasDestinationPosition && Math.Abs(order.DestinationLatitude - (lat + 0.5f)) < 1e-3 && !order.LookoutMark, "with its charted position");
                s.Check(order.CourseDegrees.HasValue, "and a course (" + order.CourseDegrees + ")");
                s.Check(orders.Any(o => o.Mode == PilotOrderMode.Destination && o.DestinationKey == IslandKey), "CrewPilotOrderChanged(Destination) with the key");

                s.Step("strike the sight, clear the order");
                recordsBefore = records.Count;
                s.Check(mgr.NavigatorLog.StrikeSight(IslandKey, 0), "sight struck");
                s.Check(records.Skip(recordsBefore).Any(r => r.Change == NavigatorRecordChange.IslandChanged && r.IslandKey == IslandKey), "CrewNavigatorRecordsChanged(IslandChanged)");
                s.Check(CrewNavigator.Island(IslandKey) == null, "an island with no sights has no chart entry");
                Invoke("ClearDestination", CommandSource.Harness);
                Invoke("ClearOrder", CommandSource.Harness);
                yield return s.Seconds(1f);
                s.Note("finalOrder", CrewPilot.Order().Mode + " engaged " + CrewPilot.Order().Engaged);
                s.Note("orderEvents", orders.Select(o => o.Mode + (o.Engaged ? "*" : "") + (o.DestinationKey != null ? " " + o.DestinationKey : "")).ToList());
            }
            finally
            {
                foreach (var sub in subs) sub.Dispose();
            }
        }
    }
}
