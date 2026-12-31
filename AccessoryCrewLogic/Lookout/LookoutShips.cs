using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The other ships the posted lookout can see (docs/LookoutShipReport.md), swept for every two seconds with or
    /// without a window or speech: the game's NPC boats, boats moored or for sale, the Captain's other ships, and Economy
    /// Overhaul's traders. A new one under way is called out, and rings the bell if the Captain wants it to.
    /// </summary>
    internal sealed class LookoutShips
    {
        internal static LookoutShips Instance => CrewRuntime.Current?.LookoutShips;

        private const string Phase = "LookoutShips";
        private const float SweepSeconds = 2f;
        /// <summary>After the watch begins, what comes into view is what was there already (ships are still being drawn after a load).</summary>
        private const float SettleSeconds = 10f;
        /// <summary>Real seconds without a lookout before the next one starts afresh; a change of watch takes less.</summary>
        private const float WatchGapSeconds = 10f;
        private const float StraySearchSeconds = 120f;
        /// <summary>A ship farther than this above or below the sea is put away, not afloat (Economy Overhaul parks its copies 2 km down).</summary>
        internal const float AfloatMetres = 50f;
        /// <summary>The game stops moving its own boats past this distance from the player (BoatHorizon).</summary>
        private const float NpcFreezeMetres = 1000f;
        private const float NpcArrivedMetres = 30f;
        private const float MaxMastHeight = 60f;
        private const int TerrainMask = 1 << 14;
        private const string TraderMark = "(trader)";

        private sealed class Hull
        {
            internal int Id;
            internal Transform Root;
            internal Renderer[] Renderers;
            internal NPCBoatController Npc;
            internal BoatDamage Damage;
            internal string Type;
            internal float MastHeight;
        }

        // By instance id; null for an object that isn't a ship, so it is only looked at once.
        private readonly Dictionary<int, Hull> _hulls = new Dictionary<int, Hull>();
        private readonly ShipContacts _contacts = new ShipContacts();
        // Whose colors each trader flies, by instance id, as of the last sweep.
        private Dictionary<int, string> _colors = new Dictionary<int, string>();
        private readonly List<Transform> _strays = new List<Transform>();
        private List<ShipSighting> _inSight = new List<ShipSighting>();
        private float _nextSweep, _lastSweep, _quietUntil, _nextStraySearch;
        private float _lastWatched = float.NegativeInfinity;
        private double _lastBellHours = double.NegativeInfinity;

        /// <summary>The ships in sight at the last sweep, in report order, without those the Captain has the lookout ignore.</summary>
        internal IReadOnlyList<ShipSighting> InSight => _inSight;

        /// <summary>The ship as last seen, or null when she is out of sight.</summary>
        internal ShipSighting Find(int id) => _inSight.FirstOrDefault(s => s.Id == id);

        /// <summary>Forget every ship and when the bell last rang (a load, or the harness).</summary>
        internal void Reset()
        {
            _hulls.Clear();
            _colors.Clear();
            TraderColors.Reset();
            _strays.Clear();
            _contacts.Clear();
            _inSight = new List<ShipSighting>();
            _nextSweep = _nextStraySearch = 0f;
            _lastWatched = float.NegativeInfinity;
            _lastBellHours = double.NegativeInfinity;
        }

        internal void Tick()
        {
            if (Time.time < _nextSweep)
                return;
            _nextSweep = Time.time + SweepSeconds;

            if (!GameState.playing || GameState.currentlyLoading)
            {
                Reset();
                return;
            }
            var lookout = VirtualCrewManager.Instance?.Lookout;
            if (lookout == null)
            {
                _inSight = new List<ShipSighting>();
                return;
            }
            // While the game moves its origin the ships and the offset disagree; the next sweep covers the time missed.
            if (FlotillaSea.Shifting)
                return;
            if (Time.unscaledTime - _lastWatched > WatchGapSeconds)
            {
                _contacts.Clear();
                _quietUntil = Time.time + SettleSeconds;
                _lastSweep = Time.time;
            }
            _lastWatched = Time.unscaledTime;
            Sweep(lookout);
        }

        private void Sweep(Crewman lookout)
        {
            var world = Refs.shiftingWorld;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            var own = CrewBoatContextResolver.GetActiveTopBoat();
            if (!world || !boat)
            {
                _inSight = new List<ShipSighting>();
                return;
            }

            Vector3 eye = LookoutReport.GetObservationEyePosition(lookout);
            float zoom = VirtualCrewManager.Instance.GetLookoutSpyglassZoom();
            float threshold = LookoutVisibility.GetEffectiveVisibilityThreshold(lookout, zoom);
            float sea = DockingSurvey.SeaNow();
            Vector3 player = LookoutReport.GetPlayerPosition();
            Vector3 offset = FloatingOriginManager.instance.outCurrentOffset;

            var drawn = new List<ShipFix>();
            var hulls = new List<Hull>();
            foreach (var root in Roots(world))
            {
                if (root == own || !root.gameObject.activeInHierarchy || Mathf.Abs(root.position.y - sea) > AfloatMetres)
                    continue;
                var hull = HullOf(root);
                if (hull == null || hull.Damage && hull.Damage.sunk || !IsDrawn(hull))
                    continue;

                Vector3 to = root.position - eye;
                to.y = 0f;
                var fix = new ShipFix
                {
                    Id = hull.Id,
                    Distance = to.magnitude,
                    Range = ShipSightings.VisibleRange(hull.MastHeight, threshold, eye.y - sea)
                        * Api.CrewLookout.VisibilityBetween(eye, new Vector3(root.position.x, sea + hull.MastHeight, root.position.z)),
                    Sailing = IsFrozenUnderSail(hull, player),
                };
                // The floating origin moves the shifting world's children and leaves the parent at zero, so a place relative to
                // the parent jumps 512 m at each shift. The game's own offset takes that out.
                fix.X = (double)root.position.x - offset.x;
                fix.Z = (double)root.position.z - offset.z;
                fix.Hidden = fix.Distance <= fix.Range * ShipContacts.LoseFactor
                    && Physics.Linecast(eye, new Vector3(root.position.x, sea + hull.MastHeight, root.position.z), TerrainMask, QueryTriggerInteraction.Ignore);
                drawn.Add(fix);
                hulls.Add(hull);
            }

            _colors = TraderColors.Now();
            double hours = CrewReactions.GameHoursNow;
            float seconds = Time.time - _lastSweep;
            _lastSweep = Time.time;
            var news = _contacts.Update(drawn, seconds, hours, Time.time < _quietUntil);
            _inSight = ShipSightings.Ordered(hulls.Where(h => _contacts.InSight(h.Id) && !IsIgnored(h.Root)).Select(h => Sighting(h, boat)));

            // Ignored ships are still kept track of, so one unmarked while in sight is not called as new.
            var ship = news.Select(Find).FirstOrDefault(s => s != null);
            if (ship != null)
                Report(ship, hours);
        }

        private static bool IsIgnored(Transform root) =>
            VesselIdentity.IsOwned(root) && VirtualCrewManager.Instance.Vessels.IsLookoutIgnored(VesselIdentity.KeyFor(root));

        // The nearest new ship is called; others sighted in the same sweep are in the report.
        private void Report(ShipSighting ship, double hours)
        {
            bool bell = ShipBellRules.Rings(VirtualCrewManager.Instance.Settings.Lookout.RingBellForShips,
                MooringLocator.IsCurrentBoatMooredFast(), hours - _lastBellHours);
            CrewDebugLog.Debug(Phase, "new ship: " + Describe(ship) + (bell ? ", bell" : ""));
            if (bell)
            {
                _lastBellHours = hours;
                CrewNavigationCoordinator.Instance.RingLookoutShipBell();
            }
            RoleWatch.LookoutSail(ship, bell);
        }

        // ------------------------------------------------------------------ the ships of the world

        // Ships stand directly under the shifting world; any NPC boat that doesn't is searched for now and then.
        private IEnumerable<Transform> Roots(Transform world)
        {
            foreach (var root in WorldRoots.All())
                yield return root;

            if (Time.unscaledTime >= _nextStraySearch)
            {
                _nextStraySearch = Time.unscaledTime + StraySearchSeconds;
                _strays.Clear();
                foreach (var npc in Object.FindObjectsOfType<NPCBoatController>())
                    if (npc.transform.parent != world)
                        _strays.Add(npc.transform);
            }
            foreach (var stray in _strays)
                if (stray)
                    yield return stray;
        }

        private Hull HullOf(Transform root)
        {
            int id = root.GetInstanceID();
            if (_hulls.TryGetValue(id, out var hull))
                return hull;
            return _hulls[id] = IsShip(root) ? new Hull
            {
                Id = id,
                Root = root,
                Renderers = root.GetComponentsInChildren<Renderer>(true).Where(r => !(r is ParticleSystemRenderer)).ToArray(),
                Npc = root.GetComponent<NPCBoatController>(),
                Damage = root.GetComponent<BoatDamage>(),
                Type = VesselNames.Spoken(root.name),
            } : null;
        }

        internal static bool IsShip(Transform root)
        {
            var purchasable = root.GetComponent<PurchasableBoat>();
            if (purchasable && purchasable.isHouse)
                return false;
            return SpeechRules.IsVesselName(root.name) || root.name.EndsWith(TraderMark, System.StringComparison.Ordinal)
                || root.GetComponent<BoatRefs>() || root.GetComponent<NPCBoatController>();
        }

        // Whether any of her shows; measures her masts the first time. Not by her sails: a cloth's bounds reach far past it.
        private static bool IsDrawn(Hull hull)
        {
            if (!hull.Renderers.Any(Shows))
                return false;
            if (hull.MastHeight <= 0f)
            {
                var shown = hull.Renderers.Where(Shows).ToList();
                var rigid = shown.Where(r => r is MeshRenderer).ToList();
                hull.MastHeight = Mathf.Min(MaxMastHeight, (rigid.Count > 0 ? rigid : shown).Max(r => r.bounds.max.y) - hull.Root.position.y);
            }
            return true;
        }

        private static bool Shows(Renderer r) => r && r.enabled && r.gameObject.activeInHierarchy;

        private static bool IsFrozenUnderSail(Hull hull, Vector3 player) =>
            hull.Npc && hull.Npc.currentTarget
            && Vector3.Distance(hull.Root.position, player) > NpcFreezeMetres
            && Vector3.Distance(hull.Root.position, hull.Npc.currentTarget.position) > NpcArrivedMetres;

        private ShipSighting Sighting(Hull hull, Transform boat)
        {
            Vector3 to = hull.Root.position - boat.position;
            to.y = 0f;
            string given = VesselIdentity.GivenName(hull.Root);
            return new ShipSighting
            {
                Id = hull.Id,
                Name = given ?? hull.Type,
                Own = given != null,
                Colors = given == null && _colors.TryGetValue(hull.Id, out string colors) ? colors : null,
                Bearing = ShipWatch.Bearing(to),
                Distance = to.magnitude,
                Course = ShipWatch.Bearing(hull.Root.forward),
                UnderWay = _contacts.UnderWay(hull.Id),
            };
        }

        // ------------------------------------------------------------------ logs and the harness

        private static string Describe(ShipSighting s) =>
            s.Ship + " " + (s.Colors == null ? "" : "(" + (s.Colors.Length > 0 ? s.Colors : "no colors") + ") ") + CompassWords.Point16(s.Bearing) + " " + Mathf.RoundToInt((float)s.Distance) + "m "
            + (s.UnderWay ? "heading " + CompassWords.Point8(s.Course) : "still");

        /// <summary>Harness: the ships in sight, one to a line.</summary>
        internal static string Describe() =>
            string.Join("\n", (Instance?.InSight ?? new List<ShipSighting>()).Select(Describe).ToArray());

        /// <summary>Harness: every ship drawn, in sight or not, with her masthead height.</summary>
        internal static string DescribeHulls() =>
            string.Join("\n", (Instance?._hulls.Values ?? Enumerable.Empty<Hull>()).Where(h => h != null && h.Root)
                .Select(h => h.Root.name + " | " + h.Type + " | mast " + h.MastHeight.ToString("0.0") + " | drawn " + IsDrawn(h)
                    + " | in sight " + Instance._contacts.InSight(h.Id)).ToArray());

        internal static void ResetForHarness() => Instance?.Reset();
    }
}
