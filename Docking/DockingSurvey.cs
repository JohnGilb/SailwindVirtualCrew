using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>Where the Captain wants to lie: near the port's trader or at its shipyard.</summary>
    internal enum DockingGoal
    {
        Trader,
        Shipyard,
    }

    /// <summary>A way in to a berth, or why there is none.</summary>
    internal sealed class DockingPlan
    {
        internal DockingRoute Route;
        internal DockingRefusal Refusal;
        /// <summary>With no way in: what is to blame, as the crew tell the Captain.</summary>
        internal DockingTrouble Trouble;
        /// <summary>No way in now, but there would be with a little more wind, which lets her point higher: worth trying again.</summary>
        internal bool WantsMoreWind;
        /// <summary>With no way in: metres of clear water round her.</summary>
        internal float Room;
        /// <summary>No bollards were to be seen at all: they may not have been loaded yet, so it is worth looking again.</summary>
        internal bool NoBollards;
        /// <summary>The harbour it was planned in, for the docking chart; null when it couldn't be read.</summary>
        internal HarbourPicture Harbour;
        /// <summary>The way in as the First Officer draws it (<see cref="DockingSketches"/>); null without one.</summary>
        internal DockingSketch Sketch;
        /// <summary>Bound for the shipyard, but she can't be brought in where it takes ships: the berth is the next best.</summary>
        internal bool MissesYard;
        /// <summary>And it is the other ships there that keep her out: without them she could get in.</summary>
        internal bool YardBlocked;
        /// <summary>For the log.</summary>
        internal string Note;
    }

    /// <summary>
    /// Reads the harbour as it is now for the docking planner (docs/AutoDocking.md, section 6): the island and the land round it,
    /// the tide, the bollards, the other vessels lying there, and this ship. The Captain's own sounding is only the key: without
    /// one the crew won't dock there, but they go by what they see. Reading is for the main thread; the planning itself runs on
    /// a worker.
    /// </summary>
    internal static partial class DockingSurvey
    {
        private const string Phase = "Docking";
        /// <summary>Water to spare for the waves at the docks, for a ship too deep to get in with the usual.</summary>
        private const float ShallowDocks = 0.4f;
        /// <summary>A hull whose size can't be read: as large as a large dhow.</summary>
        private const float UnknownHalfLength = 15f, UnknownHalfWidth = 4.2f;
        /// <summary>Real seconds the crew are reckoned to take over a plan before they have made one, and the least and most after.</summary>
        private const float FirstPlanning = 3f, LeastPlanning = 1f, MostPlanning = 10f;
        /// <summary>She is reckoned to sail on no longer than this while they plan (game seconds).</summary>
        private const float MostDrift = 120f;
        /// <summary>The wind's strength is averaged over about this many seconds: it wanders up and down every minute or so.</summary>
        private const float SteadySeconds = 90f;
        /// <summary>How much more wind may be hoped for.</summary>
        private const float MoreWind = 1.35f;
        /// <summary>The solid hull of a vessel is a little smaller than the one to be seen.</summary>
        private const float HullOverhang = 1.2f, HullFlare = 0.5f;
        /// <summary>The crew's latest reading of an island. It doesn't change under them; everything round it is read each time.</summary>
        private static IslandSurvey _reading;
        private static string _readingOf;
        private static readonly FieldInfo OceanField = AccessTools.Field(typeof(RefsDirectory), "oceanRenderer");

        private static float _steadyWind = -1f;

        // Real seconds the last plan took (written by the planning task), and game seconds that pass in a real one.
        private static volatile float _planningTook = FirstPlanning;
        private static float _pace = 1f;

        /// <summary>Forgets the wind's average strength, for a new order.</summary>
        internal static void ForgetWind() => _steadyWind = -1f;

        /// <summary>Every frame while there is an order to dock: keeps the wind's average strength, and how fast time really runs.</summary>
        internal static void WatchWind()
        {
            float now = Wind.currentWind.magnitude;
            _steadyWind = _steadyWind < 0f ? now : Mathf.Lerp(_steadyWind, now, Time.deltaTime / SteadySeconds);
            // Sped up, the game may not keep up with its time scale: what counts is what passes.
            if (Time.unscaledDeltaTime > 0f)
                _pace = Mathf.Lerp(_pace, Time.deltaTime / Time.unscaledDeltaTime, Mathf.Clamp01(Time.unscaledDeltaTime));
        }

        private static float SteadyWind => _steadyWind < 0f ? Wind.currentWind.magnitude : _steadyWind;

        internal static string PoiKind(DockingGoal goal) => goal == DockingGoal.Shipyard ? "shipyard_npc" : "port_trader";

        /// <summary>Can the crew be asked to dock there? Only at an island the Captain has sounded that has the place.</summary>
        internal static bool Offers(string islandKey, DockingGoal goal)
        {
            var survey = NavigatorMapService.Instance?.Survey(islandKey);
            return survey != null && survey.TryPoi(PoiKind(goal), out _, out _);
        }

        /// <summary>
        /// When the First Officer may hand command back on a passage there, in the order asked: near the destination (null), or
        /// docked where the soundings show a place to dock. Only the first when there is none.
        /// </summary>
        internal static List<DockingGoal?> HandBacks(string islandKey)
        {
            var all = new List<DockingGoal?> { null };
            foreach (var goal in new[] { DockingGoal.Trader, DockingGoal.Shipyard })
                if (Offers(islandKey, goal)) all.Add(goal);
            return all;
        }

        internal static string HandBackName(DockingGoal? goal) =>
            goal == null ? "When we are near our destination."
            : goal == DockingGoal.Trader ? "After docking near the Trader."
            : "After docking at the Shipyard.";

        internal static IslandHorizon FindIsland(string islandKey)
        {
            if (string.IsNullOrEmpty(islandKey)) return null;
            var tracker = IslandDistanceTracker.instance;
            var islands = tracker != null && tracker.islands != null
                ? tracker.islands.Where(i => i != null)
                : UnityEngine.Object.FindObjectsOfType<IslandHorizon>();
            return islands.FirstOrDefault(i => LookoutVisibility.GetIslandKey(i) == islandKey);
        }

        /// <summary>
        /// Is she near enough for the crew to look the island over? The order to dock is mostly given long before, with the
        /// island far below the horizon: until this is true there is nothing to read and nothing to plan.
        /// </summary>
        internal static bool CloseEnough(string islandKey)
        {
            var island = FindIsland(islandKey);
            return island && IslandSurveyCapture.Ready(island, out _);
        }

        /// <summary>
        /// Can the crew plan again from what they have seen of the island? That needs her within sight of its bollards and quays,
        /// but not as near as looking it over does (<see cref="CloseEnough"/>).
        /// </summary>
        internal static bool CanPlanAgain(string islandKey)
        {
            if (ReadingOf(islandKey) == null) return false;
            var island = FindIsland(islandKey);
            return island && island.SceneLoaded();
        }

        /// <summary>
        /// Plans the way in from where she is now. The crew first look the island over afresh, which takes a few seconds and
        /// needs her close by; that reading serves for planning again. The task never throws; it is null (with
        /// <paramref name="why"/>) when they can't start now.
        /// </summary>
        internal static Task<DockingPlan> Begin(string islandKey, DockingGoal goal, out string why)
        {
            if (!Offers(islandKey, goal))
            {
                why = "the Captain has no sounding that shows the " + goal;
                return null;
            }
            if (_reading != null && _readingOf == islandKey)
            {
                why = null;
                return Plan(islandKey, _reading, goal);
            }
            var done = new TaskCompletionSource<DockingPlan>();
            bool started = IslandSurveyCapture.Begin(FindIsland(islandKey), reading =>
            {
                _reading = reading;
                _readingOf = islandKey;
                Plan(islandKey, reading, goal).ContinueWith(t => done.TrySetResult(t.Result));
            }, problem => done.TrySetResult(Failed("couldn't look the island over: " + problem)), out why);
            return started ? done.Task : null;
        }

        private static DockingPlan Failed(string note) => new DockingPlan { Refusal = DockingRefusal.NoRoute, Note = note };

        private static Task<DockingPlan> Plan(string islandKey, IslandSurvey reading, DockingGoal goal)
        {
            HarbourInput input;
            DockingShip ship;
            Vector2 position;
            float goalX, goalZ;
            DockingArea yard = null;
            TideForecast tide;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (!TryRead(islandKey, reading, out input, out ship, out position, out string why))
                    return Task.FromResult(Failed(why));
                if (!reading.TryPoi(PoiKind(goal), out goalX, out goalZ))
                    return Task.FromResult(Failed("there is no " + goal));
                tide = Tide(reading);
                if (goal == DockingGoal.Shipyard) yard = ReadYard(islandKey, ship, goalX, goalZ);
            }
            catch (Exception e)
            {
                return Task.FromResult(Failed("couldn't read the harbour: " + e));
            }
            var wind = WindNow(ship);
            var stronger = WindNow(ship, wind.Speed * MoreWind);
            // She sails on while the crew plan: from where she will be then, and no sharp turn if there is another way.
            // With time sped up that is hundreds of metres.
            var context = CrewBoatContextResolver.Resolve();
            float heading = context.TopBoat.eulerAngles.y;
            float ordered = Autopilot.Instance?.IntendedCourse ?? heading;
            float drift = Mathf.Min(MostDrift, _planningTook * Mathf.Max(1f, _pace));
            float way = context.Rigidbody ? Mathf.Max(0f, Vector3.Dot(context.Rigidbody.velocity, context.TopBoat.forward)) * drift : 0f;
            var now = position;
            float headingNow = heading;
            PlanningDrift.Ahead(ref position.x, ref position.y, ref heading, ordered, way, ship.TurnRadius);
            // The tide is planned for as it will be, at its lowest until she is tied up. Where it can't be told, for low water.
            float lowWater = input.SeaLevel, seaNow = SeaNow() - SimpleTidesBridge.DefaultSeaLevel(), hoursASecond = AwakeHoursASecond();
            float SeaFor(float seconds) => TideForecast.SeaUntil(tide, lowWater, seaNow, seconds * hoursASecond);
            CrewDebugLog.Debug(Phase, "Planning for " + islandKey + " (" + goal + ") from " + position.x.ToString("0") + ", " + position.y.ToString("0")
                + " (" + way.ToString("0") + " m on, in " + drift.ToString("0") + " s): low water " + input.SeaLevel.ToString("0.00") + " m, " + (tide == null ? "no tide to go by" : tide.ToString()) + ", ground lowered " + input.GroundLowered.ToString("0.00") + " m, " + input.Bollards.Count
                + " bollards, " + input.Vessels.Count + " other vessels, " + (input.Around == null ? "no" : "other") + " land near; read in "
                + clock.ElapsedMilliseconds + " ms; hull " + ship.Bow.ToString("0.0") + " m ahead, " + ship.Stern.ToString("0.0")
                + " m astern, half beam " + ship.HalfBeam.ToString("0.0") + " m, draft " + ship.Draft.ToString("0.00") + " m; wind from "
                + wind.From.ToString("0") + " at " + wind.Speed.ToString("0.0") + " m/s, no closer than " + wind.Limit.ToString("0")
                + " degrees, " + (wind.MayTack ? "may tack" : "no tacking") + ".");
            return Task.Run(() =>
            {
                var took = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    DockingHarbour harbour = null;
                    DockingRoute route = null;
                    var refusal = DockingRefusal.None;
                    string note = null;
                    bool placed = false;
                    void PlanAt(float sea)
                    {
                        input.SeaLevel = sea;
                        input.TroughAtDocks = input.Trough;
                        harbour = new DockingHarbour(input, ship);
                        if (!placed)
                        {
                            // Now that the water is known: no further on than it is clear.
                            placed = true;
                            position = now;
                            heading = headingNow;
                            PlanningDrift.Ahead(ref position.x, ref position.y, ref heading, ordered, way, ship.TurnRadius, harbour.HullClearance);
                        }
                        route = DockingPlanner.Plan(harbour, ship, wind, position.x, position.y, goalX, goalZ, out refusal, out note, heading, yard);
                        if (route != null && yard != null && !route.Berth.InArea && ShallowDocks < input.Trough)
                        {
                            // Rather the yard with less water to spare for the waves there than another quay.
                            input.TroughAtDocks = ShallowDocks;
                            var shallower = new DockingHarbour(input, ship);
                            var inside = DockingPlanner.Plan(shallower, ship, wind, position.x, position.y, goalX, goalZ, out _, out string told, heading, yard, areaOnly: true);
                            if (inside != null)
                            {
                                harbour = shallower;
                                route = inside;
                                note = told + "; with only " + ShallowDocks.ToString("0.0") + " m to spare for waves at the docks";
                            }
                        }
                        if (route == null && ShallowDocks < input.Trough)
                        {
                            // No way in with water to spare for the waves everywhere: allow less of it at the docks.
                            input.TroughAtDocks = ShallowDocks;
                            harbour = new DockingHarbour(input, ship);
                            route = DockingPlanner.Plan(harbour, ship, wind, position.x, position.y, goalX, goalZ, out refusal, out note, heading);
                            note += "; with only " + ShallowDocks.ToString("0.0") + " m to spare for waves at the docks";
                        }
                        note += "; sea " + sea.ToString("0.00") + " m";
                    }

                    // How long she takes is only known with a route: first the soonest she could be in, then the route's own time.
                    float seconds = DockingRoute.SoonestTieUp(Mathf.Sqrt((goalX - position.x) * (goalX - position.x) + (goalZ - position.y) * (goalZ - position.y)), ship, wind);
                    PlanAt(SeaFor(seconds));
                    for (int again = 0; route != null && route.SecondsToTieUp() > seconds; again++)
                    {
                        seconds = route.SecondsToTieUp();
                        float sea = again < 2 ? SeaFor(seconds) : lowWater;
                        if (sea > input.SeaLevel - 0.02f) break;
                        PlanAt(sea);
                    }
                    var plan = new DockingPlan { Route = route, Refusal = refusal, Note = note, Harbour = harbour.Picture(), NoBollards = input.Bollards.Count == 0,
                        MissesYard = route != null && yard != null && !route.Berth.InArea };
                    if (route != null) plan.Sketch = DockingSketch.In(plan.Harbour, route, NavigatorMapRules.Aspect);
                    if (plan.MissesYard && input.Vessels.Count > 0)
                    {
                        input.Vessels = new List<MooredVessel>();
                        plan.YardBlocked = DockingPlanner.Plan(new DockingHarbour(input, ship), ship, wind, position.x, position.y, goalX, goalZ, out _, out _,
                            heading, yard, areaOnly: true) != null;
                        if (plan.YardBlocked) plan.Note += "; she could get in to the yard but for the other vessels";
                    }
                    if (route == null && refusal == DockingRefusal.NoRoute)
                    {
                        plan.Room = harbour.Clearance(position.x, position.y);
                        plan.WantsMoreWind = DockingPlanner.Plan(harbour, ship, stronger, position.x, position.y, goalX, goalZ, out _, out _, heading) != null;
                    }
                    if (route == null)
                        plan.Trouble = plan.WantsMoreWind ? DockingTrouble.LittleWind
                            : DockingDiagnosis.Explain(harbour, ship, wind, position.x, position.y, goalX, goalZ, refusal);
                    return plan;
                }
                catch (Exception e)
                {
                    return Failed("planning failed: " + e);
                }
                finally
                {
                    _planningTook = Mathf.Clamp((float)took.Elapsed.TotalSeconds, LeastPlanning, MostPlanning);
                }
            });
        }

        /// <summary>
        /// Game hours a second while the Captain is awake. Docking and putting to sea both wake a sleeping Captain once the
        /// way is planned, so the tide runs at this pace for the rest of it: planning at the sleeping pace (nine times
        /// faster) would cover days of tides and always plan for low water.
        /// </summary>
        internal static float AwakeHoursASecond() =>
            !Sun.sun ? 0f : Sun.sun.initialTimescale > 0f ? Sun.sun.initialTimescale : Sun.sun.timescale;

        /// <summary>The tide to come at an island; null when there is none or it can't be told.</summary>
        internal static TideForecast Tide(IslandSurvey survey) => SimpleTidesBridge.Forecast(SimpleTidesBridge.For(survey.Meta));

        /// <summary>
        /// Game hours until the tide leaves her too little water where she now lies afloat, at x, z from the island; null when it won't.
        /// </summary>
        internal static double? HoursAfloat(string islandKey, DockingRoute route, float x, float z, float heading)
        {
            if (route == null || _reading == null || _readingOf != islandKey) return null;
            var tide = Tide(_reading);
            // She floats as it is, whatever was reckoned with to spare.
            return tide?.HoursUntilBelow(Mathf.Min(route.SeaNeededAt(x, z, heading), tide.At(0)));
        }

        /// <summary>
        /// The true wind under the Captain's policies, at its average strength: what a whole route is planned for. A lull of half
        /// a minute would rule out courses she can hold the rest of the time.
        /// </summary>
        internal static DockingWind WindNow(DockingShip ship) => WindNow(ship, SteadyWind);

        /// <summary>The true wind at this very moment, lulls and all: what she is steered by.</summary>
        internal static DockingWind WindThisMoment(DockingShip ship) => WindNow(ship, Wind.currentWind.magnitude);

        private static DockingWind WindNow(DockingShip ship, float speed)
        {
            var wind = Wind.currentWind;
            wind.y = 0f;
            float from = wind.sqrMagnitude > 0.001f ? Mathf.Repeat(Mathf.Atan2(-wind.x, -wind.z) * Mathf.Rad2Deg, 360f) : 0f;
            var manager = VirtualCrewManager.Instance;
            return DockingWind.Under(ship, from, speed, manager.ClosestWindPoints, manager.FirstOfficerDestinationWear);
        }

        /// <summary>The ship's position (x east, z north as y) is relative to the island, like everything in the harbour.</summary>
        internal static bool TryRead(string islandKey, IslandSurvey survey, out HarbourInput input, out DockingShip ship, out Vector2 position, out string why) =>
            TryRead(islandKey, survey, null, out input, out ship, out _, out position, out why);

        /// <summary>The same with the sails she is about to set (<see cref="ShipReader.Read"/>), and her model, null when she can't be worked out.</summary>
        private static bool TryRead(string islandKey, IslandSurvey survey, ICollection<Sail> planned, out HarbourInput input, out DockingShip ship, out ShipModel model,
            out Vector2 position, out string why)
        {
            input = null;
            ship = null;
            model = null;
            position = default(Vector2);
            var island = FindIsland(islandKey);
            if (!island) return Refuse(out why, "the island isn't there");
            var context = CrewBoatContextResolver.Resolve();
            if (context == null || !context.TopBoat) return Refuse(out why, "no vessel");
            ship = ReadShip(context, planned, out model);
            if (ship == null) return Refuse(out why, "her hull can't be measured");
            input = ReadWater(island, survey, context.TopBoat, out position);
            why = null;
            return true;
        }

        /// <summary>The harbour for one of the Captain's other ships, which needs no sounding and no sails (docs/Flotilla.md, Docking by assist). At low water: the caller puts in the tide.</summary>
        internal static bool TryReadFor(Transform topBoat, IslandHorizon island, IslandSurvey survey, out HarbourInput input, out DockingShip ship, out Vector2 position, out string why)
        {
            input = null;
            position = default(Vector2);
            var context = CrewBoatContextResolver.ResolveFor(topBoat);
            ship = context == null ? null : ReadHull(context);
            if (ship == null) return Refuse(out why, "her hull can't be measured");
            input = ReadWater(island, survey, topBoat, out position);
            why = null;
            return true;
        }

        /// <summary>What the crew have seen of an island already; null: nothing.</summary>
        internal static IslandSurvey ReadingOf(string islandKey) => _readingOf == islandKey ? _reading : null;

        /// <summary>Looks an island over, for any ship. False: they can't begin just now.</summary>
        internal static bool ReadIsland(IslandHorizon island, Action<IslandSurvey> done, Action<string> failed)
        {
            string key = LookoutVisibility.GetIslandKey(island);
            return IslandSurveyCapture.Begin(island, reading =>
            {
                _reading = reading;
                _readingOf = key;
                done(reading);
            }, failed, out _);
        }

        private static HarbourInput ReadWater(IslandHorizon island, IslandSurvey survey, Transform topBoat, out Vector2 position)
        {
            var origin = island.transform.position;
            position = Flat(topBoat.position - origin);
            var tides = SimpleTidesBridge.For(survey.Meta);
            // Low water, until whoever plans knows how long she has.
            float sea = SeaNow() - SimpleTidesBridge.DefaultSeaLevel();
            if (tides.On) sea = Mathf.Min(sea, DepthChartRules.Datum(DepthChartTide.Low, true, tides.Magnitude, tides.Offset));
            var input = new HarbourInput { Survey = survey, SeaLevel = sea, GroundLowered = tides.GroundLowered, MastHeight = MastHeight(topBoat) };
            if (tides.On) input.HighWater = DepthChartRules.Datum(DepthChartTide.High, true, tides.Magnitude, tides.Offset);

            input.Around = NeighbouringGround.Read(island, survey, position, tides.GroundLowered);

            // An island's bollards are only switched on as she comes near. With time sped up (the Captain asleep) she can be here
            // within seconds of that, sooner than the known docks are looked up again.
            MooringLocator.InvalidateDockCache();
            foreach (var dock in MooringLocator.KnownDocks())
            {
                if (!dock || dock.GetComponentInParent<BoatMooringRopes>()) continue; // a vessel's own cleats
                var p = Flat(dock.transform.position - origin);
                if (Within(survey, p)) input.Bollards.Add(new[] { p.x, p.y });
            }
            foreach (var other in OtherVessels(topBoat))
            {
                var vessel = ReadVessel(other, origin);
                if (!Within(survey, new Vector2(vessel.X, vessel.Z))) continue;
                input.Vessels.Add(vessel);
                CrewDebugLog.Debug(Phase, other.name + " lies at " + vessel.X.ToString("0") + ", " + vessel.Z.ToString("0") + " heading " + vessel.Heading.ToString("0")
                    + ", " + (vessel.HalfLength * 2f).ToString("0") + " m by " + (vessel.HalfWidth * 2f).ToString("0") + " m.");
            }
            return input;
        }

        /// <summary>
        /// The other ships afloat: those with mooring ropes, and the traders' (the game's and Economy Overhaul's), which have none.
        /// </summary>
        private static HashSet<Transform> OtherVessels(Transform own)
        {
            var found = new HashSet<Transform>();
            foreach (var ropes in UnityEngine.Object.FindObjectsOfType<BoatMooringRopes>())
            {
                var body = ropes.GetComponentInParent<Rigidbody>();
                if (body) found.Add(body.transform);
            }
            if (Refs.shiftingWorld)
            {
                float sea = SeaNow();
                foreach (Transform root in WorldRoots.All())
                    if (root.gameObject.activeInHierarchy && Mathf.Abs(root.position.y - sea) <= LookoutShips.AfloatMetres && LookoutShips.IsShip(root))
                        found.Add(root);
            }
            found.Remove(own);
            return found;
        }

        /// <summary>
        /// How high the top of her rig stands over the sea now: masts, stays and yards. Not the sails' cloth: its bounds are a loose box
        /// that swells as they are set, up to 18 m over the mast, and closed the cavern of Firefly Grotto to her (2026-12-23).
        /// </summary>
        private static float MastHeight(Transform topBoat)
        {
            float top = float.NegativeInfinity;
            foreach (var r in topBoat.GetComponentsInChildren<MeshRenderer>())
                if (r.enabled && r.gameObject.activeInHierarchy) top = Mathf.Max(top, r.bounds.max.y);
            return float.IsInfinity(top) ? 0f : Mathf.Max(0f, top - SeaNow());
        }

        private static bool Refuse(out string why, string reason)
        {
            why = reason;
            return false;
        }

        private static Vector2 Flat(Vector3 v) => new Vector2(v.x, v.z);

        private static bool Within(IslandSurvey s, Vector2 p) =>
            p.x >= s.X0 && p.y >= s.Z0 && p.x <= s.X0 + (s.Nx - 1) * s.Cell && p.y <= s.Z0 + (s.Nz - 1) * s.Cell;

        /// <summary>The height of the sea at rest now, tide included.</summary>
        internal static float SeaNow()
        {
            var ocean = RefsDirectory.instance != null ? OceanField?.GetValue(RefsDirectory.instance) as Component : null;
            return ocean ? ocean.transform.position.y : SimpleTidesBridge.DefaultSeaLevel();
        }

        /// <summary>This ship's hull and draft. How she sails is still taken from the large dhow.</summary>
        private static DockingShip ReadShip(CrewBoatContext context, ICollection<Sail> planned, out ShipModel model)
        {
            model = null;
            var ship = ReadHull(context);
            if (ship != null) model = Work(context, ship, planned);
            return ship;
        }

        private static DockingShip ReadHull(CrewBoatContext context)
        {
            if (!VesselHullOutline.TryCapture(context, out var hull) || hull.hullOutline == null || hull.hullOutline.Length < 6)
                return null;
            // The outline is measured from the boat model; she is steered by the top boat's position.
            var top = context.TopBoat;
            var shift = context.WorldBoat ? context.WorldBoat.position - top.position : Vector3.zero;
            float ahead = Vector3.Dot(shift, top.forward), aside = Vector3.Dot(shift, top.right), bow = 0f, stern = 0f, beam = 0f;
            for (int i = 0; i + 1 < hull.hullOutline.Length; i += 2)
            {
                beam = Mathf.Max(beam, Mathf.Abs(hull.hullOutline[i] + aside));
                bow = Mathf.Max(bow, hull.hullOutline[i + 1] + ahead);
                stern = Mathf.Max(stern, -hull.hullOutline[i + 1] - ahead);
            }
            return new DockingShip { HalfBeam = beam, Bow = bow, Stern = stern, Draft = hull.draft };
        }

        /// <summary>How she sails, worked out from the vessel herself and what was seen of her under way. Failing that, as the large dhow.</summary>
        private static ShipModel Work(CrewBoatContext context, DockingShip ship, ICollection<Sail> planned)
        {
            string why;
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var model = ShipReader.Read(context, out why, planned);
                if (model != null)
                {
                    SailWatch.Current?.Correct(context.Rigidbody, model);
                    ShipFigures.Work(model, SteadyWind, ship);
                    CrewDebugLog.Info(Phase, "Her figures (" + clock.ElapsedMilliseconds + " ms): " + ship + "; sails against the formula: " + (SailWatch.Current?.Describe() ?? "not watched"));
                    return model;
                }
            }
            catch (Exception e) { why = e.ToString(); }
            CrewDebugLog.Warn(Phase, "Her figures can't be worked out, so the large dhow's stand in: " + why);
            return null;
        }

        /// <summary>A yard further than this from its keeper is another's.</summary>
        private const float YardWithin = 300f;

        /// <summary>
        /// Where the shipyard takes ships: the keeper only sees to one that reaches into the yard's trigger (the game's Shipyard
        /// counts the vessels in it). Null when there is none to be found; then any berth near the keeper has to do.
        /// </summary>
        private static DockingArea ReadYard(string islandKey, DockingShip ship, float keeperX, float keeperZ)
        {
            var island = FindIsland(islandKey);
            if (!island) return null;
            var origin = island.transform.position;
            DockingArea yard = null;
            float nearest = YardWithin;
            foreach (var found in UnityEngine.Object.FindObjectsOfType<Shipyard>())
                foreach (var box in found.GetComponents<BoxCollider>())
                {
                    if (!box.isTrigger || !box.enabled) continue;
                    var t = box.transform;
                    var middle = t.TransformPoint(box.center) - origin;
                    float off = new Vector2(middle.x - keeperX, middle.z - keeperZ).magnitude;
                    if (off >= nearest) continue;
                    nearest = off;
                    var half = Vector3.Scale(box.size, t.lossyScale) / 2f;
                    yard = new DockingArea { X = middle.x, Z = middle.z, Heading = t.eulerAngles.y, HalfLength = Mathf.Abs(half.z), HalfWidth = Mathf.Abs(half.x) };
                }
            if (yard == null)
            {
                CrewDebugLog.Warn(Phase, "The shipyard's own water can't be found; any berth near its keeper will do.");
                return null;
            }
            ReadBox(ship);
            CrewDebugLog.Debug(Phase, "The shipyard takes ships at " + yard.X.ToString("0") + ", " + yard.Z.ToString("0") + ": " + (yard.HalfWidth * 2f).ToString("0")
                + " m by " + (yard.HalfLength * 2f).ToString("0") + " m, heading " + yard.Heading.ToString("0") + "; she counts from " + ship.BoxAhead.ToString("0.0")
                + " m ahead to " + ship.BoxAstern.ToString("0.0") + " m astern.");
            return yard;
        }

        /// <summary>The part of her the shipyard sees: the colliders on the vessel itself, not those on her parts.</summary>
        private static void ReadBox(DockingShip ship)
        {
            var top = CrewBoatContextResolver.Resolve()?.TopBoat;
            if (!top) return;
            float ahead = float.NegativeInfinity, astern = float.NegativeInfinity, beam = 0f;
            foreach (var col in top.GetComponents<Collider>())
            {
                if (!col.enabled || !TryExtents(col, top, out var centre, out var half)) continue;
                var at = top.InverseTransformPoint(centre);
                ahead = Mathf.Max(ahead, at.z + half.z);
                astern = Mathf.Max(astern, half.z - at.z);
                beam = Mathf.Max(beam, half.x);
            }
            if (beam <= 0f) return;
            ship.BoxAhead = ahead;
            ship.BoxAstern = astern;
            ship.BoxHalfWidth = beam;
        }

        /// <summary>Another vessel's place and size, from her biggest solid collider: the hull.</summary>
        internal static MooredVessel ReadVessel(Transform t, Vector3 origin)
        {
            var vessel = new MooredVessel { HalfLength = UnknownHalfLength, HalfWidth = UnknownHalfWidth, Heading = t.eulerAngles.y };
            var middle = t.position;
            float biggest = 0f;
            foreach (var col in t.GetComponentsInChildren<Collider>())
            {
                if (!col || col.isTrigger || !col.enabled || !TryExtents(col, t, out var centre, out var half)) continue;
                float size = half.x * half.y * half.z;
                if (size <= biggest) continue;
                biggest = size;
                middle = centre;
                vessel.HalfLength = half.z + HullOverhang;
                vessel.HalfWidth = half.x + HullFlare;
            }
            vessel.X = middle.x - origin.x;
            vessel.Z = middle.z - origin.z;
            return vessel;
        }

        // Half the collider's size along the vessel's own axes.
        private static bool TryExtents(Collider col, Transform vessel, out Vector3 centre, out Vector3 half)
        {
            Bounds local;
            switch (col)
            {
                case CapsuleCollider capsule:
                {
                    var size = Vector3.one * capsule.radius * 2f;
                    size[capsule.direction] = Mathf.Max(capsule.height, capsule.radius * 2f);
                    local = new Bounds(capsule.center, size);
                    break;
                }
                case BoxCollider box: local = new Bounds(box.center, box.size); break;
                case SphereCollider sphere: local = new Bounds(sphere.center, Vector3.one * sphere.radius * 2f); break;
                case MeshCollider mesh when mesh.sharedMesh != null: local = mesh.sharedMesh.bounds; break;
                default:
                    centre = half = Vector3.zero;
                    return false;
            }
            var t = col.transform;
            centre = t.TransformPoint(local.center);
            half = Vector3.zero;
            for (int axis = 0; axis < 3; axis++)
            {
                var edge = Vector3.zero;
                edge[axis] = local.extents[axis];
                edge = t.TransformVector(edge);
                half += new Vector3(Mathf.Abs(Vector3.Dot(edge, vessel.right)), Mathf.Abs(Vector3.Dot(edge, vessel.up)), Mathf.Abs(Vector3.Dot(edge, vessel.forward)));
            }
            return true;
        }
    }
}
