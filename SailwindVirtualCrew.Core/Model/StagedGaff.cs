namespace SailwindVirtualCrew.Core
{
    /// <summary>A gaff whose one reef line takes in extra panels before the mainsail (MoreSailwindSails' Topsail Gaffs).</summary>
    public enum StagedGaff
    {
        None,
        /// <summary>A topsail, down by 3/4.</summary>
        Topsail,
        /// <summary>A ringtail, down by 3/4, and a topsail, down by 1/2.</summary>
        Ringtail,
    }

    /// <summary>What a staged gaff carries at each of the crew's quarter steps, for its halyard orders' pictures and tips.</summary>
    public static class StagedGaffs
    {
        private static readonly float[] MainWithTopsail = { 0f, 0.35f, 0.65f, 1f, 1f };
        private static readonly float[] MainWithRingtail = { 0f, 0.5f, 1f, 1f, 1f };
        private static readonly string[] TopsailTips =
            { "Reefed", "Mainsail deep reefed, topsail down (1/4)", "Mainsail part reefed, topsail down (1/2)", "Full mainsail, topsail down (3/4)", "Fully set" };
        private static readonly string[] RingtailTips =
            { "Reefed", "Mainsail part reefed only (1/4)", "Full mainsail only (1/2)", "Mainsail and topsail, ringtail down (3/4)", "Fully set" };

        /// <summary>The quarter step nearest this hoist (0 to 1).</summary>
        public static int Step(float set) => set <= 0f ? 0 : set >= 1f ? 4 : (int)(set * 4f + 0.5f);

        /// <summary>How much of the mainsail is drawn as set, 0 to 1.</summary>
        public static float Main(StagedGaff gaff, float set) => (gaff == StagedGaff.Ringtail ? MainWithRingtail : MainWithTopsail)[Step(set)];

        public static bool TopsailSet(StagedGaff gaff, float set) => gaff != StagedGaff.None && Step(set) >= (gaff == StagedGaff.Ringtail ? 3 : 4);

        public static bool RingtailSet(StagedGaff gaff, float set) => gaff == StagedGaff.Ringtail && Step(set) >= 4;

        /// <summary>The order's tip, or null for a sail without stages.</summary>
        public static string Tip(StagedGaff gaff, float set) =>
            gaff == StagedGaff.None ? null : (gaff == StagedGaff.Ringtail ? RingtailTips : TopsailTips)[Step(set)];
    }
}
