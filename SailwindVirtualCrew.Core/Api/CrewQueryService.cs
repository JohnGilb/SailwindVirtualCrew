using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Api;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The API's crew queries over the roster (docs/CrewApi.md). Not for other mods: they use
    /// <see cref="VirtualCrewApi.Crew"/>. The plugin supplies who is aboard, who is free, and its deckhand rule.
    /// </summary>
    public sealed class CrewQueryService : ICrewQuery
    {
        private readonly Func<IEnumerable<Crewman>> _aboard;
        private readonly Func<ICrewRoster> _roster;
        private readonly Func<Crewman, bool> _takesDeckhandWork;

        public CrewQueryService(Func<IEnumerable<Crewman>> aboard, Func<ICrewRoster> roster, Func<Crewman, bool> takesDeckhandWork)
        {
            _aboard = aboard ?? throw new ArgumentNullException(nameof(aboard));
            _roster = roster ?? throw new ArgumentNullException(nameof(roster));
            _takesDeckhandWork = takesDeckhandWork ?? throw new ArgumentNullException(nameof(takesDeckhandWork));
        }

        public IReadOnlyList<CrewMemberInfo> Aboard()
        {
            var roster = _roster();
            return Crew().Select(c => Snapshot(c, roster)).ToList();
        }

        public bool CanDo(Func<ICrewMember, bool> who)
        {
            if (who == null) throw new ArgumentNullException(nameof(who));
            foreach (var c in Crew())
            {
                if (!CrewRoster.IsAwake(c))
                    continue;
                bool can;
                try
                {
                    can = who(c);
                }
                catch (Exception ex)
                {
                    VirtualCrewApi.ReportFailure(who.Method.DeclaringType?.Assembly.GetName().Name, ex);
                    return false;
                }
                if (can)
                    return true;
            }
            return false;
        }

        public bool IsRole(ICrewMember member, string roleId) =>
            member != null && roleId != null && string.Equals(member.Role, roleId, StringComparison.Ordinal);

        public bool IsDeckhand(ICrewMember member) => member is Crewman c && _takesDeckhandWork(c);

        /// <summary>Says a line; the plugin's speech. Null where there is none (tests).</summary>
        public Func<Crewman, string, IDictionary<string, string>, bool> Speak { get; set; }

        public bool Say(ICrewMember member, string section, IDictionary<string, string> tokens = null)
        {
            if (string.IsNullOrEmpty(section)) throw new ArgumentException("give the lines' section", nameof(section));
            return member is Crewman c && Speak != null && Speak(c, section, tokens);
        }

        private IEnumerable<Crewman> Crew() => _aboard() ?? Enumerable.Empty<Crewman>();

        /// <summary>A crewman's effective stats: exhaustion, panic and refreshment included.</summary>
        public static CrewStats StatsOf(Crewman c) =>
            new CrewStats(c.Strength, c.Dexterity, c.Constitution, c.Intelligence, c.Wisdom, c.Charisma);

        internal static CrewMemberInfo Snapshot(Crewman c, ICrewRoster roster)
        {
            bool awake = CrewRoster.IsAwake(c);
            bool free = awake && (roster?.IsFree(c) ?? !c.IsOccupied);
            double stamina = c.MaxStamina > 0 ? Math.Max(0.0, Math.Min(1.0, c.CurrentStamina / c.MaxStamina)) : 0.0;
            var stats = StatsOf(c);
            long? taskId = c.CurrentTask != null ? c.CurrentTask.Id : (long?)null;
            return new CrewMemberInfo(c.Id, c.Name, c.RoleId, awake, free, stamina, stats, taskId);
        }
    }
}
