using System;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A navigator answering the Captain's look (docs/NavigatorMaps.md 2.1). When the look focus fires on a navigator
    /// they report the last fix (look.nav.fix, or stale / latitude-only / none), then the last chip log speed
    /// (look.nav.log) when the log has been heaved on this vessel; if the Captain keeps looking, the tide
    /// (look.nav.tide.*, only with Simple Tides installed); the course made good since the day before (look.nav.cmg); and, while the Pilot holds for a First Officer
    /// destination, its bearing and distance from the last fix (look.nav.dest). Fixes come from the voyage track the
    /// navigators share; the words carry the navigator's precision (their reading error).
    /// </summary>
    internal static class NavigatorReports
    {
        private const string Phase = "Chatter";
        /// <summary>Seconds of quiet after a report before the next tier, while still looked at.</summary>
        private const float TierGap = 1.5f;
        /// <summary>Seconds of quiet between the fix and the chip log speed, both the first report.</summary>
        private const float LogGap = 0.6f;
        /// <summary>A fix older than this is "stale" (dead reckoning since).</summary>
        private const double StaleHours = 36.0;

        private static string _crewId;
        private static int _tier;
        private static float _quietSince = -1f;
        private static bool _hurry;
        private static bool _logPending;

        internal static bool Active => _crewId != null;

        /// <summary>The Captain hailed the navigator mid-report: the next report follows as soon as they're quiet.</summary>
        internal static void Hurry() => _hurry = _crewId != null;

        /// <summary>This navigator is reporting to the Captain (looked at, mid-report).</summary>
        internal static bool IsTalkingTo(Crewman c) => c != null && _crewId == c.Id;

        /// <summary>The look focus fired on <paramref name="c"/>, a navigator: the first report.</summary>
        internal static string Begin(Crewman c)
        {
            _crewId = c.Id;
            _tier = 1;
            _quietSince = -1f;
            _logPending = VirtualCrewManager.Instance != null && VirtualCrewManager.Instance.TryGetLastChipLogReading(out _, out _);
            return SayFix(c);
        }

        /// <summary>Each frame with whoever is looked at now: further reports while the same navigator stays in view.</summary>
        internal static void Tick(Crewman lookedAt)
        {
            if (_crewId == null)
                return;
            if (lookedAt == null || lookedAt.Id != _crewId)
            {
                Reset();
                return;
            }
            if (!ChatterSystem.CanTalk(lookedAt))
            {
                _quietSince = -1f; // still speaking
                return;
            }
            if (_quietSince < 0f)
                _quietSince = PlayClock.Now;
            if (_logPending)
            {
                // Still the first report: the speed follows the fix after a breath.
                if (PlayClock.Now - _quietSince < LogGap)
                    return;
                _quietSince = -1f;
                _logPending = false;
                SayLog(lookedAt);
                return;
            }
            if (PlayClock.Now - _quietSince < TierGap && !_hurry)
                return;
            _quietSince = -1f;
            _hurry = false;
            _tier++;
            if (_tier == 2)
            {
                if (SimpleTidesBridge.TryNow(out var tide))
                {
                    SayTide(lookedAt, tide);
                    return;
                }
                _tier++; // no tides: straight on to the course
            }
            if (_tier == 3)
                SayCourse(lookedAt);
            else if (_tier == 4 && HasChartedDestination)
                SayDestination(lookedAt);
            else
                Reset();
        }

        /// <summary>
        /// Ordered from the command wheel: the whole report at once (the fix or reckoning, the chip log speed, the
        /// tide, the course made good, and the destination while the pilot holds for one), yelled down to the Captain.
        /// </summary>
        internal static string GiveFullReport(Crewman c)
        {
            Reset();
            var report = new YelledReport(c, Phase);
            SayFix(c, report);
            var mgr = VirtualCrewManager.Instance;
            if (mgr != null && mgr.TryGetLastChipLogReading(out _, out _))
                SayLog(c, report);
            if (SimpleTidesBridge.TryNow(out var tide))
                SayTide(c, tide, report);
            SayCourse(c, report);
            if (HasChartedDestination)
                SayDestination(c, report);
            return report.Result;
        }

        /// <summary>The pilot holds for an island on the chart: the lookout's mark has no position to work from.</summary>
        private static bool HasChartedDestination =>
            Autopilot.Instance != null && Autopilot.Instance.HasDestination && !Autopilot.Instance.destinationIsMark;

        internal static void Reset()
        {
            _crewId = null;
            _tier = 0;
            _quietSince = -1f;
            _hurry = false;
            _logPending = false;
        }

        // ------------------------------------------------------------------ the reports

        internal static string SayFix(Crewman c, YelledReport report = null)
        {
            var service = NavigatorMapService.Instance;
            var fix = service?.LatestFix();
            var ctx = CrewChats.Situation();
            string key;
            // The log heaved with no compass aboard since the last leg: the reckoning is blind from then on.
            var reckoning = service?.Reckoning;
            double blindSince = reckoning?.Log.NoCompassSince ?? 0;
            if (blindSince > 0 && (fix == null || blindSince > NavigationRules.FixHours(fix)))
            {
                bool hasPosition = reckoning.TryCurrentPosition(out float lastLat, out float lastLon, out double lastHours);
                ctx.Set("age", NavigatorMapRules.SayAge(Math.Max(0, CrewReactions.GameHoursNow - blindSince)))
                   .Set("has_position", hasPosition ? "yes" : "no");
                if (hasPosition)
                    ctx.Set("position", Position(lastLat, lastLon, NavigationRules.MaxErrorDegrees(c.Intelligence)))
                       .Set("fixage", NavigatorMapRules.SayAge(Math.Max(0, CrewReactions.GameHoursNow - lastHours)));
                return Say(c, "look.nav.dr.nocompass", ctx, report);
            }
            // Dead reckoning newer than the last fix (docs/DeadReckoning.md 7): where the reckoning puts us.
            if (TryReckoning(fix, out float drLat, out float drLon, out double drHours))
            {
                double since = Math.Max(0, CrewReactions.GameHoursNow - drHours);
                ctx.Set("position", Position(drLat, drLon, NavigationRules.MaxErrorDegrees(c.Intelligence)))
                   .Set("age", NavigatorMapRules.SayAge(since))
                   .Set("fixage", fix == null ? "" : NavigatorMapRules.SayAge(Math.Max(0, CrewReactions.GameHoursNow - NavigationRules.FixHours(fix))))
                   .Set("has_fix", fix != null ? "yes" : "no");
                return Say(c, "look.nav.dr", ctx, report);
            }
            if (fix == null)
                key = "look.nav.fix.none";
            else
            {
                double hoursAgo = Math.Max(0, CrewReactions.GameHoursNow - NavigationRules.FixHours(fix));
                float error = NavigationRules.MaxErrorDegrees(c.Intelligence);
                ctx.Set("age", NavigatorMapRules.SayAge(hoursAgo));
                if (fix.HasLatitude && fix.HasLongitude)
                {
                    ctx.Set("position", Position(fix.Latitude, fix.Longitude, error, fix.dialMinutes));
                    key = hoursAgo > StaleHours ? "look.nav.fix.stale" : "look.nav.fix";
                }
                else if (fix.HasLatitude)
                {
                    ctx.Set("position", NavigatorMapRules.SayCoordinate(fix.Latitude, true, error, fix.dialMinutes));
                    key = "look.nav.fix.lat";
                }
                else
                {
                    ctx.Set("position", NavigatorMapRules.SayCoordinate(fix.Longitude, false, error, fix.dialMinutes));
                    key = hoursAgo > StaleHours ? "look.nav.fix.stale" : "look.nav.fix";
                }
            }
            return Say(c, key, ctx, report);
        }

        /// <summary>The latest chip log speed and how long ago it was read; nothing when the log hasn't been heaved.</summary>
        internal static string SayLog(Crewman c, YelledReport report = null)
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null || !mgr.TryGetLastChipLogReading(out float knots, out double hours))
                return "no chip log reading";
            double hoursAgo = Math.Max(0, CrewReactions.GameHoursNow - hours);
            var ctx = CrewChats.Situation()
                .Set("speed", NavigatorMapRules.SayKnots(knots))
                .Set("age", NavigatorMapRules.SayAge(hoursAgo));
            return Say(c, "look.nav.log", ctx, report);
        }

        /// <summary>High or low water, or which way the tide runs between them (Simple Tides).</summary>
        internal static string SayTide(Crewman c, TideState tide, YelledReport report = null) =>
            Say(c, TideKey(tide), CrewChats.Situation(), report);

        private static string TideKey(TideState tide)
        {
            switch (tide)
            {
                case TideState.High: return "look.nav.tide.high";
                case TideState.Low: return "look.nav.tide.low";
                case TideState.Rising: return "look.nav.tide.rising";
                case TideState.Falling: return "look.nav.tide.falling";
                default: return "look.nav.tide.none";
            }
        }

        internal static string SayCourse(Crewman c, YelledReport report = null)
        {
            var service = NavigatorMapService.Instance;
            var ctx = CrewChats.Situation();
            NavigatorShipLogEntrySaveData latest = null, before = null;
            if (service != null)
            {
                var track = service.Track;
                for (int i = track.Count - 1; i >= 0; i--)
                {
                    var e = track[i];
                    if (!NavigationRules.CountsAsFix(e) || !e.HasLatitude) continue;
                    if (latest == null) latest = e;
                    else if (e.localDay < latest.localDay) { before = e; break; }
                }
            }
            if (latest == null || before == null)
                return Say(c, "look.nav.cmg.none", ctx, report);
            double hours = Math.Max(1.0, NavigationRules.FixHours(latest) - NavigationRules.FixHours(before));
            if (latest.HasLongitude && before.HasLongitude)
            {
                double miles = NavigatorMapRules.DistanceMiles(before.Latitude, before.Longitude, latest.Latitude, latest.Longitude);
                double bearing = NavigatorMapRules.Bearing(before.Latitude, before.Longitude, latest.Latitude, latest.Longitude);
                ctx.Set("direction", NavigatorMapRules.Compass16(bearing))
                   .Set("distance", Math.Round(miles).ToString("0"))
                   .Set("speed", NavigatorMapRules.SayKnots(miles / hours));
                return Say(c, "look.nav.cmg", ctx, report);
            }
            double northing = (latest.Latitude - before.Latitude) * NavigatorMapRules.MilesPerDegree;
            ctx.Set("distance", Math.Round(Math.Abs(northing)).ToString("0"))
               .Set("northing", northing >= 0 ? "north" : "south");
            return Say(c, "look.nav.cmg.lat", ctx, report);
        }

        internal static string SayDestination(Crewman c, YelledReport report = null)
        {
            var ap = Autopilot.Instance;
            var fix = NavigatorMapService.Instance?.LatestFix(needPosition: true);
            bool reckoned = TryReckoning(fix, out float lat, out float lon, out _);
            if (!reckoned && fix != null)
            {
                lat = fix.Latitude;
                lon = fix.Longitude;
            }
            if (!HasChartedDestination || (fix == null && !reckoned))
                return "no destination or fix";
            var ctx = CrewChats.Situation();
            double miles = NavigatorMapRules.DistanceMiles(lat, lon, ap.destinationLatitude, ap.destinationLongitude);
            double bearing = NavigatorMapRules.Bearing(lat, lon, ap.destinationLatitude, ap.destinationLongitude);
            ctx.Set("destination", ap.DestinationName)
               .Set("direction", NavigatorMapRules.Compass16(bearing))
               .Set("distance", Math.Round(miles).ToString("0"));
            return Say(c, reckoned ? "look.nav.dest.dr" : "look.nav.dest", ctx, report);
        }

        /// <summary>The reckoned position, when the reckoning runs later than <paramref name="fix"/> (the last one, if any).</summary>
        private static bool TryReckoning(NavigatorShipLogEntrySaveData fix, out float lat, out float lon, out double hours)
        {
            var reckoning = NavigatorMapService.Instance?.Reckoning;
            if (reckoning == null || !reckoning.TryCurrentPosition(out lat, out lon, out hours))
            {
                lat = lon = 0f;
                hours = 0;
                return false;
            }
            return fix == null || hours > NavigationRules.FixHours(fix);
        }

        private static string Position(float lat, float lon, float error, int dialMinutes = 15)
        {
            string a = NavigatorMapRules.SayCoordinate(lat, true, error, dialMinutes);
            string b = NavigatorMapRules.SayCoordinate(lon, false, error, dialMinutes);
            return a.StartsWith("about") ? a + ", " + b : a + " " + b;
        }

        private static string Say(Crewman c, string key, LineContext ctx, YelledReport report = null)
        {
            if (report != null)
                return report.Say(key, ctx);
            string result = ChatterSystem.TrySay(c, key, ctx, 1.0, null, 0, force: true);
            CrewDebugLog.Debug(Phase, key + " " + c.Name + ": " + result);
            return result;
        }
    }
}
