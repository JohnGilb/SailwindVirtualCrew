using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The quartermaster's Automatic resupply policy (docs/SuppliesRefresh.md, 6): while the ship lies moored near a
    /// trader they buy what the policies want without asking, then say what it cost and what they couldn't get. At most
    /// once per port every <see cref="SuppliesRules.ResupplyCooldownMinutes"/>; a
    /// resupply the Captain approved in person starts the same cooldown (<see cref="SuppliesService.Buy"/>).
    /// </summary>
    internal static class AutoResupply
    {
        private const string Phase = "Supplies";
        // Lines still being made fast, and a port still loading its shops, are given this long (unpaused real time).
        private const float SettleSeconds = 10f;
        private const float CheckSeconds = 1f;

        private static float _nextCheck;
        private static float _mooredSince = -1f;

        internal static void Tick()
        {
            if (PlayClock.Now < _nextCheck)
                return;
            _nextCheck = PlayClock.Now + CheckSeconds;

            var mgr = VirtualCrewManager.Instance;
            if (mgr == null || !mgr.Settings.Quartermaster.Automatic || !GameState.playing || GameState.currentlyLoading
                || GameState.justStarted || GameState.recovering || !MooringLocator.IsCurrentBoatMooredFast())
            {
                _mooredSince = -1f;
                return;
            }
            if (_mooredSince < 0f)
                _mooredSince = PlayClock.Now;
            // Asleep, the Captain would miss the report; in a menu or a conversation, the purse isn't to change under them.
            if (PlayClock.Now - _mooredSince < SettleSeconds || GameState.sleeping || !ConversationRules.CanBegin)
                return;
            if (!SupercargoTradeService.TryFindNearestPortDude(out var trader) || !mgr.Resupplies.IsReady(trader.GetPort().GetPortName()))
                return;
            var quartermaster = mgr.Crew
                .Where(c => c.Role == ShipRole.Quartermaster && mgr.IsCrewAvailable(c) && !ShoreLeave.IsOnLeave(c))
                .OrderByDescending(c => c.Charisma)
                .FirstOrDefault();
            if (quartermaster != null)
                Resupply(mgr, quartermaster, trader);
        }

        private static void Resupply(VirtualCrewManager mgr, Crewman quartermaster, PortDude trader)
        {
            // Whatever comes of it: a short purse or a bare market is told once, not every second.
            SuppliesService.StartCooldown(trader);
            var quote = SuppliesService.QuoteAfterFreeWater(trader);
            if (!quote.Wanted)
                return;

            string key = "bark.qm.resupply.none_here";
            if (quote.HasAnything)
            {
                var result = SuppliesService.Buy(quote);
                if (result == SuppliesService.Result.Changed)
                {
                    CrewDebugLog.Info(Phase, "Automatic resupply: the quote no longer stood.");
                    return;
                }
                key = result == SuppliesService.Result.Bought ? "bark.qm.resupply.bought" : "bark.qm.resupply.cannot_pay";
            }
            // The purse has been charged by now, so the report goes by the outcome rather than by what is left.
            string report = SuppliesWords.Report(quote.Total, quote.Purse, SuppliesService.CoinWord(quote.Currency),
                quote.HasAnything, key == "bark.qm.resupply.bought", quote.Remarks);
            CrewDebugLog.Info(Phase, "Automatic resupply by " + quartermaster.Name + ": " + report);
            CrewAnnounce.Yell(quartermaster, key, new LineContext().Set("report", report), quartermaster.Name + ": " + report);
        }
    }
}
