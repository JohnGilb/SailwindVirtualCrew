using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// A mod's source of stations (docs/CrewApi.md, Stations). Asked for the boat's stations whenever VC builds its
    /// station list: when the crew's boat changes, the NavMesh is rebuilt, the player rescans in the Workstation
    /// Customizer, or the mod calls <see cref="CrewStations.Invalidate"/>.
    /// </summary>
    public interface IStationProvider
    {
        /// <summary>The mod's id; every key it gives starts with it and a dot: "dw.gun@3.1,0.4".</summary>
        string ModId { get; }

        /// <summary>The stations on <paramref name="boat"/> (the boat's root). Return none for a boat that has none.</summary>
        /// <remarks>Called when the station list is built: on load, on boarding another boat, and after
        /// <see cref="CrewStations.Invalidate"/>. Not per frame, so it may search the boat, but it delays that build.</remarks>
        IEnumerable<StationSpec> GetStations(Transform boat);
    }

    /// <summary>One of a mod's stations.</summary>
    public sealed class StationSpec
    {
        /// <summary>
        /// Stable across saves and unique: "&lt;ModId&gt;." first. A custom stand point the player sets in the Workstation
        /// Customizer is saved per vessel under this key.
        /// </summary>
        public string Key;
        /// <summary>Shown in the Workstation Customizer: "Larboard long gun 2".</summary>
        public string DisplayName;
        /// <summary>The object worked at. The stand point follows it; destroying it ends the tasks on it.</summary>
        public Transform Anchor;
        /// <summary>Anchor-local stand points, one per team slot (slot 0 first). At least one, unless <see cref="Slots"/> is given.</summary>
        public Vector3[] StandOffsets;
        /// <summary>
        /// Named team places, in place of <see cref="StandOffsets"/> (which are then ignored): a gun's captain, loader
        /// and tackle men. The first is the lead's and can't be optional. Stages name them in
        /// <see cref="WorkStage.Slot"/> and <see cref="SlotWork.Slot"/>.
        /// </summary>
        public StationSlot[] Slots;
        /// <summary>Anchor-local point the crew face (the breech).</summary>
        public Vector3 FaceTowardLocal;
        /// <summary>Optional: the role that usually works here ("dw.gunner"). Informational for now.</summary>
        public string RoleHint;
    }

    /// <summary>
    /// One named place in a station's team (docs/CrewApi.md, Teams and moving guns). The team fills required places
    /// first, in order, then optional ones in order; the lead does the stages of a place nobody took, standing there.
    /// </summary>
    public sealed class StationSlot
    {
        /// <summary>Unique within the station: "captain", "loader", "tackle-larboard".</summary>
        public string Name;
        /// <summary>Anchor-local stand point.</summary>
        public Vector3 Offset;
        /// <summary>Anchor-local point this place faces.</summary>
        public Vector3 FaceTowardLocal;
        /// <summary>The team can start without anyone here (never the first place).</summary>
        public bool Optional;

        public StationSlot() { }

        public StationSlot(string name, Vector3 offset, Vector3 faceTowardLocal, bool optional = false)
        {
            Name = name;
            Offset = offset;
            FaceTowardLocal = faceTowardLocal;
            Optional = optional;
        }

        public override string ToString() => Name + (Optional ? " (optional)" : "");

        /// <summary>Why these places are refused, or null.</summary>
        internal static string Check(StationSlot[] slots)
        {
            if (slots == null || slots.Length == 0)
                return "give at least one place";
            if (slots.Any(s => s == null))
                return "a place is null";
            return TeamPlaces.Check(slots.Select(s => s.Name).ToArray(), slots.Select(s => s.Optional).ToArray());
        }
    }

    /// <summary>A station on the crew's boat, built-in or a mod's, as a read-only snapshot.</summary>
    public sealed class StationInfo
    {
        internal StationInfo(string key, string displayName, string modId, bool reachable, bool custom)
        {
            Key = key;
            DisplayName = displayName;
            ModId = modId;
            Reachable = reachable;
            HasCustomLocation = custom;
        }

        public string Key { get; }
        public string DisplayName { get; }
        /// <summary>The providing mod; null for VC's own (helm, rope winches, bilge pumps).</summary>
        public string ModId { get; }
        /// <summary>The stand point landed on deck.</summary>
        public bool Reachable { get; }
        /// <summary>The player moved the stand point in the Workstation Customizer.</summary>
        public bool HasCustomLocation { get; }

        public override string ToString() => Key + (ModId != null ? " (" + ModId + ")" : "") + (Reachable ? "" : " unreachable");
    }

    /// <summary>Stations: register a provider, refresh, and look a station up by key.</summary>
    public static class CrewStations
    {
        /// <summary>
        /// The boat the crew serve: the root providers are given. Not always the one the player stands on (they may be
        /// in a dinghy, or looking at a boat for sale), so use this, not GameState.currentBoat. Null when there is none.
        /// </summary>
        public static Transform CrewBoat => CrewBoatContextResolver.GetActiveTopBoat();

        /// <summary>Adds a provider; its stations join the list on the next build (which this asks for).</summary>
        /// <remarks>Cost: expensive, as <see cref="Invalidate"/>. Once, at start.</remarks>
        public static void Register(IStationProvider provider)
        {
            if (provider == null) throw new ArgumentNullException(nameof(provider));
            string problem = StationCatalog.CheckKey(provider.ModId, provider.ModId + ".x");
            if (problem != null) throw new ArgumentException(problem, nameof(provider));
            lock (ModStations.Providers)
            {
                if (ModStations.Providers.Contains(provider)) return;
                ModStations.Providers.Add(provider);
            }
            Invalidate();
        }

        public static void Unregister(IStationProvider provider)
        {
            bool removed;
            lock (ModStations.Providers)
                removed = ModStations.Providers.Remove(provider);
            if (removed)
                Invalidate();
        }

        /// <summary>
        /// The mod's stations changed (a gun mounted or picked up): the list is built again on next use. Tasks on a
        /// station that is no longer given end as abandoned ("station gone").
        /// </summary>
        /// <remarks>Cost: expensive. The whole list is built again: every provider is asked, and each stand point is
        /// found on deck with physics casts. Call it when your stations really change, not on a timer or every frame;
        /// several changes in one frame need one call.</remarks>
        public static void Invalidate() => CrewNavigationCoordinator.Instance?.RebuildWorkstations();

        /// <summary>
        /// A station by key, for a <see cref="StationTask"/>: built-in ("helm|...") or a mod's. The key is looked up
        /// each time the crew walk there, so the ref stays good across rebuilds and boat changes.
        /// </summary>
        public static CrewStationRef Get(string key) => CrewStationRef.Keyed(key);

        /// <summary>The crew's boat's stations now (builds the list if needed; empty without a boat).</summary>
        /// <remarks>Cost: moderate, a new list each call; expensive the first time after a change, when it builds the
        /// list. Not every frame.</remarks>
        public static IReadOnlyList<StationInfo> OnBoat()
        {
            var nav = CrewNavigationCoordinator.Instance;
            var list = nav?.GetWorkstations();
            if (list == null) return Array.Empty<StationInfo>();
            return list.Select(s => new StationInfo(s.StableKey, s.Id, s.ModId, s.Projected, s.HasCustomLocation)).ToList();
        }
    }

    /// <summary>The plugin's half of mods' stations: asking the providers and placing the stand points.</summary>
    internal static class ModStations
    {
        private const string Phase = "Stations";
        /// <summary>An anchor that moved this far (boat-local) has its stand point projected again.</summary>
        internal const float ReprojectDistance = 0.3f;
        private const float NavSearch = 4f;

        internal static readonly List<IStationProvider> Providers = new List<IStationProvider>();
        private static readonly StationCatalog Catalog = NewCatalog();

        private static StationCatalog NewCatalog()
        {
            var c = new StationCatalog();
            c.Problem += (mod, message) => CrewDebugLog.WarnKeyed("Api", "station:" + message, mod + ": " + message);
            return c;
        }

        internal static void AddTo(List<CrewStation> stations, CrewBoatContext context, ProxyNavMeshNavigationProvider nav)
        {
            List<IStationProvider> providers;
            lock (Providers)
                providers = Providers.ToList();
            if (providers.Count == 0 || context == null || !context.WorldBoat)
                return;

            Catalog.BeginScan();
            Transform boatRoot = context.TopBoat ? context.TopBoat : context.WorldBoat;
            int added = 0;
            foreach (var provider in providers)
            {
                List<StationSpec> specs;
                string modId;
                try
                {
                    modId = provider.ModId;
                    specs = provider.GetStations(boatRoot)?.Where(x => x != null).ToList() ?? new List<StationSpec>();
                }
                catch (Exception ex)
                {
                    ApiHost.ReportFailure(provider.GetType().Assembly.GetName().Name, ex);
                    continue;
                }

                foreach (var spec in specs)
                {
                    if (!Catalog.Accept(modId, spec.Key))
                        continue;
                    bool named = spec.Slots != null;
                    if (!spec.Anchor || (!named && (spec.StandOffsets == null || spec.StandOffsets.Length == 0)))
                    {
                        CrewDebugLog.WarnKeyed("Api", "station-incomplete:" + spec.Key, modId + ": station '" + spec.Key + "' needs an Anchor and a stand offset or slots.");
                        continue;
                    }
                    string slotProblem = named ? StationSlot.Check(spec.Slots) : null;
                    if (slotProblem != null)
                    {
                        CrewDebugLog.WarnKeyed("Api", "station-slots:" + spec.Key, modId + ": station '" + spec.Key + "': " + slotProblem + ".");
                        continue;
                    }
                    var station = new CrewStation
                    {
                        Id = string.IsNullOrEmpty(spec.DisplayName) ? spec.Key : spec.DisplayName,
                        StableKey = spec.Key,
                        TypeName = StationCatalog.TypeNameFor(modId),
                        TransformPath = spec.Anchor.name,
                        ModId = modId,
                        RoleHint = spec.RoleHint,
                        Anchor = spec.Anchor,
                        HadAnchor = true,
                        StandOffsets = named ? spec.Slots.Select(s => s.Offset).ToArray() : spec.StandOffsets.ToArray(),
                        FaceTowardLocal = named ? spec.Slots[0].FaceTowardLocal : spec.FaceTowardLocal,
                        PlaceNames = named ? spec.Slots.Select(s => s.Name).ToArray() : null,
                        PlaceOptional = named ? spec.Slots.Select(s => s.Optional).ToArray() : null,
                        PlaceFaces = named ? spec.Slots.Select(s => s.FaceTowardLocal).ToArray() : null,
                    };
                    Project(station, context, nav);
                    if (VirtualCrewManager.Instance != null
                        && VirtualCrewManager.Instance.TryGetCustomWorkstationLocation(station.StableKey, out var customLocal, out var customRotation))
                    {
                        station.ProjectedLocalStand = customLocal;
                        station.LocalRotation = customRotation;
                        station.Projected = true;
                        station.HasCustomLocation = true;
                    }
                    stations.Add(station);
                    added++;
                }
            }
            if (added > 0)
                CrewDebugLog.Debug(Phase, "Mod stations added count=" + added);
        }

        /// <summary>Slot 0's stand point from the anchor as it is now; Projected says whether it landed on deck.</summary>
        private static void Project(CrewStation station, CrewBoatContext context, ProxyNavMeshNavigationProvider nav)
        {
            Transform boat = context.WorldBoat;
            station.AnchorLocalAtProject = boat.InverseTransformPoint(station.Anchor.position);
            Vector3 requested = boat.InverseTransformPoint(station.Anchor.TransformPoint(station.StandOffsets[0]));
            station.RequestedLocalStand = requested;
            station.Projected = TryProject(requested, nav, out var stand);
            station.ProjectedLocalStand = station.Projected ? stand : requested;
            station.LocalRotation = Facing(station.ProjectedLocalStand, boat.InverseTransformPoint(station.Anchor.TransformPoint(station.FaceTowardLocal)));
        }

        internal static bool Resolve(CrewStation station, int slot, CrewBoatContext context, ProxyNavMeshNavigationProvider nav,
            out Vector3 standLocal, out Quaternion rotationLocal)
        {
            standLocal = station.ProjectedLocalStand;
            rotationLocal = station.LocalRotation;
            if (!station.Anchor)
                return station.Projected;   // a built-in station: as scanned (or the player's custom spot)

            Transform boat = context.WorldBoat;
            if (slot == 0 || station.StandOffsets.Length == 1)
            {
                if (station.HasCustomLocation)
                    return true;   // the player's spot, boat-local, wherever the anchor is now
                if (Vector3.Distance(boat.InverseTransformPoint(station.Anchor.position), station.AnchorLocalAtProject) > ReprojectDistance)
                    Project(station, context, nav);
                standLocal = station.ProjectedLocalStand;
                rotationLocal = station.LocalRotation;
                return station.Projected;
            }

            int place = slot % station.StandOffsets.Length;
            Vector3 requested = boat.InverseTransformPoint(station.Anchor.TransformPoint(station.StandOffsets[place]));
            if (!TryProject(requested, nav, out standLocal))
                return false;
            Vector3 face = station.PlaceFaces != null ? station.PlaceFaces[place] : station.FaceTowardLocal;
            rotationLocal = Facing(standLocal, boat.InverseTransformPoint(station.Anchor.TransformPoint(face)));
            return true;
        }

        private static bool TryProject(Vector3 requestedLocal, ProxyNavMeshNavigationProvider nav, out Vector3 standLocal)
        {
            standLocal = requestedLocal;
            if (nav == null || !nav.IsBaked || !nav.TryGetWorldOnNavMeshQuiet(requestedLocal, NavSearch, out var hit))
                return false;
            standLocal = nav.WorldToProxyLocal(hit);
            return true;
        }

        private static Quaternion Facing(Vector3 from, Vector3 toward)
        {
            Vector3 look = toward - from;
            look.y = 0f;
            return look.sqrMagnitude >= 0.001f ? Quaternion.LookRotation(look.normalized, Vector3.up) : Quaternion.identity;
        }
    }
}
