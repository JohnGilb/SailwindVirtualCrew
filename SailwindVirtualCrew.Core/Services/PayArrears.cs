namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// What going unpaid does to the crew (docs/CrewPay.md; GitHub issue 86). The crew are partners in the voyage: they
    /// work on through a lean spell, a little worse for it, and how they talk about it depends on whether things look
    /// like turning round (a recent profit share, a hold full of trade goods) or not.
    /// </summary>
    public static class PayArrears
    {
        /// <summary>From this many unpaid days in a row the crew take it hard (the bigger penalty, the long bark).</summary>
        public const int LongArrearsDays = 5;

        /// <summary>A profit share this recent keeps the crew hopeful about missed pay.</summary>
        public const int RecentShareDays = 7;
        /// <summary>A profit share this recent keeps them from despair.</summary>
        public const int OldShareDays = 21;

        /// <summary>This many pieces of trade cargo aboard (the supercargo's count) keep them hopeful.</summary>
        public const int FullHoldPieces = 10;

        /// <summary>Added to every stat: 0 when paid, -1 for 1-4 unpaid days, -2 from <see cref="LongArrearsDays"/>.</summary>
        public static int StatPenalty(int unpaidDays) =>
            unpaidDays <= 0 ? 0 : unpaidDays < LongArrearsDays ? -1 : -2;

        /// <summary>
        /// How the crew see their prospects, for <c>(pay_outlook=...)</c>: <c>hopeful</c> with a recent share or a well
        /// filled hold, <c>uneasy</c> with some cargo aboard or a share not too long ago, else <c>grim</c>.
        /// </summary>
        /// <param name="daysSinceShare">Days since the last profit share; null when there has never been one.</param>
        /// <param name="tradeCargoPieces">Pieces of trade cargo aboard, as the supercargo counts them.</param>
        public static string Outlook(int? daysSinceShare, int tradeCargoPieces)
        {
            if ((daysSinceShare.HasValue && daysSinceShare.Value <= RecentShareDays) || tradeCargoPieces >= FullHoldPieces)
                return "hopeful";
            if ((daysSinceShare.HasValue && daysSinceShare.Value <= OldShareDays) || tradeCargoPieces > 0)
                return "uneasy";
            return "grim";
        }

        /// <summary>
        /// The bark due after a payday, or null: <c>react.pay_missed</c> the first day short, <c>react.pay_missed_long</c> on the
        /// <see cref="LongArrearsDays"/>th and every <see cref="LongArrearsDays"/> days after, <c>react.pay_resumed</c> when a
        /// full day's pay ends a spell of arrears.
        /// </summary>
        public static string BarkAfterPayday(int unpaidBefore, int unpaidNow)
        {
            if (unpaidNow == 0)
                return unpaidBefore > 0 ? "react.pay_resumed" : null;
            if (unpaidNow == 1)
                return "react.pay_missed";
            if (unpaidNow >= LongArrearsDays && (unpaidNow - LongArrearsDays) % LongArrearsDays == 0)
                return "react.pay_missed_long";
            return null;
        }
    }
}
