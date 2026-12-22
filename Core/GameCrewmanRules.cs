using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>The running mod's answers to what a crewman asks of it: the role registry, panic, the first officer and unpaid wages.</summary>
    internal sealed class GameCrewmanRules : ICrewmanRules
    {
        public RoleDefinition Role(string roleId) => BuiltInRoles.Current.Get(roleId);
        public bool IsPanicBoosted(Crewman crewman) => VirtualCrewManager.Instance.IsPanicBoosted(crewman);
        public int StatModifier(Crewman crewman) => VirtualCrewManager.Instance.GetFirstOfficerStatModifier(crewman);
        public int PayPenalty(Crewman crewman) => PayArrears.StatPenalty(VirtualCrewManager.Instance.Payroll.UnpaidDays);
    }
}
