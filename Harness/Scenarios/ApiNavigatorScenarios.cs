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
                mgr.RecordNavigationResult(new NavigationResult(Instruments.Chronocompass, day, 12f, true, lat, true, lon) { TakerClaimedIntelligence = 3 });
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

    /// <summary>
    /// Crew API 1.2: another mod's instrument (the sample's Mark Bearings) in the navigator's hands, and one that throws.
    /// </summary>
    [Scenario("api.instruments", "at_sea_crewed", Tags = "api,navigation", Dirties = true, Sample = true)]
    public sealed class ApiInstrumentsScenario : Scenario
    {
        public override string Description => "Crew API 1.2: the sample's instrument waits for a sea mark; bearings and a distance to two marks at known places make a fix within its own bound, said in the mod's words, that the reckoning and CrewNavigator follow; marks that dragged take the fix with them; one mark is enough; at noon the first officer orders it in place of ours, and ours when it can't be used; an instrument that throws is left out alone.";
        public override float TimeoutSec => 300f;

        private const string World = "CrewApiSample.SignalWorld", Id = "sample.mark_bearings";

        private sealed class Broken : NavigationInstrument
        {
            public override string Id => "vc_scenario.broken";
            public override string DisplayName => "Broken Sextant";
            public override IReadOnlyList<InstrumentItem> Items { get; } = new[] { new InstrumentItem("anything", i => true) };
            public override IEnumerable<Measurement> Take(SightSession session)
            {
                yield return Measurement.Of("nothing", 1, (lat, lon, time) => throw new InvalidOperationException("scenario: meant to throw"));
            }
        }

        private static InstrumentInfo Info(string id) => CrewNavigator.Instruments().FirstOrDefault(i => i.Id == id);

        private static void Ship(out double lat, out double lon)
        {
            var at = FloatingOriginManager.instance.GetGlobeCoords(CrewStations.CrewBoat);
            lat = at.z;
            lon = at.x;
        }

        private static void Moor(string name, double lat, double lon, double bearing, double miles, double draggedNorth = 0) => H.CallStatic(World, "MoorMark", name,
            lat + miles / 140 * Math.Cos(bearing * Math.PI / 180), lon + miles / 140 * Math.Sin(bearing * Math.PI / 180), draggedNorth, 0.0);

        // A new session, with nothing spent and no reading waiting.
        private static void Afresh(VirtualCrewManager mgr)
        {
            mgr.CancelBoardTasks<NavigateTask>("scenario");
            mgr.NavigatorLog.Sessions.End();
            ((IDictionary)H.Get(mgr.NavigatorLog, "_toolCooldownEnd")).Clear();
        }

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            var readings = new List<CrewNavigatorReading>();
            var sub = VirtualCrewApi.Events.Subscribe<CrewNavigatorReading>(readings.Add);
            var broken = new Broken();
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", true);
            try
            {
                s.Step("a navigator, and nothing to sight on");
                yield return s.Cmd("crew", new { action = "wake", role = "Navigator", shift = "AdHoc" });
                yield return s.WaitUntil(() => mgr.Navigator != null && Info(Id)?.Aboard == true, 15f, "the sample's instrument is registered, and a compass for it aboard");
                Crewman nav = mgr.Navigator;
                s.Note("navigator", nav.Name + " INT " + nav.Intelligence);
                yield return s.WaitUntil(() => Info(Id).WhyNot == "There's no sea mark in sight.", 5f, "it waits, for the mod's own reason (" + Info(Id).WhyNot + ")");

                s.Step("two marks");
                Ship(out double lat, out double lon);
                Afresh(mgr);
                mgr.RecordNavigationResult(new NavigationResult(Instruments.Chronocompass, GameState.day, 10f, true, (float)lat + 0.1f, true, (float)lon - 0.1f));
                Afresh(mgr);
                Moor("the Oasis light", lat, lon, 0, 10);
                Moor("the Neverdin light", lat, lon, 120, 14);
                yield return s.WaitUntil(() => Info(Id).Ready, 5f, "ready (" + Info(Id).WhyNot + ")");
                yield return s.Seconds(20f);   // they told us of that fix: nobody says two things close together
                long mark = s.TraceMark();
                yield return Take(s, readings, Id);
                var e = readings.LastOrDefault(r => r.InstrumentId == Id);
                s.Require(e != null && !e.Failed, "a reading (" + (e == null ? "none" : e.Reason) + ")");
                s.Check(e.Instrument == NavigatorInstrument.Other && e.InstrumentName == "Mark Bearings", "named as the mod's (" + e.Instrument + ", " + e.InstrumentName + ")");
                s.Check(e.Lines.Count == 3 && e.Lines.All(l => l.InstrumentId == Id && l.HasTarget && l.HasPoint) && e.Lines.Count(l => l.Kind == MeasurementKind.Bearing) == 2,
                    "two bearings and a distance (" + string.Join("; ", e.Lines.Select(l => l.Name + " " + l.Kind + " " + l.Read.ToString("0.00")).ToArray()) + ")");
                Close(s, e, lat, lon, "the fix");
                s.Check(e.SessionLatitude < lat + 0.05 && e.SessionLongitude > lon - 0.05, "not where the navigator thought before");
                var here = CrewNavigator.Position();
                s.Check(here != null && Math.Abs(here.Latitude - e.SessionLatitude) < 1e-3 && Math.Abs(here.Longitude - e.SessionLongitude) < 1e-3, "the navigator's position, which the pilot steers by, is the fix");
                var chain = CrewNavigator.Reckoning().LastOrDefault();
                s.Check(chain != null && chain.Open && chain.HasStartPosition && Math.Abs(chain.StartLatitude - e.SessionLatitude) < 1e-3, "the reckoning starts from it");
                s.Check(CrewNavigator.Fixes().Any(f => f.Label == e.SessionLabel && f.HasLatitude && f.HasLongitude), "on the voyage track as " + e.SessionLabel);
                s.Check(Info(Id).WhyNot != null, "spent (" + Info(Id).WhyNot + ")");
                yield return s.Seconds(1f);
                var said = SpeechKit.Spoke(s, mark, r => r == "bark.nav.take.sample_mark_bearings");
                s.Note("said", string.Join(" | ", said.Select(SpeechKit.Describe).ToArray()));
                s.Check(said.Any(l => ((string)l["text"]).Contains(" light")), "said in the mod's words, with the mark's name");

                s.Step("the marks have dragged");
                H.CallStatic(World, "LiftMarks");
                const double dragged = 0.07;
                Moor("the Oasis light", lat, lon, 0, 10, dragged);
                Moor("the Neverdin light", lat, lon, 120, 14, dragged);
                Afresh(mgr);
                yield return Take(s, readings, Id);
                e = readings.Last(r => r.InstrumentId == Id);
                Close(s, e, lat - dragged, lon, "a fix as far out, the other way");

                s.Step("one mark");
                H.CallStatic(World, "LiftMarks");
                Moor("the Oasis light", lat, lon, 60, 8);
                Afresh(mgr);
                yield return Take(s, readings, Id);
                e = readings.Last(r => r.InstrumentId == Id);
                s.Check(e.Lines.Count == 2 && e.SessionShape == SightShape.Crossing, "its bearing and distance cross (" + e.SessionShape + ")");
                Close(s, e, lat, lon, "the fix");

                s.Step("the first officer's noon");
                Afresh(mgr);
                int before = readings.Count;
                yield return s.Cmd("time", new { hour = 12.05f });   // the clock stands still: a hair short of noon, it never comes
                yield return s.WaitUntil(() => readings.Skip(before).Any(r => r.InstrumentId == Id), 60f, "the first officer has it used", timeScale: 2f);
                yield return s.WaitUntil(() => !mgr.NavigateTasks.Any(), 40f, "nothing more waiting", timeScale: 2f);
                var taken = readings.Skip(before).Where(r => !r.HasSpeed).Select(r => r.InstrumentId).ToList();
                s.Check(taken.SequenceEqual(new[] { Id }), "and none of ours, which it stands in for (" + string.Join(", ", taken.ToArray()) + ")");

                H.CallStatic(World, "LiftMarks");
                Afresh(mgr);
                yield return s.Seconds(1.5f);
                H.Call(mgr, "CommandNavigationAt", 12f);
                var asked = mgr.NavigateTasks.Select(t => t.Instrument.Id).ToList();
                s.Check(asked.Count > 0 && !asked.Contains(Id), "with no mark in sight, ours are ordered (" + string.Join(", ", asked.ToArray()) + ")");

                s.Step("an instrument that throws");
                Afresh(mgr);
                Moor("the Oasis light", lat, lon, 60, 8);
                CrewNavigator.Register(broken);
                yield return s.WaitUntil(() => Info(broken.Id)?.Ready == true, 15f, "registered in play, and ready");
                before = readings.Count;
                yield return Take(s, readings, broken.Id);
                s.Note("brokenReading", string.Join(", ", readings.Skip(before).Select(r => r.InstrumentId + " " + r.Failed + " " + r.Reason).ToArray()));
                s.Check(!readings.Skip(before).Any(r => r.InstrumentId == broken.Id && !r.Failed), "no reading from it");
                yield return s.WaitUntil(() => !Info(broken.Id).Ready && Info(broken.Id).WhyNot.EndsWith("isn't working."), 5f, "left out (" + Info(broken.Id).WhyNot + ")");
                Afresh(mgr);
                yield return s.WaitUntil(() => Info(Id).Ready, 5f, "the sample's still works (" + Info(Id).WhyNot + ")");
                s.Check(CrewNavigator.Unregister(broken) && Info(broken.Id) == null, "and it can be taken out");
            }
            finally
            {
                sub.Dispose();
                CrewNavigator.Unregister(broken);
                H.CallStatic(World, "LiftMarks");
                TaskKit.Internal("ChatterSystem", "SetAlwaysBark", false);
            }
        }

        // The Captain's order, in play, to the end of the turn.
        private static IEnumerator Take(ScenarioContext s, List<CrewNavigatorReading> readings, string id)
        {
            var mgr = s.Mgr;
            yield return s.WaitUntil(() => !mgr.NavigateTasks.Any() && mgr.IsCrewAssignable(mgr.Navigator), 40f, "the navigator is free", timeScale: 2f);
            bool ordered = mgr.TryAddNavigateRequest(Instruments.Find(id), out string why);
            s.Require(ordered, "ordered " + id + " (" + why + ")");
            var turn = mgr.NavigateTasks.Last();
            yield return s.WaitUntil(() => turn.Status == CrewTaskStatus.Finished, 90f, "the turn ends", timeScale: 2f);
        }

        private static void Close(ScenarioContext s, CrewNavigatorReading e, double lat, double lon, string what)
        {
            // Rounded to the dial's minute on top of the bound.
            double bound = e.SessionErrorDegrees + 1 / 60.0;
            double off = e.SessionHasLatitude && e.SessionHasLongitude ? Math.Max(Math.Abs(e.SessionLatitude - lat), Math.Abs(e.SessionLongitude - lon)) : double.NaN;
            s.Check(off <= bound && bound < 0.06, what + " is within its bound (" + off.ToString("0.000") + " of " + bound.ToString("0.000") + ", " + e.SessionShape + ")");
        }
    }
}
