using System;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The crew on their pay (docs/CrewPay.md; GitHub issue 86). Each payday the payroll counts the days in a row it
    /// fell short; this has the crew remark on it (<c>react.pay_missed</c>, <c>react.pay_missed_long</c>, <c>react.pay_resumed</c> in
    /// Lines/reactions.txt), and supplies the pay facts every line may test (<see cref="LineContext.Ambient"/>):
    /// <c>unpaid</c>, <c>days_since_share</c>, <c>trade_cargo</c> and <c>pay_outlook</c>. The stat penalty itself is
    /// <see cref="PayArrears.StatPenalty"/>, applied through <see cref="GameCrewmanRules"/>.
    /// </summary>
    internal static class PayWatch
    {
        private const string Phase = "Chatter";

        /// <summary>Game hours a pay bark waits for the crew to be free: paydays are at midnight, when most sleep.</summary>
        internal const double HoldHours = 12;

        /// <summary>Real seconds the trade cargo count is reused for (counting walks every item in the scene).</summary>
        private const float CargoCountSeconds = 30f;

        private static readonly string[] Keys = { "react.pay_missed", "react.pay_missed_long", "react.pay_resumed" };

        private static int _cargoPieces;
        private static float _cargoCountedAt = float.NegativeInfinity;

        /// <summary>The runtime's <see cref="LineContext.Ambient"/>: the crew's pay, for any line.</summary>
        internal static LineContext Ambient() => Facts(fresh: false);

        /// <summary>The pay facts; <paramref name="fresh"/> recounts the trade cargo now.</summary>
        internal static LineContext Facts(bool fresh)
        {
            var ctx = new LineContext();
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null)
                return ctx;
            var payroll = mgr.Payroll;
            int? sinceShare = payroll.DaysSinceShare(GameState.day);
            int cargo = TradeCargoPieces(fresh);
            ctx.Set("unpaid", payroll.UnpaidDays)
               .Set("trade_cargo", cargo)
               .Set("pay_outlook", PayArrears.Outlook(sinceShare, cargo));
            if (sinceShare.HasValue)
                ctx.Set("days_since_share", sinceShare.Value);
            return ctx;
        }

        /// <summary>
        /// After the day's salaries (VirtualCrewManager.OnNewDay): the bark the arrears call for, if any, said when the
        /// crew are next free to talk. A newer one replaces any still waiting.
        /// </summary>
        internal static void OnPayday(int unpaidBefore, int unpaidNow)
        {
            string key = PayArrears.BarkAfterPayday(unpaidBefore, unpaidNow);
            if (unpaidNow != unpaidBefore)
                CrewDebugLog.Debug(Phase, "Payday: " + (unpaidNow == 0 ? "paid in full" : unpaidNow + " day(s) unpaid")
                    + ", stat penalty " + PayArrears.StatPenalty(unpaidNow) + (key != null ? ", bark " + key : ""));
            if (key == null)
                return;
            foreach (var other in Keys)
                if (other != key)
                    CrewReactions.CancelImportant(other);
            var situation = Facts(fresh: true);
            // Yelled, as the sale's total is: the speaker is often at the helm or below, and the Captain must hear it.
            // The replies are the crew's own talk.
            CrewReactions.SayOrHold(key, () => CrewReactions.TryFire(key, situation, loud: true, loudReplies: false), HoldHours);
        }

        /// <summary>Harness: a payday's bark as if the arrears went from one count to the other.</summary>
        internal static string Simulate(int unpaidBefore, int unpaidNow)
        {
            OnPayday(unpaidBefore, unpaidNow);
            return (PayArrears.BarkAfterPayday(unpaidBefore, unpaidNow) ?? "no bark") + "; " + Describe();
        }

        /// <summary>Harness and reports: "unpaid 3, last share 2 days ago, 12 pieces of trade cargo, hopeful".</summary>
        internal static string Describe()
        {
            var ctx = Facts(fresh: true);
            return "unpaid " + ctx.Get("unpaid") + ", last share "
                + (ctx.Has("days_since_share") ? ctx.Get("days_since_share") + " days ago" : "never")
                + ", " + ctx.Get("trade_cargo") + " pieces of trade cargo, " + ctx.Get("pay_outlook");
        }

        private static int TradeCargoPieces(bool fresh)
        {
            float now = Time.realtimeSinceStartup;
            if (fresh || now - _cargoCountedAt >= CargoCountSeconds)
            {
                _cargoCountedAt = now;
                try
                {
                    _cargoPieces = SupercargoTradeService.TallyTradeCargo().Count;
                }
                catch (Exception e)
                {
                    CrewDebugLog.WarnKeyed(Phase, "PayWatch.Cargo", "Couldn't count the trade cargo: " + e.Message);
                }
            }
            return _cargoPieces;
        }
    }
}
