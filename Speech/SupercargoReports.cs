using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The supercargo answering the Captain's look, in tiers (like <see cref="PilotReports"/>): when the look focus fires
    /// they give the trade cargo aboard in all (look.supercargo.cargo); kept looking at, each kind of it, one to a line
    /// (look.supercargo.report); then the contract cargo, one contract to a line (look.supercargo.contracts). Counted once
    /// when the talk begins, so the tiers agree. With neither aboard they answer a look as any other crewman does.
    /// </summary>
    internal static class SupercargoReports
    {
        private const string Phase = "Chatter";
        /// <summary>Seconds of quiet after the totals before the kinds, while still looked at.</summary>
        private const float TierGap = 1.5f;

        private static string _crewId;
        // What is still to be told: the kinds of trade cargo, then the contracts.
        private static CargoTally _tally;
        private static ContractTally _contracts;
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
            ContractTally contracts;
            using (CrewBoatContextResolver.For(RemoteCrew.BoatOf(c)))
            {
                tally = SupercargoTradeService.TallyTradeCargo();
                contracts = SupercargoTradeService.TallyContractCargo();
            }
            if (tally.Count == 0 && contracts.Count == 0)
                return false;
            if (tally.Count == 0)
            {
                SayContracts(c, contracts);
                return true;
            }
            _crewId = c.Id;
            _tally = tally;
            _contracts = contracts.Count > 0 ? contracts : null;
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
            _quietSince = -1f;
            _hurry = false;
            if (_tally != null)
            {
                SayKinds(lookedAt, _tally);
                _tally = null;
                if (_contracts == null)
                    Reset();
                return;
            }
            var contracts = _contracts;
            Reset();
            SayContracts(lookedAt, contracts);
        }

        /// <summary>Ordered from the command wheel: the totals and every kind at once, yelled to the Captain.</summary>
        internal static string GiveFullReport(Crewman c)
        {
            Reset();
            var tally = SupercargoTradeService.TallyTradeCargo();
            var contracts = SupercargoTradeService.TallyContractCargo();
            var report = new YelledReport(c, Phase);
            if (tally.Count > 0 || contracts.Count == 0)
                SayTotals(c, tally, report);
            if (tally.Count > 0)
                SayKinds(c, tally, report);
            if (contracts.Count > 0)
                SayContracts(c, contracts, report);
            return report.Result;
        }

        internal static void Reset()
        {
            _crewId = null;
            _tally = null;
            _contracts = null;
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

        private static void SayContracts(Crewman c, ContractTally contracts, YelledReport report = null) =>
            Say(c, "look.supercargo.contracts", CrewChats.Situation()
                .Set("count", contracts.Count).Set("contracts", contracts.Contracts).Set("pounds", contracts.Pounds)
                .Set("report", "\n" + string.Join("\n", contracts.Rows().ToArray())), report);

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
