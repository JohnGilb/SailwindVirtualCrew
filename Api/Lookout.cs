using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// A kind of thing the lookout watches for, for a mod (docs/CrewApi.md, Lookout: sighting sources). Register it
    /// with <see cref="CrewLookout.Register"/>; while a lookout is posted it is swept every 2 seconds.
    /// </summary>
    public interface ISightingSource
    {
        /// <summary>"dw.pirate": your mod's id, a dot, the kind. Also the Lookout's policies row and the line sections' key.</summary>
        string Kind { get; }
        /// <summary>"Pirates": the policies row.</summary>
        string DisplayName { get; }
        SightingImportance DefaultImportance { get; }
        /// <summary>Add what exists near the boat, seen or not: the lookout decides what is seen.</summary>
        /// <remarks>Called every 2 seconds while a lookout is posted. Give what you already track; don't search the
        /// scene here. Leave out what is far beyond <see cref="LookoutObserver.RangeFor"/> (a few times it, as a spyglass
        /// adds range) rather than checking sight yourself: the lookout does the land checks.</remarks>
        void Sweep(LookoutObserver observer, List<SightingCandidate> into);
    }

    /// <summary>One thing a source gives the lookout to look for.</summary>
    public struct SightingCandidate
    {
        /// <summary>Stable while it exists: memory and "lost sight" go by it.</summary>
        public string Key;
        public Vector3 WorldPosition;
        /// <summary>What can be seen of it above the sea, metres: a mast, smoke, a bottle's 0.2 m.</summary>
        public float HeightAboveSea;
        /// <summary>What it is called before it is made out: "a sail", "something floating".</summary>
        public string Unidentified;
        /// <summary>What it is called once made out: "a pirate brig", "a message in a bottle".</summary>
        public string Identified;
        /// <summary>Made out at this share of the range it can be seen at (0 to 1; 0.4 if left at 0).</summary>
        public float IdentifyFraction;
        /// <summary>The Captain may send the pilot to it. Kept for the lookout's mark, which doesn't take it yet.</summary>
        public bool CanBeMarked;
        /// <summary>The lookout can't miss it (a flare, a gun's flash, a hail): called and made out at the next sweep, whatever the range, land or watch.</summary>
        public bool SeenInstantly;
        /// <summary>More {tokens} for its lines, beside {thing}, {bearing8}, {bearing16} and {distance}.</summary>
        public IDictionary<string, string> Tokens;
    }

    /// <summary>
    /// How clear the air is between two points (world space), from 0 (nothing seen through it) to 1 (clear): smoke from
    /// a broadside, a fog bank. It multiplies how far the lookout sees along that line.
    /// </summary>
    /// <remarks>Cost: called for each thing the lookout looks at, every sweep (land every few seconds, ships and mods'
    /// sightings every 2 seconds): keep it to arithmetic over what you already track, with no physics.</remarks>
    public delegate float VisibilityFactor(Vector3 eye, Vector3 target);

    /// <summary>The posted lookout, as a source's sweep sees them.</summary>
    public sealed class LookoutObserver
    {
        private readonly float _threshold;

        internal LookoutObserver(string lookoutName, Vector3 eye, float sea, float threshold, Transform boat)
        {
            LookoutName = lookoutName;
            EyePosition = eye;
            SeaLevel = sea;
            _threshold = threshold;
            Boat = boat;
        }

        public string LookoutName { get; }
        /// <summary>The lookout's eye, world space.</summary>
        public Vector3 EyePosition { get; }
        /// <summary>The sea's height under the boat, world space.</summary>
        public float SeaLevel { get; }
        /// <summary>The crew's boat.</summary>
        public Transform Boat { get; }

        /// <summary>How far off this lookout could see something standing <paramref name="heightAboveSea"/> metres high, terrain aside.</summary>
        /// <remarks>Cost: cheap (arithmetic).</remarks>
        public float RangeFor(float heightAboveSea) =>
            (float)ShipSightings.VisibleRange(Math.Max(0f, heightAboveSea), _threshold, EyePosition.y - SeaLevel);

        /// <summary>Whether land stands between the lookout and the top of something at <paramref name="world"/>.</summary>
        /// <remarks>Cost: a physics linecast. Fine for a few things a sweep; not for hundreds a frame.</remarks>
        public bool BehindLand(Vector3 world, float heightAboveSea) =>
            Physics.Linecast(EyePosition, new Vector3(world.x, SeaLevel + heightAboveSea, world.z), ModSightings.TerrainMask, QueryTriggerInteraction.Ignore);

        /// <summary>
        /// How clear the air is from the lookout to the top of something at <paramref name="world"/>: every mod's
        /// <see cref="VisibilityFactor"/> multiplied (1 with none).
        /// </summary>
        /// <remarks>Cost: one call of each registered factor.</remarks>
        public float ClearAirTo(Vector3 world, float heightAboveSea) =>
            CrewLookout.VisibilityBetween(EyePosition, new Vector3(world.x, SeaLevel + heightAboveSea, world.z));

        /// <summary>Whether this lookout could see it now: in range (smoke and fog included) and not behind land.</summary>
        /// <remarks>Cost: a physics linecast when in range (out of range costs nothing), and the visibility factors.</remarks>
        public bool CanSee(Vector3 world, float heightAboveSea)
        {
            Vector3 to = world - EyePosition;
            to.y = 0f;
            return to.magnitude <= RangeFor(heightAboveSea) * ClearAirTo(world, heightAboveSea) && !BehindLand(world, heightAboveSea);
        }
    }

    /// <summary>The lookout, for other mods: register sighting sources, and ask what is in sight.</summary>
    public static class CrewLookout
    {
        private static readonly List<ISightingSource> _sources = new List<ISightingSource>();
        private static readonly List<KeyValuePair<string, VisibilityFactor>> _visibility = new List<KeyValuePair<string, VisibilityFactor>>();

        /// <summary>
        /// Smoke, fog or anything else that hinders the lookout (docs/CrewApi.md, Smoke and fog): <paramref name="factor"/>
        /// multiplies how far he sees along each line of sight, for land, ships and every mod's sightings alike. One per
        /// <paramref name="owner"/> (your mod's id): adding again replaces it. Things marked
        /// <see cref="SightingCandidate.SeenInstantly"/> (a flare, a gun's flash) are seen whatever it says.
        /// </summary>
        /// <remarks>Cost: see <see cref="VisibilityFactor"/>. Remove it when the air clears rather than returning 1.</remarks>
        public static void AddVisibility(string owner, VisibilityFactor factor)
        {
            if (string.IsNullOrEmpty(owner)) throw new ArgumentException("give your mod's id", nameof(owner));
            if (factor == null) throw new ArgumentNullException(nameof(factor));
            _visibility.RemoveAll(p => p.Key == owner);
            _visibility.Add(new KeyValuePair<string, VisibilityFactor>(owner, factor));
        }

        /// <summary>Takes <paramref name="owner"/>'s factor away. False if it had none.</summary>
        public static bool RemoveVisibility(string owner) => _visibility.RemoveAll(p => p.Key == owner) > 0;

        /// <summary>Every factor between two world points, multiplied: 1 with none. A factor that throws is reported and dropped.</summary>
        internal static float VisibilityBetween(Vector3 eye, Vector3 target)
        {
            if (_visibility.Count == 0)
                return 1f;
            float total = 1f;
            for (int i = 0; i < _visibility.Count; i++)
            {
                var pair = _visibility[i];
                try
                {
                    total *= SightFactors.Clamp(pair.Value(eye, target));
                }
                catch (Exception ex)
                {
                    ApiHost.ReportFailure("visibility " + pair.Key, ex);
                    _visibility.RemoveAt(i--);
                }
            }
            return total;
        }

        internal static IReadOnlyList<ISightingSource> Sources => _sources;

        /// <summary>Adds a kind for the lookout to watch for. Throws for a bad or taken kind.</summary>
        public static void Register(ISightingSource source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            string kind = source.Kind;
            int dot = kind?.IndexOf('.') ?? -1;
            if (string.IsNullOrEmpty(kind) || dot <= 0 || dot == kind.Length - 1 || kind.Contains("|"))
                throw new ArgumentException("a kind is your mod's id, a dot and a name: 'dw.pirate' (no '|')", nameof(source));
            if (kind.StartsWith("vc.", StringComparison.Ordinal))
                throw new ArgumentException("kinds starting 'vc.' are Virtual Crew's own", nameof(source));
            if (string.IsNullOrEmpty(source.DisplayName))
                throw new ArgumentException("give the kind a display name for the Lookout's policies", nameof(source));
            if (_sources.Any(s => s.Kind == kind))
                throw new ArgumentException("the kind '" + kind + "' is already registered", nameof(source));
            _sources.Add(source);
        }

        public static bool Unregister(ISightingSource source)
        {
            bool removed = _sources.Remove(source);
            if (removed)
                ModSightings.Instance?.Forget(source.Kind);
            return removed;
        }

        /// <summary>
        /// Everything the posted lookout has in sight now: land ("vc.land"), other ships ("vc.ship") and every source's
        /// sightings. Empty with no lookout posted.
        /// </summary>
        /// <remarks>Cost: expensive. It locates every island the lookout remembers, may take a spyglass look to name
        /// them, and builds new lists. Call it when you need an answer (a player's question, a decision), never every
        /// frame; for your own kinds, follow <see cref="CrewSightingChanged"/> instead.</remarks>
        public static IReadOnlyList<SightingInfo> InSight()
        {
            var list = new List<SightingInfo>();
            if (VirtualCrewManager.Instance?.Lookout == null)
                return list;
            foreach (var land in LookoutReports.Sightings())
                list.Add(new SightingInfo("vc.land", land.Key, land.Named ? land.Name : "land", land.Identified, land.Bearing, land.Distance, true));
            foreach (var ship in LookoutReports.Ships())
                list.Add(new SightingInfo("vc.ship", ship.Id.ToString(), ship.AShip, true, ship.Bearing, ship.Distance, false));
            var mods = ModSightings.Instance;
            if (mods != null)
                list.AddRange(mods.InSight);
            return list;
        }

        /// <summary>
        /// Whether the posted lookout could see something <paramref name="heightAboveSea"/> metres high at
        /// <paramref name="world"/> now (range, spyglass, land in the way). False with no lookout posted.
        /// </summary>
        /// <remarks>Cost: moderate. It finds the lookout's eye each call, then as <see cref="LookoutObserver.CanSee"/>:
        /// a linecast. For many points at once, do it inside your <see cref="ISightingSource.Sweep"/> with the observer
        /// you are given.</remarks>
        public static bool CanSee(Vector3 world, float heightAboveSea) => ModSightings.Observer()?.CanSee(world, heightAboveSea) ?? false;
    }
}
