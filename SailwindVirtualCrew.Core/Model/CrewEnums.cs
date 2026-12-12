namespace SailwindVirtualCrew
{
    // The built-in roles and the watch a crewman keeps (architecture step 6: model in the core). They keep the
    // SailwindVirtualCrew namespace and the plugin forwards them here (Properties/AssemblyInfo.cs), because saves
    // written before step 8 (BinaryFormatter) name them as "SailwindVirtualCrew.ShipRole, SailwindVirtualCrew".
    public enum CrewShift
    {
        AdHoc,
        Day,
        Night
    }

    public enum ShipRole
    {
        Deckhand,
        Navigator,
        Pilot,
        ChiefOfficer,
        Chef,
        Quartermaster,
        Supercargo,
        Lookout,
        Steward,
        /// <summary>A role that is not built in: registered by another mod, or unknown (see Crewman.RoleId).</summary>
        Other
    }

    public static class CrewShiftExtensions
    {
        public static string DisplayName(this CrewShift shift)
        {
            switch (shift)
            {
                case CrewShift.Day:   return "Day";
                case CrewShift.Night: return "Night";
                default:              return "Ad-Hoc";
            }
        }

        public static string DisplayTag(this CrewShift shift)
        {
            switch (shift)
            {
                case CrewShift.Day:   return " [D]";
                case CrewShift.Night: return " [N]";
                default:              return string.Empty;
            }
        }
    }
}
