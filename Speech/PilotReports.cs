using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The pilot at the helm answering the Captain's look, in tiers (like <see cref="LookoutReports"/>): when the look
    /// focus fires they give the heading and point of sail (look.pilot.heading); kept looking at, the wind
    /// (look.pilot.wind); once they've held one course for a game hour, how she balances on the helm
    /// (look.pilot.helm); and, while holding for a First Officer destination, what they're aiming for and who keeps
    /// them on it (look.pilot.dest).
    /// </summary>
    internal static class PilotReports
    {
        private const string Phase = "Chatter";
        /// <summary>Seconds of quiet after a line before the next tier, while still looked at.</summary>
        private const float TierGap = 1.5f;

        private static string _crewId;
        private static int _tier;
        private static float _quietSince = -1f;
        private static bool _hurry;

        internal static bool Active => _crewId != null;

        /// <summary>The Captain hailed the pilot mid-report: the next tier follows as soon as they're quiet.</summary>
        internal static void Hurry() => _hurry = _crewId != null;

        /// <summary>This pilot is reporting to the Captain (looked at, mid-report).</summary>
        internal static bool IsTalkingTo(Crewman c) => c != null && _crewId == c.Id;

        /// <summary>Whether <paramref name="c"/> is the pilot at the helm, who answers with how she sails.</summary>
        internal static bool Reports(Crewman c) =>
            c != null && VirtualCrewManager.Instance?.Pilot == c && Autopilot.Instance != null;

        /// <summary>The look focus fired on <paramref name="c"/>, the pilot at the helm: the first answer.</summary>
        internal static string Begin(Crewman c)
        {
            _crewId = c.Id;
            _tier = 1;
            _quietSince = -1f;
            _hurry = false;
            return SayHeading(c);
        }

        /// <summary>Each frame with whoever is looked at now: further tiers while the same pilot stays in view.</summary>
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
            if (PlayClock.Now - _quietSince < TierGap && !_hurry)
                return;
            _quietSince = -1f;
            _hurry = false;
            // Steps past any tier with nothing to say (no steady hour yet, no destination).
            while (true)
            {
                _tier++;
                if (_tier == 2) { SayWind(lookedAt); return; }
                if (_tier == 3 && HasHelmBalance) { SayHelmBalance(lookedAt); return; }
                if (_tier == 4 && HasDestination) { SayDestination(lookedAt); return; }
                if (_tier > 4) { Reset(); return; }
            }
        }

        private static bool HasDestination => Autopilot.Instance != null && Autopilot.Instance.HasDestination;

        /// <summary>The pilot has held one course for a game hour and can say how she balances.</summary>
        private static bool HasHelmBalance => Autopilot.Instance != null && Autopilot.Instance.helmBalance.Ready;

        /// <summary>
        /// Ordered from the command wheel: the whole report at once (heading, the wind, the helm balance after a
        /// steady hour, and the destination while holding for one), yelled down to the Captain.
        /// </summary>
        internal static string GiveFullReport(Crewman c)
        {
            Reset();
            var report = new YelledReport(c, Phase);
            SayHeading(c, report);
            SayWind(c, report);
            if (HasHelmBalance)
                SayHelmBalance(c, report);
            if (HasDestination)
                SayDestination(c, report);
            return report.Result;
        }

        internal static void Reset()
        {
            _crewId = null;
            _tier = 0;
            _quietSince = -1f;
            _hurry = false;
        }

        // ------------------------------------------------------------------ the answers

        internal static string SayHeading(Crewman c, YelledReport report = null)
        {
            var ap = Autopilot.Instance;
            if (ap == null)
                return "no autopilot";
            float angle = ap.GetApparentWindAngle();
            var ctx = CrewChats.Situation()
                .Set("heading", CompassWords.Point16(ap.GetCompassHeading()))
                .Set("point", HelmReport.PointOfSail(angle))
                .Set("tack", HelmReport.Tack(angle));
            return Say(c, "look.pilot.heading", ctx, report);
        }

        internal static string SayWind(Crewman c, YelledReport report = null)
        {
            float speed = Wind.currentWind.magnitude;
            var ctx = CrewChats.Situation().Set("wind_band", HelmReport.WindBand(speed));
            double? from = ShipWatch.WindFrom();
            if (from.HasValue)
                ctx.Set("wind_from", CompassWords.Point16(from.Value));
            return Say(c, "look.pilot.wind", ctx, report);
        }

        /// <summary>
        /// Weather, lee or balanced helm, from the hour's average rudder (<see cref="HelmBalanceTracker"/>): the
        /// pilot has felt her pull all hour and may suggest trimming the sails to ease it.
        /// </summary>
        internal static string SayHelmBalance(Crewman c, YelledReport report = null)
        {
            float? average = Autopilot.Instance?.helmBalance.Average;
            if (!average.HasValue)
                return "no steady hour";
            var ctx = CrewChats.Situation()
                .Set("helm", HelmReport.Balance(average.Value))
                .Set("helm_strength", HelmReport.BalanceStrength(average.Value));
            CrewDebugLog.Debug(Phase, "helm balance " + average.Value.ToString("0.00") + " deg bear-away");
            return Say(c, "look.pilot.helm", ctx, report);
        }

        internal static string SayDestination(Crewman c, YelledReport report = null)
        {
            var ap = Autopilot.Instance;
            if (ap == null || !ap.HasDestination)
                return "no destination";
            var mgr = VirtualCrewManager.Instance;
            var ctx = CrewChats.Situation().Set("destination", ap.DestinationName);
            if (mgr?.FirstOfficer != null) ctx.Set("fo", mgr.FirstOfficer.Name);
            if (mgr?.Navigator != null) ctx.Set("navigator", mgr.Navigator.Name);
            if (mgr?.Lookout != null) ctx.Set("lookout", mgr.Lookout.Name);
            return Say(c, ap.destinationIsMark ? "look.pilot.dest.mark" : "look.pilot.dest", ctx, report);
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
