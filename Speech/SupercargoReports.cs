using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The supercargo answering the Captain's look, in tiers (like <see cref="PilotReports"/>): when the look focus fires
    /// they give the trade cargo aboard in all (look.supercargo.cargo); kept looking at, each kind of it, one to a line
    /// (look.supercargo.report). Counted once when the talk begins, so the tiers agree. With no trade cargo
    /// aboard they answer a look as any other crewman does.
    /// </summary>
    internal static class SupercargoReports
    {
        private const string Phase = "Chatter";
        /// <summary>Seconds of quiet after the totals before the kinds, while still looked at.</summary>
        private const float TierGap = 1.5f;

        private static string _crewId;
        private static CargoTally _tally;
        private static float _quietSince = -1f;
        private static bool _hurry;

        /// <summary>The Captain hailed the supercargo mid-report: the rest follows as soon as they're quiet.</summary>
        internal static void Hurry() => _hurry = _crewId != null;

        /// <summary>This supercargo is reporting to the Captain (looked at, mid-report).</summary>
        internal static bool IsTalkingTo(Crewman c) => c != null && _crewId == c.Id;

        /// <summary>A supercargo awake to give a report; null when there is none.</summary>
        internal static Crewman OnHand => VirtualCrewManager.Instance?.Crew.FirstOrDefault(CanReport);

        private static bool CanReport(Crewman c) =>
            c != null && c.Role == ShipRole.Supercargo && !c.IsExhausted && !(c.CurrentTask?.IsRest ?? false)
            && (!ShoreLeave.Active || RemoteCrew.BoatOf(c) != null);

        /// <summary>
        /// The look focus fired on <paramref name="c"/>: the totals, if they are a supercargo with trade cargo to tell of.
        /// False when they have nothing to report.
        /// </summary>
        internal static bool TryBegin(Crewman c)
        {
            Reset();
            if (!CanReport(c))
                return false;
            CargoTally tally;
            using (CrewBoatContextResolver.For(RemoteCrew.BoatOf(c)))
                tally = SupercargoTradeService.TallyTradeCargo();
            if (tally.Count == 0)
                return false;
            _crewId = c.Id;
            _tally = tally;
            SayTotals(c, tally);
            return true;
        }

        /// <summary>Each frame with whoever is looked at now: the kinds, while the same supercargo stays in view.</summary>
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
            var tally = _tally;
            Reset();
            SayKinds(lookedAt, tally);
        }

        /// <summary>Ordered from the command wheel: the totals and every kind at once, yelled to the Captain.</summary>
        internal static string GiveFullReport(Crewman c)
        {
            Reset();
            var tally = SupercargoTradeService.TallyTradeCargo();
            var report = new YelledReport(c, Phase);
            SayTotals(c, tally, report);
            if (tally.Count > 0)
                SayKinds(c, tally, report);
            return report.Result;
        }

        internal static void Reset()
        {
            _crewId = null;
            _tally = null;
            _quietSince = -1f;
            _hurry = false;
        }

        // ------------------------------------------------------------------ the answers

        private static void SayTotals(Crewman c, CargoTally tally, YelledReport report = null) =>
            Say(c, tally.Count == 0 ? "look.supercargo.none" : "look.supercargo.cargo", CrewChats.Situation()
                .Set("count", tally.Count).Set("priced", tally.Priced).Set("pounds", tally.Pounds)
                .Set("spent", tally.Spent(SuppliesService.CoinWord)), report);

        private static void SayKinds(Crewman c, CargoTally tally, YelledReport report = null) =>
            Say(c, "look.supercargo.report", CrewChats.Situation()
                .Set("report", string.Join("\n", tally.Rows(SuppliesService.CoinWord).ToArray())), report);

        private static void Say(Crewman c, string key, LineContext ctx, YelledReport report)
        {
            if (report != null)
            {
                report.Say(key, ctx);
                return;
            }
            string result = ChatterSystem.TrySay(c, key, ctx, 1.0, null, 0, force: true);
            CrewDebugLog.Debug(Phase, key + " " + c.Name + ": " + result);
        }
    }
}
