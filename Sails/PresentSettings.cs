using SailwindVirtualCrew.UI;

namespace SailwindVirtualCrew
{
    /// <summary>How a sail is set now, in the terms of a standing order: carried out later, it sets the sail the same again.</summary>
    internal static class PresentSettings
    {
        /// <summary>Every setting that can be read; empty when the sail isn't there.</summary>
        internal static StandingOrderTargets Read(ICommonSailActions sail)
        {
            var now = new StandingOrderTargets();
            if (sail == null || !sail.getRealSail())
                return now;

            now.HasHalyard = HasRope(sail.getHalyardWinch());
            if (now.HasHalyard)
                now.Halyard = StandingOrderTargets.FromPresent(KitSailCommandPalette.HalyardSet(sail));

            if (sail is SimpleSail simple)
            {
                now.HasSimpleSheet = HasRope(simple.getSheetWinch());
                if (now.HasSimpleSheet)
                    now.SimpleSheet = StandingOrderTargets.FromPresent(simple.getSheetWinch().rope.currentLength);

                var trim = BreathingLateens.Handles(simple) ? BreathingLateens.Get(simple.getRealSail()) : null;
                if (trim != null)
                {
                    now.HasPitch = now.HasEase = now.HasDipSide = true;
                    now.Pitch = trim.YardPitch;
                    now.Ease = trim.SheetEase;
                    now.DipSide = trim.DipSide;
                }
            }
            else if (sail is DualSheetSail dual && HasRope(dual.getPortSheetWinch()) && HasRope(dual.getStarboardSheetWinch()))
            {
                float port = dual.getPortSheetWinch().rope.currentLength;
                float starboard = dual.getStarboardSheetWinch().rope.currentLength;
                // A square sail's orders are positions, not lengths.
                SquareBrace.Position(dual, ref port, ref starboard);
                now.HasPortSheet = now.HasStarboardSheet = true;
                now.PortSheet = StandingOrderTargets.FromPresent(port);
                now.StarboardSheet = StandingOrderTargets.FromPresent(starboard);
            }
            return now;
        }

        private static bool HasRope(GPButtonRopeWinch winch) => winch && winch.rope;
    }
}
