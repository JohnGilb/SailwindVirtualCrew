using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Lookout and navigator teamwork: lying moored or anchored at a port with a compass aboard, the lookout on watch
    /// calls the compass bearing (16 points) of every other island they have in sight at full certainty, and the
    /// navigator writes it in the board book as a heading-only entry from this port, like a Scrambled Seas heading hint.
    /// Land in sight is no further than an island can be seen (its fully-sunk distance), so the entry also bounds the
    /// distance. The entry keeps the island's real key and name, but until the crew know the island the book is read as
    /// if it didn't: charts show the land as "???", apart from any port a board lists (BoardLedger.ToKey).
    /// Works with or without Scrambled Seas. Checked by <see cref="ScrambledSeasCharting"/> every two seconds.
    /// </summary>
    internal static class LookoutBearings
    {
        private const string Phase = "LookoutBearings";
        /// <summary>The game's default fully-sunk distance (IslandHorizon.fullySunkDistance), for islands that set none.</summary>
        private const float DefaultSightMeters = 10000f;
        private const float ToolRescanSeconds = 60f;

        private static float _nextToolRescan;

        internal static void Check()
        {
            var mgr = VirtualCrewManager.Instance;
            var lookout = mgr?.Lookout;
            if (lookout == null || !GameState.playing || mgr.IsPanicActive || !VirtualCrewManager.IsCurrentBoatMooredOrAnchored())
                return;
            var navigator = mgr.Crew.FirstOrDefault(c => c.Role == ShipRole.Navigator);
            if (navigator == null || !HasCompass())
                return;
            if (!VirtualCrewManager.TryFindNearbyIsland(out var here) || here == null || !IslandNaming.IsPort(here))
                return;
            var tracker = IslandDistanceTracker.instance;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (tracker?.islands == null || !boat)
                return;

            string hereKey = LookoutVisibility.GetIslandKey(here);
            string hereName = IslandNaming.DisplayName(here);
            IslandNaming.TryGetPort(here, out var herePort);
            var fresh = new List<(BoardSightingSaveData entry, IslandHorizon island, double bearing)>();
            foreach (var island in tracker.islands)
            {
                if (island == null || island == here || mgr.GetLookoutCertainty(island) < 1f)
                    continue;
                string key = LookoutVisibility.GetIslandKey(island);
                if (string.IsNullOrEmpty(key) || key == hereKey)
                    continue;
                Vector3 d = island.GetPosition() - boat.position;
                double bearing = Math.Atan2(d.x, d.z) * 180 / Math.PI;
                if (bearing < 0) bearing += 360;
                IslandNaming.TryGetPort(island, out var port);
                float sight = island.fullySunkDistance > 0f ? island.fullySunkDistance : DefaultSightMeters;
                var e = new BoardSightingSaveData
                {
                    source = BoardLedger.LookoutSource, hint = "Heading", sectors = 16, sector = BoardLedger.SectorOf(bearing, 16), miles = -1,
                    originIsland = hereKey, destinationIsland = key, originPort = herePort ? herePort.portIndex : -1, destinationPort = port ? port.portIndex : -1,
                    originName = hereName, destinationName = IslandNaming.DisplayName(island), day = GameState.day, observer = lookout.Name,
                    maxMiles = (float)(sight / (BoardLedger.MetresPerDegree / BoardLedger.ChartMilesPerDegree)),
                };
                var known = ScrambledSeasCharting.Ledger.Find(e);
                // Already in the book on this point: nothing new (and no re-solve).
                if (known != null && known.sector == e.sector && known.sectors == e.sectors)
                    continue;
                ScrambledSeasCharting.Ledger.Record(e);
                fresh.Add((e, island, bearing));
            }
            if (fresh.Count == 0)
                return;

            CrewDebugLog.Info(Phase, lookout.Name + " gave " + navigator.Name + " " + fresh.Count + " bearing(s) from " + hereName + ": "
                + string.Join(", ", fresh.Select(f => f.entry.destinationName + " " + CompassWords.Point16(f.bearing)).ToArray()) + ".");
            var first = fresh[0];
            bool visited = ScrambledSeasCharting.KnownToCaptain(first.entry.destinationIsland);
            var ctx = CrewChats.Situation()
                .Set("bearing16", CompassWords.Point16(first.bearing)).Set("bearing8", CompassWords.Point8(first.bearing))
                .Set("island", visited ? first.entry.destinationName : "land").Set("visited", visited)
                .Set("here", hereName).Set("count", fresh.Count).Set("navigator", navigator.Name);
            ChatterSystem.TrySay(lookout, "bark.lookout.bearing", ctx, 1.0, null, 0, force: true);
            ChatterSystem.TrySay(navigator, "bark.nav.lookout_bearing", ctx.Set("lookout", lookout.Name), 1.0, null, 0, force: true);
        }

        /// <summary>A compass, chronocompass or sun compass aboard (rescanning now and then while none is found).</summary>
        private static bool HasCompass()
        {
            var tools = NavigatorTools.Instance;
            if (tools == null)
                return false;
            if (tools.HasCompass || tools.Has(Instruments.Chronocompass) || tools.Has(Instruments.SunCompass))
                return true;
            if (Time.realtimeSinceStartup < _nextToolRescan)
                return false;
            _nextToolRescan = Time.realtimeSinceStartup + ToolRescanSeconds;
            tools.ScanForTools();
            return tools.HasCompass || tools.Has(Instruments.Chronocompass) || tools.Has(Instruments.SunCompass);
        }
    }
}
