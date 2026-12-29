using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>A way out of harbour, or why there is none.</summary>
    internal sealed class DeparturePlan
    {
        internal DepartureRoute Route;
        /// <summary>The way out as the First Officer draws it (<see cref="DockingSketches"/>); null without one.</summary>
        internal DockingSketch Sketch;
        internal DepartureRefusal Refusal;
        /// <summary>With no way out: what is to blame, as the crew tell the Captain.</summary>
        internal DepartureTrouble Trouble;
        /// <summary>For the log.</summary>
        internal string Note;
    }

    /// <summary>The same reading of the harbour as for docking, for the way out (docs/Departure.md).</summary>
    internal static partial class DockingSurvey
    {
        /// <summary>Seconds the tide is looked ahead for: until she is well out.</summary>
        private const float DepartureSeconds = 900f;
        /// <summary>The same for the water by the docks: she is soon away, and it is looked at again before the lines go.</summary>
        private const float ByTheDocksSeconds = 120f;
        /// <summary>Water to spare for the waves by the docks, the most first: she floats there already, whatever it is.</summary>
        private static readonly float[] DockTroughs = { 0.7f, 0.4f, 0.15f };

        /// <summary>
        /// The island she lies at: the nearest whose own sounding the Captain has and reaches to her. Null, and why, when there is
        /// none: as for docking, the crew only work her through waters that have been sounded.
        /// </summary>
        internal static string IslandHere(out string why)
        {
            why = "no vessel";
            var top = CrewBoatContextResolver.GetActiveTopBoat();
            var tracker = IslandDistanceTracker.instance;
            var service = NavigatorMapService.Instance;
            if (!top || service == null) return null;
            var islands = tracker != null && tracker.islands != null ? tracker.islands.Where(i => i != null) : UnityEngine.Object.FindObjectsOfType<IslandHorizon>();
            why = "no sounding of these waters";
            foreach (var island in islands.OrderBy(i => (i.transform.position - top.position).sqrMagnitude).Take(6))
            {
                string key = LookoutVisibility.GetIslandKey(island);
                var survey = service.HasSurvey(key) ? service.Survey(key) : null;
                if (survey == null || !Within(survey, Flat(top.position - island.transform.position))) continue;
                if (IslandSurveyCapture.Ready(island, out why)) return key;
            }
            return null;
        }

        /// <summary>
        /// Plans the way out to open water. She lies made fast with the quay on one side (<paramref name="quay"/>: null when none is
        /// close enough to shove off from), or with <paramref name="underWay"/> she is off it already and goes on as she is. The
        /// island is looked over first unless it has been. With <paramref name="willTrim"/> the sails are yet to be set and trimmed before
        /// she is let go, so how they are sheeted now doesn't count. The task never throws; it is null when they can't start now.
        /// </summary>
        internal static Task<DeparturePlan> BeginDeparture(string islandKey, MooringSide? quay, bool underWay, ICollection<Sail> planned, float bearing, out string why, bool willTrim = false)
        {
            if (_reading != null && _readingOf == islandKey)
            {
                why = null;
                return PlanDeparture(islandKey, _reading, quay, underWay, planned, bearing, willTrim);
            }
            var done = new TaskCompletionSource<DeparturePlan>();
            bool started = IslandSurveyCapture.Begin(FindIsland(islandKey), reading =>
            {
                _reading = reading;
                _readingOf = islandKey;
                PlanDeparture(islandKey, reading, quay, underWay, planned, bearing, willTrim).ContinueWith(t => done.TrySetResult(t.Result));
            }, problem => done.TrySetResult(NoDeparture("couldn't look the island over: " + problem)), out why);
            return started ? done.Task : null;
        }

        private static DeparturePlan NoDeparture(string note) => new DeparturePlan { Refusal = DepartureRefusal.NoRoute, Note = note };

        /// <summary>
        /// For the log: how far the model heels her in this wind as she lies, against the heel now, and what that costs her helm,
        /// with the sails as sheeted and as trimmed their best.
        /// </summary>
        private static string Heeling(ShipModel model, DockingWind wind, float heading)
        {
            float off = wind.From - heading;
            float sheeted = model.Heeled(model.AsSheeted ?? model.Sails, off, wind.Speed, out float sheetedHelm);
            float best = model.Heeled(model.Sails, off, wind.Speed, out float bestHelm);
            string now = WindAngleUtils.TryGetHeelAngle(out float heel) ? heel.ToString("0") : "?";
            return "Stiffness " + (model.HeelStiffness / 1000f).ToString("0") + " kN m: heels her " + sheeted.ToString("0") + " deg as sheeted ("
                + (sheetedHelm / 1000f).ToString("0.0") + " kN m to " + (sheetedHelm < 0 ? "port" : "starboard") + "), " + best.ToString("0") + " deg trimmed ("
                + (bestHelm / 1000f).ToString("0.0") + " kN m); heeled " + now + " deg now.";
        }

        private static Task<DeparturePlan> PlanDeparture(string islandKey, IslandSurvey reading, MooringSide? quay, bool underWay, ICollection<Sail> planned, float bearing, bool willTrim)
        {
            HarbourInput input;
            DockingShip ship;
            ShipModel model;
            DepartureStart lying;
            DockingWind wind;
            float higher = 0f;
            try
            {
                if (!TryRead(islandKey, reading, planned, out input, out ship, out model, out var position, out string why))
                    return Task.FromResult(NoDeparture(why));
                if (model == null) return Task.FromResult(NoDeparture("how she sails can't be worked out"));
                if (willTrim) model = model.Trimmed();
                var context = CrewBoatContextResolver.Resolve();
                lying = new DepartureStart { X = position.x, Z = position.y, Heading = context.TopBoat.eulerAngles.y };
                if (underWay && context.Rigidbody)
                {
                    var velocity = context.Rigidbody.velocity;
                    lying.Ahead = Vector3.Dot(velocity, context.TopBoat.forward);
                    lying.Aside = Vector3.Dot(velocity, context.TopBoat.right);
                    lying.Turning = context.Rigidbody.angularVelocity.y * Mathf.Rad2Deg;
                }
                float seaNow = SeaNow() - SimpleTidesBridge.DefaultSeaLevel();
                var tide = Tide(reading);
                if (tide != null)
                {
                    float hours = DockingSurvey.AwakeHoursASecond(), lowest = input.SeaLevel;
                    input.SeaLevel = Mathf.Max(lowest, Mathf.Min(seaNow, tide.Lowest(DepartureSeconds * hours)));
                    higher = Mathf.Max(0f, Mathf.Max(lowest, Mathf.Min(seaNow, tide.Lowest(ByTheDocksSeconds * hours))) - input.SeaLevel);
                }
                wind = WindNow(ship);
            }
            catch (Exception e)
            {
                return Task.FromResult(NoDeparture("couldn't read the harbour: " + e));
            }
            CrewDebugLog.Debug(Phase, "Planning the way out of " + islandKey + " from " + lying.X.ToString("0") + ", " + lying.Z.ToString("0") + " heading " + lying.Heading.ToString("0")
                + (underWay ? ", making " + lying.Ahead.ToString("0.0") + " m/s" : quay == null ? ", no quay beside her" : ", quay to " + quay)
                + ": sea " + input.SeaLevel.ToString("0.00") + " m (" + higher.ToString("0.00") + " higher while by the docks), " + input.Vessels.Count + " other vessels; wind from " + wind.From.ToString("0") + " at " + wind.Speed.ToString("0.0")
                + " m/s, no closer than " + wind.Limit.ToString("0") + " degrees, " + (wind.MayTack ? "may tack" : "no tacking") + (willTrim ? "; sails to be trimmed first" : "") + ". " + Heeling(model, wind, lying.Heading));
            return Task.Run(() =>
            {
                try
                {
                    var plan = new DeparturePlan();
                    DockingHarbour harbour = null;
                    List<DepartureStart> starts = null;
                    DeparturePlan Drawn()
                    {
                        plan.Sketch = DockingSketch.Out(harbour.Picture(), plan.Route, NavigatorMapRules.Aspect);
                        return plan;
                    }
                    foreach (float trough in DockTroughs)
                    {
                        input.TroughAtDocks = Math.Min(trough, input.Trough) - higher; // more water there counts as less to spare
                        harbour = new DockingHarbour(input, ship);
                        starts = underWay || quay == null ? new List<DepartureStart> { lying }
                            : DepartureShove.Starts(harbour, ship, lying, quay == MooringSide.Starboard);
                        plan.Route = starts.Count == 0 ? null : DeparturePlanner.Plan(harbour, ship, model, wind, starts, out plan.Refusal, bearing);
                        if (starts.Count == 0) plan.Refusal = DepartureRefusal.NoRoom;
                        plan.Note = starts.Count + " ways of lying, " + Math.Min(trough, input.Trough).ToString("0.00") + " m to spare for waves at the docks";
                        if (plan.Route != null) return Drawn();
                    }
                    if (starts.Count > 0)
                    {
                        // Better a scrape along the quay than no way out: slow as she is, it does her no harm.
                        plan.Route = DeparturePlanner.Plan(harbour, ship, model, wind, starts, out plan.Refusal, bearing, mayRub: true);
                        plan.Note += ", rubbing along the quay if need be";
                        if (plan.Route != null) return Drawn();
                    }
                    plan.Trouble = DepartureDiagnosis.Explain(harbour, ship, model, wind, starts, plan.Refusal);
                    return plan;
                }
                catch (Exception e)
                {
                    return NoDeparture("planning failed: " + e);
                }
            });
        }
    }
}
