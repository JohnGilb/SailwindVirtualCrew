using System;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Dead reckoning in the game (docs/DeadReckoning.md): feeds <see cref="DeadReckoningLog"/> the chip readings (with
    /// the ship's head off the compass), the instrument fixes, mooring at an island and casting off, and changes of
    /// vessel; charts an island reached by reckoning. Owned and ticked by <see cref="NavigatorMapService"/>, whose maps
    /// draw the chains.
    /// </summary>
    internal sealed class DeadReckoningService
    {
        private const string Phase = "DeadReckoning";
        private const float CheckInterval = 5f;
        /// <summary>The carried heading instruments: the sun compass is a compass with a gnomon, so all work at any hour.</summary>
        private static readonly string[] HeadingInstruments = { "compass", "sun compass", "chronocompass" };

        internal readonly DeadReckoningLog Log = new DeadReckoningLog();
        private string _vessel;
        private float _checkTimer;

        /// <summary>Set when a chain ends (a new anchor, or arrival): the maps get an update.</summary>
        internal bool ChainEnded { get; set; }

        /// <summary>Set when a chip reading adds a leg: the maps kept current get the new arrow.</summary>
        internal bool LegAdded { get; set; }

        internal void Capture(VirtualCrewSaveData data)
        {
            data.navigatorReckoning = Log.Snapshot();
        }

        internal void Restore(VirtualCrewSaveData data)
        {
            Log.Restore(data.navigatorReckoning);
            _vessel = null;
            _checkTimer = 0f;
            ChainEnded = false;
            LegAdded = false;
        }

        // ------------------------------------------------------------------ events

        /// <summary>The navigator heaved the chip log: a leg at that speed on the ship's head, if a compass is aboard.</summary>
        internal void OnChipReading(NavigationResult result)
        {
            if (result == null || !result.HasSpeed || Log.Open == null)
                return;
            if (!HasHeadingInstrument())
            {
                bool first = Log.NoCompassSince <= 0;
                Log.NoteNoCompass(CrewReactions.GameHoursNow);
                if (first)
                    CrewDebugLog.Debug(Phase, "Chip log read with no compass aboard: no leg, and the reckoning is blind until one is.");
                return;
            }
            var ap = Autopilot.Instance;
            if (ap == null || !CrewBoatContextResolver.GetActiveWorldBoat())
                return;
            float heading = ap.GetCompassHeading();
            int point = DeadReckoningRules.CompassPoint(heading);
            double hours = CrewReactions.GameHoursNow;
            if (!Log.AddLeg(hours, point, result.Knots, result.TakenBy ?? VirtualCrewManager.Instance?.Navigator?.Name))
                return;
            LegAdded = true;
            Announce("reckoning_leg", null, Log.Open.id);
            CrewDebugLog.Debug(Phase, "Leg to " + hours.ToString("0.00") + "h: " + result.Knots.ToString("0.0") + " kn on "
                + DeadReckoningRules.PointDegrees(point).ToString("0.00") + "° (head " + heading.ToString("0.0") + "°).");
        }

        /// <summary>An instrument fix: a new chain from it (one coordinate: with the other as reckoned; a line: from the nearest point on it).</summary>
        internal void OnFix(SightFix fix)
        {
            var result = fix.Result;
            if (fix.Nearest.HasValue)
            {
                var (latitude, longitude, off) = fix.Nearest.Value;
                if (!Log.OnLine(CrewReactions.GameHoursNow, (float)latitude, (float)longitude, CurrentVessel(), (float)off))
                    return;
                ChainEnded = true;
                Announce("reckoning_started", null, Log.Open.id);
                CrewDebugLog.Debug(Phase, "Chain #" + Log.Open.id + " moved onto a line at " + Log.Open.anchorLatitude.ToString("0.000") + ", "
                    + Log.Open.anchorLongitude.ToString("0.000") + ".");
                return;
            }
            if (result == null || result.IsFailure || (!result.HasLatitude && !result.HasLongitude))
                return;
            // The fix is trusted as far as its taker claims (the same bound the Island Log gives a sight of theirs).
            float error = NavigationRules.FixErrorDegrees(result);
            if (Log.OnFix(CrewReactions.GameHoursNow, result.HasLatitude, result.Latitude, result.HasLongitude, result.Longitude, CurrentVessel(), error))
            {
                ChainEnded = true;
                Announce("reckoning_started", null, Log.Open.id);
                CrewDebugLog.Debug(Phase, "Chain #" + Log.Open.id + " from a fix at " + Log.Open.anchorLatitude.ToString("0.000") + ", "
                    + Log.Open.anchorLongitude.ToString("0.000") + ".");
            }
        }

        // ------------------------------------------------------------------ tick

        internal void Tick(float dt)
        {
            _checkTimer += dt;
            if (_checkTimer < CheckInterval)
                return;
            _checkTimer = 0f;
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null)
                return;

            string vessel = CurrentVessel();
            int open = Log.Open?.id ?? 0;
            if (_vessel != null && vessel != _vessel && Log.EndChain())
            {
                ChainEnded = true;
                Announce("reckoning_ended", null, open);
                CrewDebugLog.Debug(Phase, "Changed vessel: the reckoning ends.");
            }
            _vessel = vessel;

            bool moored = VirtualCrewManager.IsCurrentBoatMooredOrAnchored();
            mgr.NavigatorLog.Sessions.Watch(vessel, moored);
            if (moored)
            {
                if (VirtualCrewManager.TryFindNearbyIsland(out var island) && island != null)
                {
                    string key = LookoutVisibility.GetIslandKey(island);
                    if (!string.IsNullOrEmpty(key) && key != Log.PendingIsland)
                        Arrive(island, key);
                }
            }
            else if (Log.PendingIsland != null)
                CastOff(mgr);

            Log.Prune(CrewReactions.GameHoursNow, DeadReckoningRules.MaxKeepHours);
        }

        private void Arrive(IslandHorizon island, string key)
        {
            var ended = Log.ArriveAt(key);
            ChainEnded = true;
            if (ended != null)
                Announce("reckoning_ended", key, ended.id);
            CrewDebugLog.Debug(Phase, "Moored at " + IslandNaming.DisplayName(island) + ": the reckoning waits for casting off.");
            if (ended != null && ended.legs.Count > 0)
            {
                try { ChartByReckoning(ended, island, key); }
                catch (Exception e) { CrewDebugLog.Warn(Phase, "Charting by reckoning failed: " + e.Message); }
            }
        }

        private void CastOff(VirtualCrewManager mgr)
        {
            string key = Log.PendingIsland;
            bool charted = mgr.NavigatorLog.Islands.TryGetValue(key, out var chart) && chart.HasPosition;
            Log.CastOff(CrewReactions.GameHoursNow, CurrentVessel(), charted, charted ? chart.Latitude : 0f, charted ? chart.Longitude : 0f,
                charted ? chart.TrustDegrees : -1f);
            ChainEnded = true;
            Announce("reckoning_started", key, Log.Open.id);
            CrewDebugLog.Debug(Phase, "Cast off from " + key + ": chain #" + Log.Open.id + (charted ? " (charted)" : " (relative to the island)") + ".");
        }

        // ------------------------------------------------------------------ charting by reckoning (section 6)

        /// <summary>
        /// Arrived at an island by reckoning: an island with no sight of its own gets one at the reckoned position (a
        /// chain from a known position), or a distance and bearing from the island the chain left (one known only
        /// relative to it). Both trust it little.
        /// </summary>
        private static void ChartByReckoning(DeadReckoningChainSaveData chain, IslandHorizon island, string key)
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null)
                return;
            string name = IslandNaming.DisplayName(island);
            string navigator = chain.legs.LastOrDefault(l => l != null)?.navigator;
            if (mgr.NavigatorLog.Islands.TryGetValue(key, out var known) && (known.Sights.Count > 0 || known.Exact))
                return;

            if (DeadReckoningRules.TryPosition(chain, out float lat, out float lon))
            {
                mgr.NavigatorLog.AddIslandSight(key, name, new IslandSight
                {
                    Day = GameState.day, Hours = CrewReactions.GameHoursNow,
                    HasLatitude = true, Latitude = lat, HasLongitude = true, Longitude = lon,
                    Navigator = navigator, ClaimedIntelligence = 1, Method = DeadReckoningRules.MethodLabel,
                    // Trusted as far as the run allows: the anchor's error and the reckoning's on the miles run.
                    ErrorDegrees = DeadReckoningRules.ErrorDegrees(chain),
                });
                Coastlines.RequestBake(island);
                CrewDebugLog.Info(Phase, "Charted " + name + " by reckoning at " + lat.ToString("0.000") + ", " + lon.ToString("0.000") + ".");
                return;
            }

            if (string.IsNullOrEmpty(chain.anchorIsland) || chain.anchorIsland == key)
                return;
            DeadReckoningRules.Offset(chain, out double east, out double north);
            double miles = Math.Sqrt(east * east + north * north) * NavigatorMapRules.MilesPerDegree;
            if (miles < 1.0)
                return;
            double bearing = NavigatorMapRules.Bearing(0f, 0f, (float)north, (float)east);
            var from = IslandNaming.FindByKey(chain.anchorIsland);
            IslandNaming.TryGetPort(island, out var port);
            Port fromPort = null;
            if (from != null) IslandNaming.TryGetPort(from, out fromPort);
            var entry = new BoardSightingSaveData
            {
                source = BoardLedger.ReckoningSource, hint = "Heading", sectors = 16, sector = BoardLedger.SectorOf(bearing, 16),
                miles = (int)Math.Round(miles), metresPerMile = (float)(BoardLedger.MetresPerDegree / BoardLedger.ChartMilesPerDegree),
                originIsland = chain.anchorIsland, destinationIsland = key,
                originPort = fromPort ? fromPort.portIndex : -1, destinationPort = port ? port.portIndex : -1,
                originName = from != null ? IslandNaming.DisplayName(from) : chain.anchorIsland, destinationName = name,
                day = GameState.day, observer = navigator,
            };
            ScrambledSeasCharting.Ledger.Record(entry);
            CrewDebugLog.Info(Phase, "Reckoned " + name + " " + entry.miles + " miles " + CompassWords.Point16(bearing) + " of " + entry.originName + ".");
        }

        // ------------------------------------------------------------------ helpers

        private static string CurrentVessel() => VirtualCrewManager.Instance?.CurrentVesselKey;

        // For the Crew API's CrewNavigatorRecordsChanged.
        private static void Announce(string what, string islandKey, int chainId) =>
            CrewRuntime.Publish(new NavigatorRecordsChanged { What = what, IslandKey = islandKey, ChainId = chainId });

        internal static bool HasHeadingInstrument()
        {
            var found = LocatorUtils.FindItemsOnCurrentVessel(HeadingInstruments);
            return found != null && found.Any(f => f);
        }

        /// <summary>The latest reckoned position (a chain from a known position, with way made), and when.</summary>
        internal bool TryCurrentPosition(out float latitude, out float longitude, out double hours) =>
            Log.TryNow(out latitude, out longitude, out hours);
    }
}
