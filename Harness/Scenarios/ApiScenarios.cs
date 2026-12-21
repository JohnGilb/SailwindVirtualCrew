using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>A mod's task as DW would write it: fetch, walk back, two timed stages (docs/CrewApi.md, step C).</summary>
    internal sealed class ServeStationTask : StationTask
    {
        private readonly GameObject _fetch;
        public readonly List<string> Log = new List<string>();
        public readonly List<float> StageStart = new List<float>();
        public Action<WorkContext> AtPriming;
        public bool Throw;

        public ServeStationTask(CrewStationRef station, GameObject fetch) : base(station) { _fetch = fetch; }

        public override string Label => "Serve station";
        public override int Priority => CrewPriorities.Lanterns + 1;
        protected override StatCurve Speed => StatCurves.Linear("D", atOne: 1.5, atFive: 1.0);   // stays positive past D5 (crew reach D7)

        protected override IEnumerable<WorkStage> Stages
        {
            get
            {
                if (Throw)
                {
                    yield return WorkStage.Work("broken", 1, onDone: c => throw new InvalidOperationException("scenario stage throws"));
                    yield break;
                }
                yield return WorkStage.FetchItem("fetching", _fetch);
                yield return WorkStage.Walk("back to the station", Station);
                yield return WorkStage.Work("priming", 6, CrewPose.Work, c => { Log.Add("priming"); AtPriming?.Invoke(c); });
                yield return WorkStage.Work("hauling", 2, CrewPose.Heave, c => Log.Add("hauling"));
            }
        }

        public string Watched;
        public float Since;
        /// <summary>Called every frame by the scenario: notes when each working stage began.</summary>
        public void Watch()
        {
            string now = Status == CrewTaskStatus.Working && CurrentStage != null && CurrentStage.Duration.Value > 0 && StatusText == CurrentStage.Label
                ? CurrentStage.Label : null;
            if (now != null && now != Watched)
            {
                Watched = now;
                Since = Time.time;
                StageStart.Add(Time.time);
            }
        }
    }

    [Scenario("api.station_task", "at_sea_crewed", Tags = "api,tasks", Dirties = true)]
    public sealed class ApiStationTaskScenario : Scenario
    {
        public override string Description => "Crew API step C: a mod's StationTask (fetch an item, walk back, prime with the Work pose, haul with the Heave pose, a Dexterity curve) submitted through VirtualCrewApi is done by a deckhand at the station, holding the fetched copy; its station claim holds a second task back; a stage that throws fails its task and is reported; a destroyed station abandons its task; and caulking, now a StationTask, puts oakum into the hull.";
        public override float TimeoutSec => 420f;

        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Require(VirtualCrewApi.IsReady, "the Crew API is ready");
            s.Step("deckhands awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 2);

            bool prevAuto = mgr.MaintenanceLanternAutoEnabled;
            mgr.SetMaintenanceLanternAutoEnabled(false);
            var failures = new List<string>();
            Action<string, Exception> onFailed = (who, ex) => failures.Add(ex.Message);
            ApiHost.HandlerFailed += onFailed;
            var made = new List<CrewTask>();
            try
            {
                var lanterns = ((IEnumerable)TaskKit.Internal("CrewLanternService", "FindCurrentVesselLanterns")).Cast<ShipItemLight>().ToList();
                s.Require(lanterns.Count > 0, "a lantern aboard to work at");
                var anchor = lanterns[0].transform;
                var fetch = (lanterns.Count > 1 ? lanterns[lanterns.Count - 1] : lanterns[0]).gameObject;
                s.Note("station", anchor.name);
                s.Note("fetch", fetch.name);

                // ---------------------------------------------------------------- the full task
                s.Step("serve the station");
                var station = CrewStationRef.Near(anchor, "vc.scenario.station");
                var task = VirtualCrewApi.Tasks.Submit(new ServeStationTask(station, fetch), "vc.scenario");
                made.Add(task);
                s.Check(task.Issuer.Kind == CommandSourceKind.Mod, "issued as a mod");
                CrewTaskResult? callback = null;
                VirtualCrewApi.Tasks.OnFinished(task, (t, r) => callback = r);

                float? distance = null;
                bool? holding = null;
                task.AtPriming = c =>
                {
                    var crewman = c.Crew.FirstOrDefault() as Crewman;
                    var pose = ShoreKit.Pose(crewman);
                    if (pose.HasValue) distance = Vector3.Distance(pose.Value, anchor.position);
                    holding = IsHolding(crewman, task);
                };

                // A second task on the same station waits for the first.
                ServeStationTask second = null;
                yield return s.WaitUntil(() => { task.Watch(); return task.Status != CrewTaskStatus.Open; }, 30f, "the task is taken");
                second = VirtualCrewApi.Tasks.Submit(new ServeStationTask(CrewStationRef.Near(anchor, "vc.scenario.station"), fetch), "vc.scenario");
                made.Add(second);
                bool secondHeld = true;
                yield return s.WaitUntil(() =>
                {
                    task.Watch();
                    if (task.Status != CrewTaskStatus.Finished && second.Status != CrewTaskStatus.Open) secondHeld = false;
                    return task.Status == CrewTaskStatus.Finished;
                }, 180f, "the task finished", timeScale: 2f);
                VirtualCrewApi.Tasks.Cancel(second, "scenario: claim checked");

                var crew = task.Assigned.FirstOrDefault() as Crewman;
                s.Note("by", crew?.Name + " (" + crew?.RoleId + ", D" + crew?.Dexterity + ")");
                s.Note("result", task.Result?.ToString());
                s.Check(task.Result?.Outcome == CrewTaskOutcome.Completed, "completed (" + task.Result + ")");
                s.Check(callback?.Outcome == CrewTaskOutcome.Completed, "OnFinished called with the result");
                s.Check(crew != null && (bool)H.Call(mgr, "IsDeckhandCapable", crew), "done by a deckhand");
                s.Check(task.Log.SequenceEqual(new[] { "priming", "hauling" }), "stages ran in order: " + string.Join(", ", task.Log));
                s.Note("distanceAtPriming", distance);
                s.Check(distance.HasValue && distance.Value < 2.5f, "primed within reach of the station (" + distance + " m)");
                s.Check(holding == true, "holding the fetched copy while priming");
                s.Check(secondHeld, "a second task on the same station waited (claim)");
                s.Check(crew == null || !ReferenceEquals(crew.CurrentTask, task), "crewman released");
                s.Check(crew == null || !IsHolding(crew, task), "the copy was put away");
                if (task.StageStart.Count >= 2 && crew != null)
                {
                    double expected = 6 * (1.5 + (1.0 - 1.5) * (crew.Dexterity - 1) / 4.0);
                    double measured = task.StageStart[1] - task.StageStart[0];
                    s.Note("primingSeconds", new { expected, measured });
                    s.Check(Math.Abs(measured - expected) <= 1.6, "priming took the curve's time (" + measured.ToString("F1") + " s, expected " + expected.ToString("F1") + ")");
                }
                else
                {
                    s.Check(false, "both timed stages were seen (" + task.StageStart.Count + ")");
                }

                // ---------------------------------------------------------------- a stage that throws
                s.Step("a throwing stage");
                var broken = VirtualCrewApi.Tasks.Submit(new ServeStationTask(CrewStationRef.Near(anchor), fetch) { Throw = true }, "vc.scenario");
                made.Add(broken);
                yield return s.WaitUntil(() => broken.Status == CrewTaskStatus.Finished, 90f, "the broken task finished", timeScale: 2f);
                s.Check(broken.Result?.Outcome == CrewTaskOutcome.Failed && (broken.Result?.Reason ?? "").Contains("mod error"),
                    "failed as a mod error (" + broken.Result + ")");
                s.Check(failures.Contains("scenario stage throws"), "the exception was reported to the log");

                // ---------------------------------------------------------------- a station that goes away
                s.Step("a station that goes away");
                var temp = new GameObject("vc_scenario_station");
                temp.transform.SetParent(anchor.parent, false);
                temp.transform.position = anchor.position;
                var gone = VirtualCrewApi.Tasks.Submit(new ServeStationTask(CrewStationRef.Near(temp.transform, "vc.scenario.temp"), fetch), "vc.scenario");
                made.Add(gone);
                yield return s.WaitUntil(() => gone.Status != CrewTaskStatus.Open, 30f, "the task is taken");
                Object.Destroy(temp);
                yield return s.WaitUntil(() => gone.Status == CrewTaskStatus.Finished, 10f, "the task ended");
                s.Check(gone.Result?.Outcome == CrewTaskOutcome.Abandoned && gone.Result?.Reason == "station gone", "abandoned: station gone (" + gone.Result + ")");

                // ---------------------------------------------------------------- caulking on StationTask
                s.Step("caulking");
                yield return TaskKit.ReadyRole(s, ShipRole.Quartermaster, 1);
                yield return SuppliesKit.Spawn(s, ResupplyKit.Oakum);
                var oakum = SuppliesKit.Spawned as ShipItemOakum;
                s.Require(oakum && CaulkHullTask.IsUsable(oakum), "usable oakum aboard");
                var damage = H.Call(mgr, "GetCurrentBoatDamage") as BoatDamage;
                s.Require(damage, "the boat's damage");
                float prevDamage = damage.hullDamage, prevOakum = damage.oakum;
                bool prevCaulk = mgr.MaintenanceCaulkEnabled;
                try
                {
                    mgr.SetMaintenanceCaulkEnabled(false);
                    foreach (var t in mgr.Tasks.OfType<CaulkHullTask>().ToList()) mgr.Tasks.Cancel(t, "scenario setup");
                    damage.hullDamage = 0.3f;
                    damage.oakum = 0f;
                    var caulk = new CaulkHullTask(damage, oakum);
                    mgr.Tasks.Submit(caulk, CommandSource.Harness);
                    made.Add(caulk);
                    var spots = new List<Vector3>();
                    yield return s.WaitUntil(() =>
                    {
                        var qm = caulk.AssignedCrewman;
                        var p = qm != null ? ShoreKit.Pose(qm) : null;
                        if (p.HasValue && (spots.Count == 0 || Vector3.Distance(spots[spots.Count - 1], p.Value) > 1f)) spots.Add(p.Value);
                        return caulk.UnitsApplied > 0.5f && spots.Count >= 3 || caulk.Status == CrewTaskStatus.Finished;
                    }, 120f, "oakum going into the hull while the quartermaster moves about", timeScale: 3f);
                    s.Note("caulk", new { caulk.UnitsApplied, status = caulk.Status.ToString(), caulk.StatusText, moves = spots.Count, hullOakum = damage.oakum });
                    s.Check(caulk.UnitsApplied > 0f && damage.oakum > 0f, "oakum went into the hull");
                    s.Check(caulk.AssignedCrewman?.Role == ShipRole.Quartermaster, "a quartermaster caulks");
                    s.Check(spots.Count >= 2, "the quartermaster moved between seams (" + spots.Count + " spots)");
                    s.Check(caulk.AssignedCrewman != null && IsHolding(caulk.AssignedCrewman, caulk), "holding oakum while caulking");
                    var qmDone = caulk.AssignedCrewman;
                    mgr.Tasks.Cancel(caulk, "scenario done");
                    yield return s.WaitUntil(() => caulk.Status == CrewTaskStatus.Finished, 10f, "caulking stopped");
                    s.Check(qmDone == null || !IsHolding(qmDone, caulk), "oakum put away");
                }
                finally
                {
                    damage.hullDamage = prevDamage;
                    damage.oakum = prevOakum;
                    mgr.SetMaintenanceCaulkEnabled(prevCaulk);
                }
            }
            finally
            {
                foreach (var t in made.Where(t => t.Status != CrewTaskStatus.Finished)) mgr.Tasks.Cancel(t, "scenario cleanup");
                ApiHost.HandlerFailed -= onFailed;
                mgr.SetMaintenanceLanternAutoEnabled(prevAuto);
            }
        }

        private static bool IsHolding(Crewman crewman, object task)
        {
            object nav = H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance");
            if (nav == null || crewman == null) return false;
            return (bool)nav.GetType().GetMethod("IsHoldingTemporaryItem", Any).Invoke(nav, new object[] { crewman, task });
        }
    }

    /// <summary>A plain timed job at a station, for one or more crew.</summary>
    internal sealed class SimpleStationTask : StationTask
    {
        private readonly int _crew;
        private readonly double _seconds;
        public readonly List<Vector3?> PosesAtWork = new List<Vector3?>();

        public SimpleStationTask(CrewStationRef station, int crew = 1, double seconds = 3) : base(station) { _crew = crew; _seconds = seconds; }

        public override string Label => "Station job";
        public override int Priority => CrewPriorities.Lanterns + 1;
        public override int CrewNeeded => _crew;

        protected override IEnumerable<WorkStage> Stages
        {
            get
            {
                yield return WorkStage.Work("working", _seconds, CrewPose.Work, c =>
                {
                    foreach (var m in c.Crew) PosesAtWork.Add(ShoreKit.Pose(m as Crewman));
                });
            }
        }
    }

    /// <summary>A scenario's station provider: one station on a temporary anchor, or nothing, or trouble.</summary>
    internal sealed class ScenarioStationProvider : IStationProvider
    {
        public string ModId { get; set; } = "vc.scenario";
        public Transform Anchor;
        public bool Give = true;
        public bool Throw;
        public string Key = "vc.scenario.post";
        public int Asked;

        public IEnumerable<StationSpec> GetStations(Transform boat)
        {
            Asked++;
            if (Throw) throw new InvalidOperationException("scenario provider throws");
            if (!Give || !Anchor) yield break;
            yield return new StationSpec
            {
                Key = Key,
                DisplayName = "Scenario post",
                Anchor = Anchor,
                StandOffsets = new[] { new Vector3(0.6f, -1f, 0f), new Vector3(-0.6f, -1f, 0f) },
                FaceTowardLocal = Vector3.zero,
            };
            yield return new StationSpec { Key = "not-prefixed", Anchor = Anchor, StandOffsets = new[] { Vector3.zero } };
        }
    }

    [Scenario("api.station_providers", "at_sea_crewed", Tags = "api,tasks", Dirties = true)]
    public sealed class ApiStationProviderScenario : Scenario
    {
        public override string Description => "Crew API step D: a registered provider's station joins the boat's station list (and the Workstation Customizer's) under its key, a bad key is left out, and a throwing provider is reported without spoiling the list. A two-crew StationTask on CrewStations.Get(key) puts each crewman on their own stand point; a custom spot saved for the key is where the next crewman stands; the stand point follows a moved anchor; and invalidating after the provider stops giving the station abandons the task on it.";
        public override float TimeoutSec => 360f;

        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static bool Resolve(string key, int slot, out Vector3 standLocal)
        {
            object nav = H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance");
            var args = new object[] { key, slot, null, null, null, null };
            bool ok = (bool)nav.GetType().GetMethod("TryResolveKeyedStation", Any).Invoke(nav, args);
            standLocal = ok ? (Vector3)args[2] : Vector3.zero;
            return ok;
        }

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("deckhands awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 2);
            var boat = ShoreKit.Boat();
            s.Require(boat, "the crew's boat");

            var failures = new List<string>();
            Action<string, Exception> onFailed = (who, ex) => failures.Add(ex.Message);
            ApiHost.HandlerFailed += onFailed;
            var provider = new ScenarioStationProvider();
            var broken = new ScenarioStationProvider { ModId = "vc.broken", Throw = true };
            GameObject anchor = null;
            var made = new List<CrewTask>();
            const string key = "vc.scenario.post";
            try
            {
                // An anchor at hand height over the helm's stand point: deck we know the crew can reach.
                var helm = CrewStations.OnBoat().FirstOrDefault(x => x.Key.StartsWith("helm|", StringComparison.Ordinal) && x.Reachable);
                s.Require(helm != null, "a reachable helm station to work beside");
                s.Require(Resolve(helm.Key, 0, out var helmStand), "the helm's stand point");
                anchor = new GameObject("vc_scenario_post");
                anchor.transform.SetParent(boat, false);
                anchor.transform.localPosition = helmStand + Vector3.up + Vector3.back * 1.2f;
                anchor.transform.localRotation = Quaternion.identity;
                provider.Anchor = anchor.transform;

                s.Step("register");
                CrewStations.Register(broken);
                CrewStations.Register(provider);
                var list = CrewStations.OnBoat();
                var mine = list.FirstOrDefault(x => x.Key == key);
                s.Note("stations", list.Select(x => x.ToString()).ToList());
                s.Check(mine != null && mine.ModId == "vc.scenario" && mine.DisplayName == "Scenario post", "the provider's station is listed");
                s.Check(mine != null && mine.Reachable, "its stand point landed on deck");
                s.Check(list.All(x => x.Key != "not-prefixed"), "a key without the mod's prefix is left out");
                s.Check(failures.Contains("scenario provider throws"), "a throwing provider is reported");
                s.Check(list.Any(x => x.Key == helm.Key), "built-in stations are still there");
                var rows = (IEnumerable)H.Call(H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance"), "GetWorkstations");
                s.Check(rows.Cast<object>().Any(r => (string)H.Get(r, "StableKey") == key && (string)H.Get(r, "TypeName") == "mod:vc.scenario"),
                    "it is in the Workstation Customizer's list as mod:vc.scenario");

                s.Step("a team of two");
                s.Require(Resolve(key, 0, out var stand0) & Resolve(key, 1, out var stand1), "both slots resolve");
                s.Note("slots", new { stand0, stand1, apart = Vector3.Distance(stand0, stand1) });
                var team = VirtualCrewApi.Tasks.Submit(new SimpleStationTask(CrewStations.Get(key), crew: 2), "vc.scenario");
                made.Add(team);
                yield return s.WaitUntil(() => team.Status == CrewTaskStatus.Finished, 120f, "the team's task finished", timeScale: 2f);
                s.Check(team.Result?.Outcome == CrewTaskOutcome.Completed, "completed (" + team.Result + ")");
                s.Check(team.Assigned.Count == 2, "two crew on it (" + team.Assigned.Count + ")");
                var poses = team.PosesAtWork;
                s.Note("teamPoses", poses.Select(p => p.HasValue ? boat.InverseTransformPoint(p.Value).ToString("F2") : "none").ToList());
                if (poses.Count == 2 && poses[0].HasValue && poses[1].HasValue)
                {
                    var p0 = boat.InverseTransformPoint(poses[0].Value);
                    var p1 = boat.InverseTransformPoint(poses[1].Value);
                    s.Check(Flat(p0, stand0) < 0.8f && Flat(p1, stand1) < 0.8f, "each on their own stand point (" + Flat(p0, stand0).ToString("F2") + ", " + Flat(p1, stand1).ToString("F2") + " m)");
                    s.Check(Flat(p0, p1) > 0.5f, "not on top of each other (" + Flat(p0, p1).ToString("F2") + " m)");
                }
                else s.Check(false, "both bodies seen at work");

                s.Step("the player's custom spot");
                Vector3 custom = stand1;
                mgr.SetCustomWorkstationLocation(key, custom, Quaternion.identity);
                CrewStations.Invalidate();
                s.Check(CrewStations.OnBoat().Any(x => x.Key == key && x.HasCustomLocation), "the custom spot is applied to the mod's station");
                var solo = VirtualCrewApi.Tasks.Submit(new SimpleStationTask(CrewStations.Get(key)), "vc.scenario");
                made.Add(solo);
                yield return s.WaitUntil(() => solo.Status == CrewTaskStatus.Finished, 90f, "the solo task finished", timeScale: 2f);
                var soloPose = solo.PosesAtWork.FirstOrDefault();
                float soloOff = soloPose.HasValue ? Flat(boat.InverseTransformPoint(soloPose.Value), custom) : -1f;
                s.Check(solo.Result?.Outcome == CrewTaskOutcome.Completed && soloOff >= 0 && soloOff < 0.8f, "worked at the custom spot (" + soloOff.ToString("F2") + " m off)");
                mgr.ClearCustomWorkstationLocation(key);
                CrewStations.Invalidate();
                s.Check(CrewStations.OnBoat().Any(x => x.Key == key && !x.HasCustomLocation), "the custom spot is cleared");

                s.Step("a moved anchor");
                Resolve(key, 0, out var before);
                // Toward the second stand point: deck known to be walkable (sideways can leave the deck and snap back to its edge).
                Vector3 along = stand1 - stand0; along.y = 0f;
                anchor.transform.localPosition += along.normalized * 0.6f;
                Resolve(key, 0, out var after);
                s.Note("moved", new { before, after });
                s.Check(Vector3.Distance(before, after) > 0.2f, "the stand point followed the anchor (" + Vector3.Distance(before, after).ToString("F2") + " m)");

                s.Step("the provider stops giving it");
                var last = VirtualCrewApi.Tasks.Submit(new SimpleStationTask(CrewStations.Get(key), seconds: 60), "vc.scenario");
                made.Add(last);
                yield return s.WaitUntil(() => last.Status != CrewTaskStatus.Open, 30f, "the task is taken");
                provider.Give = false;
                CrewStations.Invalidate();
                yield return s.WaitUntil(() => last.Status == CrewTaskStatus.Finished, 10f, "the task ended");
                s.Check(last.Result?.Outcome == CrewTaskOutcome.Abandoned && last.Result?.Reason == "station gone", "abandoned: station gone (" + last.Result + ")");
                s.Check(CrewStations.OnBoat().All(x => x.Key != key), "the station is off the list");
            }
            finally
            {
                foreach (var t in made.Where(t => t.Status != CrewTaskStatus.Finished)) mgr.Tasks.Cancel(t, "scenario cleanup");
                mgr.ClearCustomWorkstationLocation(key);
                CrewStations.Unregister(provider);
                CrewStations.Unregister(broken);
                if (anchor) Object.Destroy(anchor);
                ApiHost.HandlerFailed -= onFailed;
            }
        }

        private static float Flat(Vector3 a, Vector3 b)
        {
            a.y = 0f; b.y = 0f;
            return Vector3.Distance(a, b);
        }
    }

    [Scenario("api.alerts", "at_sea_crewed", Tags = "api,alerts", Dirties = true)]
    public sealed class ApiAlertScenario : Scenario
    {
        public override string Description => "Crew API step E: a mod's battle-stations alert wakes a crewman put to bed by the shift rules, stops a running low task (even the raising mod's, +5 not being enough), holds new low work back while the raising mod's task just below mooring is taken, keeps the crew out of bed, and shows in the crew list; All Hands on top raises the panic; standing down ends both, brings the adrenaline crash and lets low work start again; a Watch alert expires on its own; and restoring a panic from a save is quiet.";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("deckhands awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 3);
            var events = new List<CrewAlertChanged>();
            var sub = VirtualCrewApi.Events.Subscribe<CrewAlertChanged>(events.Add);
            var made = new List<CrewTask>();
            const string mod = "vc.scenario", battleId = "vc.scenario.battle";
            try
            {
                var deckhands = mgr.Crew.Where(c => c.Role == ShipRole.Deckhand && (bool)H.Call(mgr, "IsCrewAvailable", c)).ToList();
                s.Require(deckhands.Count >= 3, "three free deckhands");

                s.Step("before the alert");
                var sleeper = deckhands[0];
                mgr.AddSleepRequest(sleeper);
                var sleep = mgr.Tasks.OfType<SleepTask>().FirstOrDefault(t => t.AssignedCrewman == sleeper);
                s.Require(sleep != null, "a shift-style sleep for " + sleeper.Name);
                var swabbing = VirtualCrewApi.Tasks.Submit(new SimpleStationTask(CrewStationRef.RandomDeckSpot(), seconds: 120), mod);
                made.Add(swabbing);
                yield return s.WaitUntil(() => swabbing.Status != CrewTaskStatus.Open, 30f, "the low task is taken");

                s.Step("battle stations");
                VirtualCrewApi.Alerts.Raise(battleId, AlertLevel.BattleStations, "Scenario pirate closing", mod);
                s.Check(mgr.IsAtBattleStations && VirtualCrewApi.Alerts.Level == AlertLevel.BattleStations, "at battle stations");
                s.Check(events.Any(e => e.AlertId == battleId && e.How == "raised" && e.To == AlertLevel.BattleStations), "CrewAlertChanged arrived");
                yield return s.WaitUntil(() => sleep.Status == CrewTaskStatus.Finished && swabbing.Status == CrewTaskStatus.Finished, 10f, "the sleep and the low task ended");
                s.Check(sleep.Result?.Outcome == CrewTaskOutcome.Cancelled, sleeper.Name + " was woken (" + sleep.Result + ")");
                s.Check(swabbing.Result?.Outcome == CrewTaskOutcome.Cancelled && swabbing.Result?.Reason == "battle stations", "the low task stopped (" + swabbing.Result + ")");
                mgr.AddSleepRequest(deckhands[1]);
                s.Check(!mgr.Tasks.OfType<SleepTask>().Any(t => t.AssignedCrewman == deckhands[1]), "nobody is sent to bed");
                s.Check(mgr.Tasks.StartFloor == CrewPriorities.Mooring, "the board's floor is mooring");
                s.Note("banner", mgr.Alerts.Top?.ToString());

                var low = VirtualCrewApi.Tasks.Submit(new SimpleStationTask(CrewStationRef.RandomDeckSpot(), seconds: 2), "vc.other");
                var guns = VirtualCrewApi.Tasks.Submit(new LowStationTask(CrewStationRef.RandomDeckSpot(), CrewPriorities.Mooring - 2), mod);
                made.Add(low);
                made.Add(guns);
                yield return s.WaitUntil(() => guns.Status != CrewTaskStatus.Open, 20f, "the raising mod's task is taken");
                yield return s.Seconds(3f);
                s.Check(low.Status == CrewTaskStatus.Open, "another mod's low task waits (" + low.Status + ")");
                s.Check(mgr.Tasks.PriorityOf(guns) == CrewPriorities.Mooring + 3, "the raising mod's task ranks +5");

                s.Step("all hands on top");
                mgr.ActivatePanic();
                s.Check(mgr.IsPanicActive && VirtualCrewApi.Alerts.Level == AlertLevel.AllHands, "all hands on deck");
                s.Check(mgr.Crew.All(c => c.AdrenalineCrash || c.CurrentStamina >= c.MaxStamina - 0.01f), "stamina to full");
                s.Check(mgr.IsAtBattleStations, "battle stations still holds underneath");

                s.Step("stand down");
                mgr.Alerts.StandDown();
                s.Check(VirtualCrewApi.Alerts.Level == AlertLevel.None && !mgr.IsPanicActive, "every alert is down");
                s.Check(mgr.Crew.All(c => c.AdrenalineCrash), "the adrenaline crash");
                s.Check(mgr.Tasks.StartFloor == int.MinValue && mgr.Tasks.PriorityBonus == null, "the board's battle rules are lifted");
                s.Check(events.Count(e => e.How == "stood down") == 2, "both alerts reported as stood down");
                yield return s.WaitUntil(() => low.Status != CrewTaskStatus.Open || mgr.Crew.All(c => !(bool)H.Call(mgr, "IsCrewAvailable", c)), 20f, "low work may start again");
                s.Note("lowAfterStandDown", low.Status.ToString());

                s.Step("a watch expires");
                VirtualCrewApi.Alerts.Raise("vc.scenario.watch", AlertLevel.Watch, "Scenario sail sighted", mod, new RealSeconds(2));
                s.Check(VirtualCrewApi.Alerts.Level == AlertLevel.Watch, "on watch");
                yield return s.WaitUntil(() => VirtualCrewApi.Alerts.Level == AlertLevel.None, 10f, "the watch expired");
                s.Check(events.Any(e => e.AlertId == "vc.scenario.watch" && e.How == "expired"), "reported as expired");

                s.Step("a restored panic is quiet");
                foreach (var c in mgr.Crew) c.AdrenalineCrash = false;
                mgr.RestorePanic(120f);
                s.Check(mgr.IsPanicActive && mgr.PanicRemainingSeconds > 100f, "the panic is back with its time");
                mgr.RestorePanic(0f);
                s.Check(!mgr.IsPanicActive && mgr.Crew.All(c => !c.AdrenalineCrash), "cleared by a restore without a crash");
            }
            finally
            {
                sub.Dispose();
                mgr.Alerts?.StandDown();
                foreach (var c in mgr.Crew) c.AdrenalineCrash = false;
                foreach (var t in made.Where(t => t.Status != CrewTaskStatus.Finished)) mgr.Tasks.Cancel(t, "scenario cleanup");
            }
        }
    }

    /// <summary>A long job at a set priority (battle-stations ranking).</summary>
    internal sealed class LowStationTask : StationTask
    {
        private readonly int _priority;
        public LowStationTask(CrewStationRef station, int priority) : base(station) { _priority = priority; }
        public override string Label => "Scenario guns";
        public override int Priority => _priority;
        protected override IEnumerable<WorkStage> Stages { get { yield return WorkStage.Work("serving", 60); } }
    }

    /// <summary>
    /// Crew API step F: a mod's Block hold on a sail stops the automatic work running on it, refuses standing orders and
    /// auto-trim there (not on another sail), lets the Captain's own order and the holder's through; letting go admits
    /// them again; a hold left unrenewed lapses; and a hold on the helm makes the engaged pilot let go and stand by
    /// until it ends.
    /// </summary>
    [Scenario("api.control_holds", "at_sea_crewed", Tags = "api,controls", Dirties = true)]
    public sealed class ApiControlHoldScenario : Scenario
    {
        public override string Description => "Crew API step F: a Block hold on a sail stops automatic work there and refuses automatic orders but not the Captain's or the holder's; a helm hold makes the pilot stand by until it ends; unrenewed holds lapse.";
        public override float TimeoutSec => 240f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            const string mod = "vc.scenario", jam = "vc.scenario.jammed", aim = "vc.scenario.aim";
            s.Step("deckhands awake, auto-trim off");
            mgr.SetFirstOfficerAutoTrimEnabled(false);
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 2);
            var events = new List<CrewControlChanged>();
            var sub = VirtualCrewApi.Events.Subscribe<CrewControlChanged>(events.Add);
            var made = new List<CrewTask>();
            try
            {
                var sails = mgr.AllSails.Where(x => x.getHalyardWinch() != null).ToList();
                s.Require(sails.Count >= 2, "two sails with halyards");
                var sail = sails[0];
                var other = sails[1];
                var key = CrewControls.SailKey(sail.getRealSail());
                s.Require(key.HasValue, "a key for " + sail.getSailName());
                s.Note("key", key.Value.ToString());
                s.Check(CrewControls.SailKeys().Contains(key.Value), "it is among the boat's sail keys");

                SailWorkTask Halyard(ICommonSailActions x) =>
                    new SailWorkTask(x, "Scenario halyard", new WinchTarget(x.getHalyardWinch(), x.getHalyardWinch().rope.currentLength > 0.5f ? 0.1f : 0.9f));
                OrderAdmission Order(ICommonSailActions x, CommandSource from)
                {
                    var t = Halyard(x);
                    var a = mgr.Tasks.SubmitOrder(t, from);
                    if (a.Accepted) made.Add(t);
                    return a;
                }

                s.Step("automatic work under way, then held");
                var trim = Halyard(sail);
                s.Require(mgr.Tasks.SubmitOrder(trim, CommandSource.AutoTrim).Accepted, "auto-trim's order goes on the board");
                made.Add(trim);
                yield return s.WaitUntil(() => trim.Status != CrewTaskStatus.Open, 30f, "a deckhand takes it");
                var hold = VirtualCrewApi.Controls.Hold(key.Value, jam, HoldStrength.Block, mod, "scenario jam");
                s.Check(events.Any(e => e.HolderId == jam && e.How == "taken"), "CrewControlChanged arrived");
                yield return s.WaitUntil(() => trim.Status == CrewTaskStatus.Finished, 3f, "the work stops");
                s.Check(trim.Result?.Outcome == CrewTaskOutcome.Cancelled && (trim.Result?.Reason ?? "").Contains("held by " + jam), "cancelled for the hold (" + trim.Result + ")");

                s.Step("who may order the held sail");
                var refused = Order(sail, CommandSource.StandingOrders);
                s.Check(!refused.Accepted && (refused.Reason ?? "").Contains(jam), "a standing order is refused (" + refused.Reason + ")");
                s.Check(!Order(sail, CommandSource.AutoTrim).Accepted, "auto-trim is refused");
                s.Check(!Order(sail, CommandSource.Crew("First Officer")).Accepted, "docking's first officer is refused");
                s.Check(Order(other, CommandSource.AutoTrim).Accepted, "another sail is free");
                s.Check(Order(sail, CommandSource.Mod(mod)).Accepted, "the holder's own order goes through");
                s.Check(Order(sail, CommandSource.Player("scenario")).Accepted, "the Captain's order goes through");
                yield return s.Seconds(1.5f);
                var captains = made.Last();
                s.Check(captains.Status != CrewTaskStatus.Finished || captains.Result?.Outcome == CrewTaskOutcome.Completed,
                    "the Captain's order isn't stopped by the hold (" + captains.Status + " " + captains.Result + ")");
                s.Note("banner", string.Join(" | ", VirtualCrewApi.Controls.Active.Select(h => h.ToString()).ToArray()));

                s.Step("let go");
                hold.Dispose();
                s.Check(!hold.IsActive && VirtualCrewApi.Controls.Active.Count == 0, "no holds left");
                // The Captain's order above still outranks auto-trim on that halyard (the board's own rule): clear it first.
                foreach (var t in made) mgr.Tasks.Cancel(t, "scenario");
                yield return s.Seconds(1f);
                s.Check(Order(sail, CommandSource.AutoTrim).Accepted, "auto-trim may order it again");
                foreach (var t in made) mgr.Tasks.Cancel(t, "scenario");

                s.Step("a hold left unrenewed lapses");
                VirtualCrewApi.Controls.Hold(ControlKey.Anchor, "vc.scenario.anchor", HoldStrength.Block, mod, null, new RealSeconds(2));
                s.Check(!VirtualCrewApi.Controls.CanAct(ControlKey.Anchor, CommandSource.Crew("kedging")), "kedging may not work the held anchor");
                yield return s.WaitUntil(() => VirtualCrewApi.Controls.Active.Count == 0, 6f, "it lapses");
                s.Check(events.Any(e => e.HolderId == "vc.scenario.anchor" && e.How == "lapsed"), "reported as lapsed");

                s.Step("the pilot on the helm");
                if (mgr.ActivePilotTask != null) mgr.StopPilot();
                Crewman pilot = null;
                yield return s.ReadyCrew(ShipRole.Pilot, c => pilot = c);
                mgr.StartPilot(pilot);
                object ap = Services.Get("Autopilot");
                yield return s.WaitUntil(() => Services.Read(ap, "steeringWheel") as Object != null, 30f, "the autopilot found the helm");
                yield return s.Seconds(1f);
                float start = (float)Services.Call(ap, "GetCurrentHeading");
                Services.Call(ap, "SetPlayerTarget", start + 30f);
                Services.Write(ap, "autopilotEngaged", true);
                var wheel = Services.Read(ap, "steeringWheel") as GPButtonSteeringWheel;
                bool Locked() => wheel && (bool)H.Get(wheel, "locked");
                yield return s.WaitUntil(Locked, 10f, "the pilot holds the wheel");

                var helm = VirtualCrewApi.Controls.Hold(ControlKey.Helm, aim, HoldStrength.Block, mod, "scenario aim");
                yield return s.WaitUntil(() => !Locked(), 3f, "the pilot lets go");
                yield return s.Seconds(1f);
                s.Check(!Locked(), "and stays off it");
                s.Check((bool)Services.Read(ap, "autopilotEngaged"), "the autopilot stays engaged");
                s.Check(Services.Read(ap, "_helmHeldBy") as string == aim, "standing by for " + aim);
                helm.Dispose();
                yield return s.WaitUntil(Locked, 5f, "the pilot takes the wheel again");
                Services.Write(ap, "autopilotEngaged", false);
                mgr.StopPilot();
            }
            finally
            {
                sub.Dispose();
                foreach (var t in made) if (t.Status != CrewTaskStatus.Finished) mgr.Tasks.Cancel(t, "scenario over");
                foreach (var h in VirtualCrewApi.Controls?.Active?.ToList() ?? new List<ControlHoldInfo>()) VirtualCrewApi.Controls.Release(h.Key, h.HolderId);
            }
        }
    }

    /// <summary>A sighting source of the scenario's own: gives what the scenario puts in <see cref="Items"/>.</summary>
    internal sealed class ScenarioSightingSource : ISightingSource
    {
        public ScenarioSightingSource(string kind, string name, SightingImportance importance)
        {
            Kind = kind;
            DisplayName = name;
            DefaultImportance = importance;
        }

        public string Kind { get; }
        public string DisplayName { get; }
        public SightingImportance DefaultImportance { get; }
        public readonly List<SightingCandidate> Items = new List<SightingCandidate>();
        public LookoutObserver Last;
        public int Sweeps;

        public void Sweep(LookoutObserver observer, List<SightingCandidate> into)
        {
            Last = observer;
            Sweeps++;
            into.AddRange(Items);
        }
    }

    /// <summary>
    /// Crew API step G: a mod's raft comes in from past the lookout's range: unseen, then sighted and called
    /// (bark.lookout.sight), made out closer (.identified), lost when it goes (.lost), with an event each time and in
    /// InSight; CanSee agrees with the range; a flare marked SeenInstantly 20 km off is called made out at once, yelled
    /// with the bell for an Alarm kind; an Ignore policy keeps the lookout quiet but not the events; the kinds are rows in
    /// the Lookout's policies.
    /// </summary>
    [Scenario("api.sightings", "at_sea_crewed", Tags = "api,lookout", Dirties = true)]
    public sealed class ApiSightingScenario : Scenario
    {
        public override string Description => "Crew API step G: a mod's sighting source: a raft sighted, made out and lost with lines and events; a flare seen instantly far off, even through a mod's smoke (step M7) that hides a raft; an Ignore policy; the policies rows.";
        public override float TimeoutSec => 240f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            var raft = new ScenarioSightingSource("vc_scenario.raft", "Rafts", SightingImportance.Routine);
            var flare = new ScenarioSightingSource("vc_scenario.flare", "Flares", SightingImportance.Alarm);
            var events = new List<CrewSightingChanged>();
            var sub = VirtualCrewApi.Events.Subscribe<CrewSightingChanged>(events.Add);
            try
            {
                s.Step("a lookout posted, two sources registered");
                TaskKit.Internal("ChatterSystem", "SetAlwaysBark", true);
                Crewman lookout = null;
                yield return s.ReadyCrew(ShipRole.Lookout, c => lookout = c);
                if (mgr.ActiveLookoutTask != null) mgr.StopLookout();
                yield return null;
                mgr.StartLookout(lookout);
                CrewLookout.Register(raft);
                CrewLookout.Register(flare);
                Assert(s, () => CrewLookout.Register(new ScenarioSightingSource("vc_scenario.raft", "Again", SightingImportance.Routine)), "a kind is registered once");
                Assert(s, () => CrewLookout.Register(new ScenarioSightingSource("vc.raft", "Ours", SightingImportance.Routine)), "vc. kinds are refused");
                yield return s.WaitUntil(() => raft.Last != null, 20f, "the source is swept");
                // The first seconds of a watch are quiet: what is in sight then is no news.
                yield return s.Seconds(12f);

                var o = raft.Last;
                const float height = 3f;
                float range = o.RangeFor(height);
                s.Note("range", Mathf.RoundToInt(range) + " m for a " + height + " m raft (lookout " + o.LookoutName + ")");
                s.Require(range > 200f, "the lookout can see some way");
                // A bearing with no land in the way.
                Vector3 dir = Vector3.forward;
                for (int i = 0; i < 16; i++)
                {
                    var d = Quaternion.Euler(0f, i * 22.5f, 0f) * Vector3.forward;
                    if (!o.BehindLand(At(o, d, range * 1.2f), height) && !o.BehindLand(At(o, d, range * 0.2f), height)) { dir = d; break; }
                }

                SightingCandidate Raft(float share) => new SightingCandidate
                {
                    Key = "raft1", WorldPosition = At(raft.Last, dir, range * share), HeightAboveSea = height,
                    Unidentified = "something floating", Identified = "a castaway's raft", IdentifyFraction = 0.4f,
                };

                s.Step("out of range");
                raft.Items.Add(Raft(1.3f));
                yield return s.Seconds(4.5f);
                s.Check(events.Count == 0, "nothing sighted beyond the range");
                s.Check(!CrewLookout.CanSee(At(raft.Last, dir, range * 1.3f), height), "CanSee: no");

                s.Step("sighted");
                yield return SpeechKit.Expect(s, "bark.lookout.sight", () => { raft.Items[0] = Raft(0.7f); }, line =>
                {
                    if (line != null) s.Check(((string)line["text"]).Contains("something floating"), "called as it looks from here");
                }, timeout: 6f, by: lookout.Name);
                s.Check(events.Any(e => e.How == "sighted" && e.Kind == raft.Kind && !e.Identified), "a sighted event, not yet made out");
                s.Check(CrewLookout.CanSee(At(raft.Last, dir, range * 0.7f), height), "CanSee: yes");
                var seen = CrewLookout.InSight().FirstOrDefault(x => x.Kind == raft.Kind);
                s.Check(seen != null && seen.Thing == "something floating", "in InSight (" + seen + ")");
                s.Note("inSight", string.Join(" | ", CrewLookout.InSight().Select(x => x.ToString()).ToArray()));

                s.Step("made out");
                yield return SpeechKit.Expect(s, "bark.lookout.sight.identified", () => { raft.Items[0] = Raft(0.2f); }, line =>
                {
                    if (line != null) s.Check(((string)line["text"]).Contains("a castaway's raft"), "named");
                }, timeout: 6f, by: lookout.Name);
                s.Check(events.Any(e => e.How == "identified" && e.Thing == "a castaway's raft"), "an identified event");

                s.Step("lost");
                yield return SpeechKit.Expect(s, "bark.lookout.sight.lost", () => raft.Items.Clear(), null, timeout: 6f, by: lookout.Name);
                s.Check(events.Any(e => e.How == "lost" && e.Kind == raft.Kind), "a lost event");

                // Step M7: a mod's smoke cuts the lookout's range to a tenth; a flare still shows through it.
                s.Step("smoke");
                CrewLookout.AddVisibility("vc_scenario", (eye, target) => 0.1f);
                int beforeSmoke = events.Count;
                raft.Items.Add(Raft(0.5f));
                yield return s.Seconds(5f);
                s.Check(!events.Skip(beforeSmoke).Any(e => e.How == "sighted" && e.Kind == raft.Kind), "a raft at half range is hidden by the smoke");
                s.Check(!CrewLookout.CanSee(At(raft.Last, dir, range * 0.5f), height), "CanSee: no, through smoke");
                s.Check(CrewLookout.CanSee(At(raft.Last, dir, range * 0.05f), height), "CanSee: yes, close by");
                raft.Items.Clear();

                s.Step("a flare, seen instantly 20 km off");
                yield return SpeechKit.Expect(s, "bark.lookout.sight", () => flare.Items.Add(new SightingCandidate
                {
                    Key = "f1", WorldPosition = At(flare.Last ?? raft.Last, -dir, 20000f), HeightAboveSea = 1f,
                    Unidentified = "a light", Identified = "a distress flare", SeenInstantly = true,
                }), line =>
                {
                    if (line != null) s.Check(((string)line["text"]).Contains("a distress flare"), "made out at once");
                }, timeout: 20f, by: lookout.Name);
                s.Check(events.Any(e => e.Kind == flare.Kind && e.How == "sighted" && e.Identified), "a sighted event, made out (through the smoke)");
                flare.Items.Clear();
                s.Check(CrewLookout.RemoveVisibility("vc_scenario"), "the smoke clears");
                yield return s.Seconds(2.5f);

                s.Step("ignored");
                mgr.Settings.Lookout.SetSightingPolicy(raft.Kind, SightingPolicy.Ignore);
                long mark = s.TraceMark();
                int before = events.Count;
                raft.Items.Add(Raft(0.7f));
                yield return s.WaitUntil(() => events.Skip(before).Any(e => e.How == "sighted"), 6f, "still an event");
                yield return s.Seconds(1.5f);
                s.Check(SpeechKit.Spoke(s, mark, r => r.StartsWith("bark.lookout.sight")).Count == 0, "but nothing said");
                raft.Items.Clear();

                s.Step("the policies rows");
                TaskKit.Internal("LookoutPoliciesDialog", "HarnessAsk");
                string state = (string)TaskKit.Internal("LookoutPoliciesDialog", "State");
                s.Note("policies", state);
                s.Check(state.Contains("Ship Bell") && state.Contains("Rafts") && state.Contains("Flares"), "a row per kind");
                state = (string)TaskKit.Internal("LookoutPoliciesDialog", "HarnessAnswer", 1);
                s.Note("rafts", state);
                s.Check(state.Contains("Leave them be.  (current)"), "the Ignore policy is current");
                TaskKit.Internal("LookoutPoliciesDialog", "HarnessAnswer", 0);
                s.Check(mgr.Settings.Lookout.SightingPolicy(raft.Kind, SightingImportance.Routine) == SightingPolicy.Bell, "set to the bell by answering");
            }
            finally
            {
                sub.Dispose();
                CrewLookout.RemoveVisibility("vc_scenario");
                CrewLookout.Unregister(raft);
                CrewLookout.Unregister(flare);
                TaskKit.Internal("ChatterSystem", "SetAlwaysBark", false);
            }
        }

        private static Vector3 At(LookoutObserver o, Vector3 dir, float metres)
        {
            var p = o.EyePosition + dir.normalized * metres;
            p.y = o.SeaLevel;
            return p;
        }

        private static void Assert(ScenarioContext s, Action act, string what)
        {
            try { act(); s.Check(false, what); }
            catch (ArgumentException) { s.Check(true, what); }
        }
    }

    /// <summary>
    /// Crew API step H: a mod's triggers in the standing orders. "Grappled" strikes a sail and stands in for "Battle",
    /// which would set it half; the orders are saved by id; a superseded trigger waits until its own condition stops;
    /// the first officer says so; a routine on the game's clock runs once across a jump in time.
    /// </summary>
    [Scenario("api.fo_triggers", "at_sea_crewed", Tags = "api,sails,crew", Dirties = true)]
    public sealed class ApiTriggerScenario : Scenario
    {
        public override string Description => "Crew API step H: mods' standing-order triggers (fire, supersede, re-arm, saved by id) and a first officer's routine on the game's clock.";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            var fo = VirtualCrewApi.FirstOfficer;
            s.Require(fo != null, "the API is attached");
            IDisposable routine = null;
            try
            {
                s.Step("a first officer, sails set, two triggers");
                TaskKit.Internal("ChatterSystem", "SetAlwaysBark", true);
                yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
                Crewman officer = null;
                yield return s.ReadyCrew(ShipRole.ChiefOfficer, c => officer = c);
                var sail = mgr.AllSails.FirstOrDefault(x => x.getRealSail() != null && x.getHalyardWinch()?.rope != null);
                s.Require(sail != null, "a sail with a halyard");
                SailPlanDiagnostics.SetHoist(sail, 1f);
                yield return s.WaitUntil(() => sail.getRealSail().currentUnroll > 0.9f, 60f, "the sail is set");
                mgr.SetFirstOfficerAutoTrimEnabled(false);
                mgr.SetFirstOfficerStandingOrdersEnabled(true);
                string id = sail.getDefaultIdentifier();
                if (!fo.Triggers.Any(t => t.Id == "vc_scenario.battle"))
                {
                    fo.RegisterTrigger(new TriggerDefinition { Id = "vc_scenario.battle", DisplayName = "Battle", Group = "Scenario" });
                    fo.RegisterTrigger(new TriggerDefinition { Id = "vc_scenario.grappled", DisplayName = "Grappled", Group = "Scenario",
                        SpokenName = "grappled", Supersedes = new[] { "vc_scenario.battle" } });
                }
                var triggers = StandingOrderTriggers.Current;
                var battle = triggers.StateFor("vc_scenario.battle");
                var grappled = triggers.StateFor("vc_scenario.grappled");
                s.Note("states", battle + ", " + grappled);
                mgr.StandingOrders.Save(battle, id, new StandingOrderTargets { HasHalyard = true, Halyard = 0.5f });
                mgr.StandingOrders.Save(grappled, id, new StandingOrderTargets { HasHalyard = true, Halyard = 0f });
                var vessel = typeof(VirtualCrewManager).GetMethod("GetCurrentVesselData", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(mgr, null);
                var saved = (List<StandingOrderConditionSaveData>)vessel.GetType().GetField("standingOrders").GetValue(vessel);
                s.Check(saved.Any(c => c.trigger == "vc_scenario.grappled" && c.windState == StandingOrderWindState.None), "saved by id");
                s.Equal("Grappled", StandingOrderStates.Label(grappled), "the window's label");

                s.Step("grappled in battle: only the stronger orders");
                long mark = s.TraceMark();
                fo.SetCondition("vc_scenario.battle", true);
                fo.SetCondition("vc_scenario.grappled", true);
                yield return s.WaitUntil(() => sail.getRealSail().currentUnroll < 0.06f, 90f, "the sail is struck");
                // The line is dropped when the Captain is out of earshot, so it is noted, not required.
                var said = SpeechKit.Spoke(s, mark, r => r == "bark.fo.standing_order");
                s.Note("said", said.Count > 0 ? SpeechKit.Describe(said[0]) : "nothing heard (see the log for a drop)");
                yield return s.Seconds(6f);
                s.Check(sail.getRealSail().currentUnroll < 0.06f, "battle's orders don't follow and fight it");

                s.Step("ungrappled, still in battle: battle waits until it stops and starts again");
                fo.SetCondition("vc_scenario.grappled", false);
                yield return s.Seconds(3f);
                s.Check(sail.getRealSail().currentUnroll < 0.06f, "nothing yet");
                fo.SetCondition("vc_scenario.battle", false);
                yield return s.Seconds(2f);
                fo.SetCondition("vc_scenario.battle", true);
                yield return s.WaitUntil(() => Mathf.Abs(sail.getRealSail().currentUnroll - 0.5f) < 0.06f, 90f, "battle sets it half");
                fo.SetCondition("vc_scenario.battle", false);

                s.Step("a routine on the game's clock");
                int ran = 0;
                routine = fo.Every(new GameHours(24), new GameHours(11), () => ran++);
                // GameHours is the game's global clock, not the local solar hour 'hour' sets.
                yield return s.Cmd("time", new { globalHour = 10.8f });
                yield return s.Seconds(2.5f);
                s.Equal(0, ran, "not before eleven");
                yield return s.Cmd("time", new { globalHour = 13f });
                yield return s.WaitUntil(() => ran > 0, 5f, "run after eleven");
                yield return s.Seconds(2.5f);
                s.Equal(1, ran, "once across the jump");
            }
            finally
            {
                routine?.Dispose();
                foreach (var t in new[] { "vc_scenario.battle", "vc_scenario.grappled" })
                    if (fo != null && fo.Triggers.Any(x => x.Id == t)) fo.SetCondition(t, false);
                TaskKit.Internal("ChatterSystem", "SetAlwaysBark", false);
            }
        }
    }

    /// <summary>A mod's operation for the scenario: holds the helm, a stage, then finishes after a few ticks.</summary>
    internal sealed class ScenarioDrill : CrewOperation
    {
        public int Ticks;
        public int Length = 4;
        public override string Label => "Gun drill";
        public override IEnumerable<ControlKey> Holds => new[] { ControlKey.Helm };
        public bool Loaded;
        public int Fired;
        protected override void OnStart()
        {
            Stage = "running out the guns";
            // Step M2: an order beside Stop in the First Officer window.
            SetCommands(new OperationCommand("fire", "Fire a round", () => { Fired++; Loaded = false; }, () => Loaded ? null : "not loaded"));
        }
        protected override void OnTick(double dt)
        {
            if (++Ticks == 2) Stage = "firing a round";
            if (Ticks >= Length) Finish("all guns run out");
        }
    }

    /// <summary>
    /// Crew API step I: a mod's operation started from the First Officer's list, holding the helm while it runs, in
    /// stages, with lines and events; refused while it runs; stopped; and started by a trigger it is attached to.
    /// </summary>
    [Scenario("api.operations", "at_sea_crewed", Tags = "api,crew", Dirties = true)]
    public sealed class ApiOperationScenario : Scenario
    {
        public override string Description => "Crew API step I: a mod's operation: started, in stages, holding the helm, lines and events, refused while running, stopped, and started by a trigger.";
        public override float TimeoutSec => 180f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            var fo = VirtualCrewApi.FirstOfficer;
            var events = new List<CrewOperationChanged>();
            var sub = VirtualCrewApi.Events.Subscribe<CrewOperationChanged>(events.Add);
            ScenarioDrill last = null;
            try
            {
                s.Step("a first officer and an operation offered");
                TaskKit.Internal("ChatterSystem", "SetAlwaysBark", true);
                yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
                Crewman officer = null;
                yield return s.ReadyCrew(ShipRole.ChiefOfficer, c => officer = c);
                if (!fo.Operations.Any(o => o.Id == "vc_scenario.drill"))
                    fo.RegisterOperation(new OperationDefinition
                    {
                        Id = "vc_scenario.drill", DisplayName = "Gun drill",
                        CanStart = ctx => ctx.HasCrew(m => VirtualCrewApi.Crew.IsDeckhand(m)) ? null : "no hands",
                        Create = () => last = new ScenarioDrill(),
                    });
                s.Equal(null, fo.WhyNot("vc_scenario.drill"), "it can start");

                s.Step("started as the Captain would, from the window's list");
                long mark = s.TraceMark();
                var started = mgr.Operations.Start("vc_scenario.drill", CommandSource.Player("first officer window"), out string why);
                s.Require(started != null, "started (" + why + ")");
                s.Check(mgr.Operations.Running.Contains(started), "listed as running");
                s.Check(!VirtualCrewApi.Controls.CanAct(ControlKey.Helm, CommandSource.Crew("pilot")), "the helm is held from the pilot");
                s.Check(VirtualCrewApi.Controls.CanAct(ControlKey.Helm, CommandSource.Mod("vc_scenario")), "not from the mod itself");
                s.Check(fo.StartOperation("vc_scenario.drill", out why) == null && why.Contains("under way"), "refused while running (" + why + ")");
                yield return s.WaitUntil(() => started.Status != OperationStatus.Running, 12f, "it finishes");
                s.Equal(OperationStatus.Finished, started.Status, "finished");
                s.Equal("all guns run out", started.Outcome, "its outcome");
                s.Check(VirtualCrewApi.Controls.CanAct(ControlKey.Helm, CommandSource.Crew("pilot")), "the helm is free again");
                s.Note("events", string.Join(", ", events.Select(e => e.How + (e.Stage != null ? " (" + e.Stage + ")" : "")).ToArray()));
                s.Check(events.Select(e => e.How).SequenceEqual(new[] { "started", "stage", "stage", "finished" }), "started, two stages, finished");
                var said = SpeechKit.Spoke(s, mark, r => r.StartsWith("op."));
                s.Note("said", said.Count == 0 ? "nothing heard (see the log for drops)" : string.Join(" | ", said.Select(SpeechKit.Describe).ToArray()));

                s.Step("stopped");
                var second = fo.StartOperation("vc_scenario.drill", out why);
                s.Require(second != null, "started again (" + why + ")");
                ((ScenarioDrill)second).Length = 1000;
                yield return s.Seconds(1.5f);

                s.Step("an order while it runs (M2)");
                var drill = (ScenarioDrill)second;
                s.Equal("not loaded", mgr.Operations.Give(second, "fire", CommandSource.Player("first officer window")), "greyed while not loaded");
                drill.Loaded = true;
                s.Equal(null, mgr.Operations.Give(second, "fire", CommandSource.Player("first officer window")), "given once loaded");
                s.Equal(1, drill.Fired, "fired once");
                s.Check(events.Any(e => e.How == "order:fire"), "an order event");
                s.Equal("not loaded", second.Give("fire"), "not again until loaded");
                second.Stop("the Captain called it off");
                s.Equal(OperationStatus.Stopped, second.Status, "stopped");
                s.Check(second.StartedBy.Kind == CommandSourceKind.Mod, "started by the mod");

                s.Step("a trigger starts it");
                if (!fo.Triggers.Any(t => t.Id == "vc_scenario.alarm"))
                    fo.RegisterTrigger(new TriggerDefinition { Id = "vc_scenario.alarm", DisplayName = "Alarm", Group = "Scenario" });
                var alarm = StandingOrderTriggers.Current.StateFor("vc_scenario.alarm");
                mgr.StandingOrders.SetOperation(alarm, "vc_scenario.drill", true);
                mgr.SetFirstOfficerStandingOrdersEnabled(true);
                fo.SetCondition("vc_scenario.alarm", true);
                yield return s.WaitUntil(() => mgr.Operations.RunningOf("vc_scenario.drill") != null, 6f, "the trigger starts it");
                var byTrigger = mgr.Operations.RunningOf("vc_scenario.drill");
                if (byTrigger != null)
                {
                    s.Equal(CommandSourceKind.StandingOrders, byTrigger.StartedBy.Kind, "as standing orders");
                    byTrigger.Stop();
                }
                fo.SetCondition("vc_scenario.alarm", false);
                mgr.StandingOrders.SetOperation(alarm, "vc_scenario.drill", false);
            }
            finally
            {
                sub.Dispose();
                foreach (var op in VirtualCrewApi.FirstOfficer?.Running.Where(o => o.Id == "vc_scenario.drill").ToList() ?? new List<CrewOperation>())
                    op.Stop();
                TaskKit.Internal("ChatterSystem", "SetAlwaysBark", false);
            }
        }
    }
}
