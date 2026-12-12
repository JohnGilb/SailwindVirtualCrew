using System.Collections.Generic;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The task board's view of the crew: the manager's roster, with "busy" meaning Crewman.CurrentTask is set,
    /// the same test every family not yet on the board uses. So board tasks and the old request lists never put one
    /// crewman on two jobs.
    /// </summary>
    internal sealed class CrewRosterAdapter : ICrewRoster
    {
        public IEnumerable<ICrewMember> Members => VirtualCrewManager.Instance.Crew;

        public bool IsFree(ICrewMember member) => member is Crewman c && !c.IsOccupied;

        public void Occupy(ICrewMember member, CrewTask task)
        {
            if (member is Crewman c)
                c.CurrentTask = task;
        }

        public void Release(ICrewMember member, CrewTask task)
        {
            if (member is Crewman c && ReferenceEquals(c.CurrentTask, task))
                c.CurrentTask = null;
        }
    }
}
