using System;
using System.Collections.Generic;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>The crew aboard, as snapshots: reading them never changes a crewman.</summary>
    public interface ICrewQuery
    {
        /// <summary>The crew on the crew's boat, as they are now.</summary>
        /// <remarks>Cost: moderate. A new list and a snapshot per crewman each call. Not every frame: once a second at
        /// most, or follow the hire, fire and post events.</remarks>
        IReadOnlyList<CrewMemberInfo> Aboard();

        /// <summary>Whether anyone aboard is awake and could do the work <paramref name="who"/> describes.</summary>
        /// <remarks>Cost: cheap, but it calls <paramref name="who"/> once per crewman: keep that cheap too.</remarks>
        bool CanDo(Func<ICrewMember, bool> who);

        /// <summary>The crewman holds this role (built-in names, "Deckhand", or a mod's id, "dw.gunner").</summary>
        bool IsRole(ICrewMember member, string roleId);

        /// <summary>
        /// The crewman takes deckhand work now: a deckhand, or anyone during "All hands on deck" (as VC's own
        /// emergency work counts them).
        /// </summary>
        bool IsDeckhand(ICrewMember member);

        /// <summary>
        /// Has a crewman say a line from <paramref name="section"/> of the lines files, normally your own
        /// ("dw.fire_as_she_bears", in your VirtualCrewLines folder). <paramref name="tokens"/> fill its {tokens}.
        /// False when nothing was said: no such section, no line that fits, crew speech turned off.
        /// </summary>
        /// <remarks>It is said whatever else is being said, so use it for what matters and space it out yourself.
        /// A task's start has its own lines (bark.task.&lt;label&gt;) without this.</remarks>
        bool Say(ICrewMember member, string section, IDictionary<string, string> tokens = null);
    }

    /// <summary>One crewman, as they were when the snapshot was taken.</summary>
    public sealed class CrewMemberInfo
    {
        public string Id { get; }
        public string Name { get; }
        /// <summary>Built-in role name ("Deckhand") or a mod's role id ("dw.gunner").</summary>
        public string RoleId { get; }
        /// <summary>Not asleep (resting in a bed or hammock).</summary>
        public bool Awake { get; }
        /// <summary>Free for new work: awake, aboard, and on no task.</summary>
        public bool Free { get; }
        /// <summary>Stamina left, 0 (exhausted) to 1 (fully rested).</summary>
        public double Stamina01 { get; }
        /// <summary>Stats as they count now: exhaustion, "All hands", the first officer and shore leave included.</summary>
        public CrewStats Effective { get; }
        /// <summary>The board task they are on, or null.</summary>
        public long? TaskId { get; }

        public CrewMemberInfo(string id, string name, string roleId, bool awake, bool free, double stamina01,
            CrewStats effective, long? taskId)
        {
            Id = id;
            Name = name;
            RoleId = roleId;
            Awake = awake;
            Free = free;
            Stamina01 = stamina01;
            Effective = effective;
            TaskId = taskId;
        }

        public override string ToString() => Name + " (" + RoleId + ")";
    }

    /// <summary>The six stats, 1 to 5 (legendary crew may go higher).</summary>
    [PublicApi]
    public struct CrewStats
    {
        public readonly int Strength, Dexterity, Constitution, Intelligence, Wisdom, Charisma;

        public CrewStats(int strength, int dexterity, int constitution, int intelligence, int wisdom, int charisma)
        {
            Strength = strength;
            Dexterity = dexterity;
            Constitution = constitution;
            Intelligence = intelligence;
            Wisdom = wisdom;
            Charisma = charisma;
        }

        /// <summary>A stat by its short code: S, D, Co, I, W, Ch (as RoleDefinition.PrimaryStats uses).</summary>
        public int this[string code]
        {
            get
            {
                switch (code)
                {
                    case "S": return Strength;
                    case "D": return Dexterity;
                    case "Co": return Constitution;
                    case "I": return Intelligence;
                    case "W": return Wisdom;
                    case "Ch": return Charisma;
                    default: throw new ArgumentException("unknown stat '" + code + "' (S, D, Co, I, W, Ch)", nameof(code));
                }
            }
        }

        public override string ToString() =>
            "S" + Strength + " D" + Dexterity + " Co" + Constitution + " I" + Intelligence + " W" + Wisdom + " Ch" + Charisma;
    }
}
