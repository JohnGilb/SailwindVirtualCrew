using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    public enum MooringSide
    {
        Port,
        Starboard
    }

    internal enum MooringBeamAxis
    {
        LocalX,
        LocalZ
    }

    internal sealed class MooringScan
    {
        internal CrewBoatContext Context { get; set; }
        internal BoatMooringRopes MooringRopes { get; set; }
        internal MooringSideMap SideMap { get; set; }
        internal List<MooringRopeInfo> Ropes { get; } = new List<MooringRopeInfo>();
        internal List<MooringDockInfo> Docks { get; } = new List<MooringDockInfo>();
    }

    internal sealed class MooringSideMap
    {
        internal MooringBeamAxis Axis { get; }
        internal bool PortPositive { get; }

        internal MooringSideMap(MooringBeamAxis axis, bool portPositive)
        {
            Axis = axis;
            PortPositive = portPositive;
        }

        internal string AxisName => Axis == MooringBeamAxis.LocalX ? "X" : "Z";

        internal float AxisValue(Vector3 local)
        {
            return Axis == MooringBeamAxis.LocalX ? local.x : local.z;
        }

        internal MooringSide Classify(Vector3 local)
        {
            float value = AxisValue(local);
            return (value > 0f) == PortPositive ? MooringSide.Port : MooringSide.Starboard;
        }
    }

    internal sealed class MooringRopeInfo
    {
        internal int Index { get; set; }
        internal PickupableBoatMooringRope Rope { get; set; }
        internal Vector3 AnchorWorld { get; set; }
        internal Vector3 AnchorLocal { get; set; }
        internal Vector3 CurrentLocal { get; set; }
        internal MooringSide Side { get; set; }
        internal bool IsMoored { get; set; }
    }

    internal sealed class MooringDockInfo
    {
        internal int Index { get; set; }
        internal GPButtonDockMooring Mooring { get; set; }
        internal Vector3 LocalPosition { get; set; }
        internal float DistanceToBoat { get; set; }
        internal bool IsOccupied { get; set; }
        internal MooringSide Side { get; set; }
    }

    internal sealed class MooringPair
    {
        internal MooringRopeInfo Rope { get; set; }
        internal MooringDockInfo Dock { get; set; }
        internal float Distance { get; set; }
    }

    internal sealed class ActiveMooringRoute
    {
        internal MooringRopeInfo Rope { get; set; }
        internal MooringDockInfo Dock { get; set; }
        internal Vector3 BoatAnchorLocal => Rope.AnchorLocal;
        internal Vector3 BoatAnchorWorld => Rope.AnchorWorld;
        internal Vector3 DockWorld => Dock.Mooring.transform.position;
    }

    internal static class MooringLocator
    {
        private const float DockSearchRadius = 90f;
        private const float DockCacheRefreshSeconds = 30f;
        private static readonly FieldInfo SpringAnchorField =
            AccessTools.Field(typeof(PickupableBoatMooringRope), "springAnchor");
        private static readonly List<GPButtonDockMooring> CachedDocks = new List<GPButtonDockMooring>();
        private static float nextDockCacheRefreshRealtime;

        internal static bool TryScan(out MooringScan scan)
        {
            scan = null;
            var context = CrewBoatContextResolver.Resolve();
            if (context == null)
                return false;

            var mooringRopes = context.TopBoat.GetComponent<BoatMooringRopes>()
                ?? context.WorldBoat.GetComponentInParent<BoatMooringRopes>();
            if (mooringRopes == null)
                return false;

            scan = new MooringScan
            {
                Context = context,
                MooringRopes = mooringRopes
            };

            var ropeInfos = BuildRopeInfos(context, mooringRopes);
            scan.SideMap = BuildSideMap(context, ropeInfos);

            foreach (var rope in ropeInfos)
            {
                rope.Side = scan.SideMap.Classify(rope.AnchorLocal);
                scan.Ropes.Add(rope);
            }

            foreach (var dock in BuildDockInfos(context, scan.SideMap))
                scan.Docks.Add(dock);

            return true;
        }

        internal static bool HasAvailableTargets(MooringSide side)
        {
            return GetAvailableRopeCount(side, null) > 0;
        }

        internal static bool HasMooredTargets(MooringSide side)
        {
            return GetMooredRopeCount(side, null) > 0;
        }

        internal static int GetAvailableRopeCount(MooringSide side, IEnumerable<PickupableBoatMooringRope> excludedRopes)
        {
            if (!TryScan(out var scan))
                return 0;

            var excluded = new HashSet<PickupableBoatMooringRope>(excludedRopes ?? Enumerable.Empty<PickupableBoatMooringRope>());
            int freeRopes = scan.Ropes.Count(r => r.Side == side && !r.IsMoored && r.Rope != null && !excluded.Contains(r.Rope));
            int freeDocks = scan.Docks.Count(d => d.Side == side && !d.IsOccupied && d.Mooring != null);
            return Mathf.Min(freeRopes, freeDocks);
        }

        internal static void GetAvailableRopeCounts(
            IEnumerable<PickupableBoatMooringRope> excludedRopes,
            out int portCount,
            out int starboardCount)
        {
            portCount = 0;
            starboardCount = 0;

            using (PerformanceInstrumentation.Measure("MooringLocator.GetAvailableRopeCounts"))
            {
                if (!TryScan(out var scan))
                    return;

                var excluded = new HashSet<PickupableBoatMooringRope>(excludedRopes ?? Enumerable.Empty<PickupableBoatMooringRope>());
                int portRopes = 0;
                int starboardRopes = 0;
                foreach (var rope in scan.Ropes)
                {
                    if (rope.IsMoored || rope.Rope == null || excluded.Contains(rope.Rope))
                        continue;

                    if (rope.Side == MooringSide.Port) portRopes++;
                    else starboardRopes++;
                }

                int portDocks = 0;
                int starboardDocks = 0;
                foreach (var dock in scan.Docks)
                {
                    if (dock.IsOccupied || dock.Mooring == null)
                        continue;

                    if (dock.Side == MooringSide.Port) portDocks++;
                    else starboardDocks++;
                }

                portCount = Mathf.Min(portRopes, portDocks);
                starboardCount = Mathf.Min(starboardRopes, starboardDocks);
            }
        }

        internal static void GetMooredRopeCounts(
            IEnumerable<PickupableBoatMooringRope> excludedRopes,
            out int portCount,
            out int starboardCount)
        {
            portCount = 0;
            starboardCount = 0;

            if (!TryScan(out var scan))
                return;

            var excluded = new HashSet<PickupableBoatMooringRope>(excludedRopes ?? Enumerable.Empty<PickupableBoatMooringRope>());
            foreach (var rope in scan.Ropes)
            {
                if (!rope.IsMoored || rope.Rope == null || excluded.Contains(rope.Rope))
                    continue;

                if (rope.Side == MooringSide.Port) portCount++;
                else starboardCount++;
            }
        }

        internal static bool TryFindAvailableRopes(MooringSide side, IEnumerable<PickupableBoatMooringRope> excludedRopes, out List<MooringRopeInfo> ropes)
        {
            ropes = new List<MooringRopeInfo>();
            if (!TryScan(out var scan))
                return false;

            var excluded = new HashSet<PickupableBoatMooringRope>(excludedRopes ?? Enumerable.Empty<PickupableBoatMooringRope>());
            int freeDockCount = scan.Docks.Count(d => d.Side == side && !d.IsOccupied && d.Mooring != null);
            if (freeDockCount <= 0)
                return false;

            ropes = scan.Ropes
                .Where(r => r.Side == side && !r.IsMoored && r.Rope != null && !excluded.Contains(r.Rope))
                .OrderBy(r => r.AnchorLocal.x)
                .ThenBy(r => r.AnchorLocal.z)
                .Take(freeDockCount)
                .ToList();

            return ropes.Count > 0;
        }

        internal static bool TryFindMooredRopes(MooringSide side, IEnumerable<PickupableBoatMooringRope> excludedRopes, out List<MooringRopeInfo> ropes)
        {
            ropes = new List<MooringRopeInfo>();
            if (!TryScan(out var scan))
                return false;

            var excluded = new HashSet<PickupableBoatMooringRope>(excludedRopes ?? Enumerable.Empty<PickupableBoatMooringRope>());
            ropes = scan.Ropes
                .Where(r => r.Side == side && r.IsMoored && r.Rope != null && !excluded.Contains(r.Rope))
                .OrderBy(r => r.AnchorLocal.x)
                .ThenBy(r => r.AnchorLocal.z)
                .ToList();

            return ropes.Count > 0;
        }

        internal static bool TryFindRope(PickupableBoatMooringRope targetRope, out MooringRopeInfo ropeInfo)
        {
            ropeInfo = null;
            if (!targetRope || !TryScan(out var scan))
                return false;

            ropeInfo = scan.Ropes.FirstOrDefault(r => r.Rope == targetRope);
            return ropeInfo != null;
        }

        /// <summary>What a sailor calls the line: "port bow line".</summary>
        internal static string SpokenName(PickupableBoatMooringRope rope) =>
            !rope ? "line" : MooringLineNames.Spoken(rope.name, TryFindRope(rope, out var info) ? info.Side.ToString() : null);

        internal static bool TryFindClosestDock(PickupableBoatMooringRope targetRope, MooringSide side, out MooringDockInfo dockInfo)
        {
            dockInfo = null;
            if (!targetRope || !TryScan(out var scan))
                return false;

            Vector3 ropeWorld = GetRopeAnchorWorld(targetRope);
            dockInfo = scan.Docks
                .Where(d => d.Side == side && !d.IsOccupied && d.Mooring != null)
                .OrderBy(d => Vector3.Distance(ropeWorld, d.Mooring.transform.position))
                .FirstOrDefault();

            return dockInfo != null;
        }

        /// <summary>
        /// The free lines on <paramref name="side"/> paired with free cleats so that no two lines cross: the plan keeps
        /// the fore-and-aft order of lines and cleats as they lie now, so it stays uncrossed however far the vessel
        /// drifts along the dock before the lines are thrown. Cleats already promised to other lines are left out.
        /// </summary>
        internal static bool TryFindUncrossedPairs(
            MooringSide side,
            IEnumerable<PickupableBoatMooringRope> excludedRopes,
            IEnumerable<GPButtonDockMooring> reservedDocks,
            out List<MooringPair> pairs)
        {
            pairs = new List<MooringPair>();
            if (!TryScan(out var scan))
                return false;

            var excluded = new HashSet<PickupableBoatMooringRope>(excludedRopes ?? Enumerable.Empty<PickupableBoatMooringRope>());
            var reserved = new HashSet<GPButtonDockMooring>(reservedDocks ?? Enumerable.Empty<GPButtonDockMooring>());
            var ropes = scan.Ropes
                .Where(r => r.Side == side && !r.IsMoored && r.Rope != null && !excluded.Contains(r.Rope))
                .ToList();
            var docks = scan.Docks
                .Where(d => d.Side == side && !d.IsOccupied && d.Mooring != null && !reserved.Contains(d.Mooring))
                .ToList();
            if (ropes.Count == 0 || docks.Count == 0)
                return false;

            // Fore-and-aft is whichever local axis is not the beam.
            bool alongZ = scan.SideMap.Axis == MooringBeamAxis.LocalX;
            var plan = SailwindVirtualCrew.Core.MooringHeaveRules.PlanUncrossedLines(
                ropes.Select(r => alongZ ? r.AnchorLocal.z : r.AnchorLocal.x).ToList(),
                docks.Select(d => alongZ ? d.LocalPosition.z : d.LocalPosition.x).ToList(),
                (i, j) => Vector3.Distance(ropes[i].AnchorWorld, docks[j].Mooring.transform.position));

            for (int i = 0; i < ropes.Count; i++)
            {
                if (plan[i] < 0)
                    continue;
                var dock = docks[plan[i]];
                pairs.Add(new MooringPair
                {
                    Rope = ropes[i],
                    Dock = dock,
                    Distance = Vector3.Distance(ropes[i].AnchorWorld, dock.Mooring.transform.position)
                });
            }

            return pairs.Count > 0;
        }

        /// <summary>The cleat <paramref name="planned"/> for a line, if it is still there and free; else the nearest free one.</summary>
        internal static bool TryFindPlannedDock(
            PickupableBoatMooringRope targetRope,
            MooringSide side,
            GPButtonDockMooring planned,
            out MooringDockInfo dockInfo)
        {
            dockInfo = null;
            if (planned && TryScan(out var scan))
            {
                dockInfo = scan.Docks.FirstOrDefault(d => d.Mooring == planned && !d.IsOccupied);
                if (dockInfo != null)
                    return true;
            }

            return TryFindClosestDock(targetRope, side, out dockInfo);
        }

        internal static bool IsCurrentBoatMoored()
        {
            if (!TryScan(out var scan))
                return false;

            return scan.Ropes.Any(r => r.IsMoored && r.Rope != null);
        }

        internal static bool IsCurrentBoatMooredFast()
        {
            var context = CrewBoatContextResolver.Resolve();
            if (context == null)
                return false;

            var mooringRopes = context.TopBoat.GetComponent<BoatMooringRopes>()
                ?? context.WorldBoat.GetComponentInParent<BoatMooringRopes>();
            if (mooringRopes == null || mooringRopes.ropes == null)
                return false;

            foreach (var rope in mooringRopes.ropes)
                if (rope && rope.IsMoored())
                    return true;

            return false;
        }

        /// <summary>Lying at anchor: not being hauled on it (a kedge).</summary>
        internal static bool IsCurrentBoatAnchoredFast() => TryGetCurrentAnchor(out _);

        /// <summary>The anchor the current boat lies to, set on the bottom; false when she isn't anchored (or is kedging).</summary>
        internal static bool TryGetCurrentAnchor(out Anchor anchor)
        {
            anchor = null;
            var context = CrewBoatContextResolver.Resolve();
            if (context == null)
                return false;

            var mooringRopes = context.TopBoat.GetComponent<BoatMooringRopes>()
                ?? context.WorldBoat.GetComponentInParent<BoatMooringRopes>();
            if (mooringRopes == null || !mooringRopes.anchor || !mooringRopes.anchor.IsSet() || KedgeOperation.IsKedge(mooringRopes.anchor))
                return false;
            anchor = mooringRopes.anchor;
            return true;
        }

        internal static bool TryFindActiveRoute(Vector3 fromWorld, out ActiveMooringRoute route)
        {
            route = null;
            if (!TryScan(out var scan))
                return false;

            var mooredRopes = scan.Ropes
                .Where(r => r.IsMoored && r.Rope != null)
                .ToList();
            var occupiedDocks = scan.Docks
                .Where(d => d.IsOccupied && d.Mooring != null)
                .ToList();

            if (mooredRopes.Count == 0 || occupiedDocks.Count == 0)
                return false;

            route = mooredRopes
                .Select(r => new
                {
                    Rope = r,
                    Dock = occupiedDocks
                        .OrderBy(d => Vector3.Distance(r.Rope.transform.position, d.Mooring.transform.position))
                        .FirstOrDefault(),
                    Distance = Vector3.Distance(fromWorld, r.AnchorWorld)
                })
                .Where(x => x.Dock != null)
                .OrderBy(x => x.Distance)
                .Select(x => new ActiveMooringRoute { Rope = x.Rope, Dock = x.Dock })
                .FirstOrDefault();

            return route != null;
        }

        internal static bool TryFindActiveRoute(PickupableBoatMooringRope targetRope, out ActiveMooringRoute route)
        {
            route = null;
            if (!targetRope || !TryScan(out var scan))
                return false;

            var rope = scan.Ropes.FirstOrDefault(r => r.Rope == targetRope && r.IsMoored);
            if (rope == null)
                return false;

            var dock = scan.Docks
                .Where(d => d.IsOccupied && d.Mooring != null)
                .OrderBy(d => Vector3.Distance(targetRope.transform.position, d.Mooring.transform.position))
                .FirstOrDefault();
            if (dock == null)
                return false;

            route = new ActiveMooringRoute { Rope = rope, Dock = dock };
            return true;
        }

        private static int GetMooredRopeCount(MooringSide side, IEnumerable<PickupableBoatMooringRope> excludedRopes)
        {
            if (!TryScan(out var scan))
                return 0;

            var excluded = new HashSet<PickupableBoatMooringRope>(excludedRopes ?? Enumerable.Empty<PickupableBoatMooringRope>());
            return scan.Ropes.Count(r => r.Side == side && r.IsMoored && r.Rope != null && !excluded.Contains(r.Rope));
        }

        private static List<MooringRopeInfo> BuildRopeInfos(CrewBoatContext context, BoatMooringRopes mooringRopes)
        {
            var ropes = new List<MooringRopeInfo>();
            if (mooringRopes.ropes == null)
                return ropes;

            for (int i = 0; i < mooringRopes.ropes.Length; i++)
            {
                var rope = mooringRopes.ropes[i];
                if (!rope)
                    continue;

                Vector3 anchorWorld = GetRopeAnchorWorld(rope);
                ropes.Add(new MooringRopeInfo
                {
                    Index = i,
                    Rope = rope,
                    AnchorWorld = anchorWorld,
                    AnchorLocal = context.WorldBoat.InverseTransformPoint(anchorWorld),
                    CurrentLocal = context.WorldBoat.InverseTransformPoint(rope.transform.position),
                    IsMoored = rope.IsMoored()
                });
            }

            return ropes;
        }

        private static List<MooringDockInfo> BuildDockInfos(CrewBoatContext context, MooringSideMap sideMap)
        {
            Vector3 boatPosition = context.TopBoat.position;
            using (PerformanceInstrumentation.Measure("MooringLocator.BuildDockInfos"))
            {
                var docks = GetCachedDocks();
                var result = new List<MooringDockInfo>();

                foreach (var dock in docks)
                {
                    if (!dock || !dock.gameObject.activeInHierarchy || IsBoatOwnedDock(context, dock))
                        continue;

                    Vector3 local = context.WorldBoat.InverseTransformPoint(dock.transform.position);
                    float distance = Vector3.Distance(boatPosition, dock.transform.position);
                    if (distance > DockSearchRadius)
                        continue;

                    result.Add(new MooringDockInfo
                    {
                        Index = result.Count,
                        Mooring = dock,
                        LocalPosition = local,
                        DistanceToBoat = distance,
                        IsOccupied = dock.spring != null && dock.spring.connectedBody != null,
                        Side = sideMap.Classify(local)
                    });
                }

                result.Sort((a, b) => a.DistanceToBoat.CompareTo(b.DistanceToBoat));
                for (int i = 0; i < result.Count; i++)
                    result[i].Index = i;

                return result;
            }
        }

        private static List<GPButtonDockMooring> GetCachedDocks()
        {
            if (Time.realtimeSinceStartup >= nextDockCacheRefreshRealtime)
                RefreshDockCache();
            else
                CachedDocks.RemoveAll(d => !d);

            return CachedDocks;
        }

        private static void RefreshDockCache()
        {
            using (PerformanceInstrumentation.Measure("MooringLocator.RefreshDockCache"))
            {
                CachedDocks.Clear();
                CachedDocks.AddRange(Object.FindObjectsOfType<GPButtonDockMooring>());
                CachedDocks.RemoveAll(d => !d);
                nextDockCacheRefreshRealtime = Time.realtimeSinceStartup + DockCacheRefreshSeconds;
            }
        }

        /// <summary>Every dock cleat in the loaded scenes (refreshed now and then).</summary>
        internal static IEnumerable<GPButtonDockMooring> KnownDocks()
        {
            return GetCachedDocks();
        }

        internal static void InvalidateDockCache()
        {
            nextDockCacheRefreshRealtime = 0f;
        }

        internal static void RegisterDock(GPButtonDockMooring dock)
        {
            if (dock && !CachedDocks.Contains(dock))
                CachedDocks.Add(dock);
        }

        internal static void UnregisterDock(GPButtonDockMooring dock)
        {
            if (dock)
                CachedDocks.Remove(dock);
        }

        private static bool IsBoatOwnedDock(CrewBoatContext context, GPButtonDockMooring dock)
        {
            if (context == null || dock == null)
                return true;

            Transform dockTransform = dock.transform;
            return (context.TopBoat && dockTransform.IsChildOf(context.TopBoat))
                || (context.WorldBoat && dockTransform.IsChildOf(context.WorldBoat));
        }

        private static MooringSideMap BuildSideMap(CrewBoatContext context, List<MooringRopeInfo> ropes)
        {
            MooringBeamAxis axis = MooringBeamAxis.LocalX;
            bool portPositive = false;

            if (ropes.Count >= 2)
            {
                float xRange = ropes.Max(r => r.AnchorLocal.x) - ropes.Min(r => r.AnchorLocal.x);
                float zRange = ropes.Max(r => r.AnchorLocal.z) - ropes.Min(r => r.AnchorLocal.z);
                axis = zRange < xRange ? MooringBeamAxis.LocalZ : MooringBeamAxis.LocalX;
            }

            var leftSamples = ropes
                .Where(r => r.Rope.name.ToLowerInvariant().Contains("left"))
                .Select(r => AxisValue(axis, r.AnchorLocal))
                .ToList();
            var rightSamples = ropes
                .Where(r => r.Rope.name.ToLowerInvariant().Contains("right"))
                .Select(r => AxisValue(axis, r.AnchorLocal))
                .ToList();

            if (leftSamples.Count > 0 && rightSamples.Count > 0)
                portPositive = leftSamples.Average() > rightSamples.Average();
            else
                portPositive = axis == MooringBeamAxis.LocalZ;

            if (IsCog(context))
                portPositive = !portPositive;

            return new MooringSideMap(axis, portPositive);
        }

        private static bool IsCog(CrewBoatContext context)
        {
            string topName = context != null && context.TopBoat ? context.TopBoat.name.ToLowerInvariant() : "";
            string worldName = context != null && context.WorldBoat ? context.WorldBoat.name.ToLowerInvariant() : "";
            return topName.Contains("medi small") || worldName.Contains("medi small") || topName.Contains("cog") || worldName.Contains("cog");
        }

        private static float AxisValue(MooringBeamAxis axis, Vector3 local)
        {
            return axis == MooringBeamAxis.LocalX ? local.x : local.z;
        }

        internal static Vector3 GetRopeAnchorWorld(PickupableBoatMooringRope rope)
        {
            var boatRigidbody = rope.GetBoatRigidbody();
            if (boatRigidbody != null && SpringAnchorField != null)
            {
                object value = SpringAnchorField.GetValue(rope);
                if (value is Vector3 springAnchor)
                    return boatRigidbody.transform.TransformPoint(springAnchor);
            }

            return rope.transform.position;
        }
    }
}
