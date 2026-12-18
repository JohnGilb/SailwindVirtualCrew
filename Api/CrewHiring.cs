using System;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>Someone who could be hired (<see cref="CrewHiring.Draw"/>).</summary>
    public sealed class HireCandidate
    {
        internal HireCandidate(Crewman crewman)
        {
            Crewman = crewman;
            Name = crewman.Name;
            RoleId = crewman.RoleId;
            RoleName = crewman.RoleInfo.DisplayName;
            Stats = new CrewStats(crewman.AdvStrength, crewman.AdvDexterity, crewman.AdvConstitution, crewman.AdvIntelligence,
                crewman.AdvWisdom, crewman.AdvCharisma);
        }

        internal Crewman Crewman { get; }
        public string Name { get; }
        public string RoleId { get; }
        public string RoleName { get; }
        /// <summary>The stats they claim, as a port's recruits show them.</summary>
        public CrewStats Stats { get; }
        public override string ToString() => Name + " (" + RoleName + ")";
    }

    /// <summary>
    /// Hiring somewhere other than a port's trader: an office, a tavern, a quest (docs/CrewApi.md, Stores, trade and
    /// hiring). What it costs is the mod's business; from then on they are paid as any crew.
    /// </summary>
    public static class CrewHiring
    {
        /// <summary>
        /// Draws a candidate for a role: a built-in one ("Deckhand") or a mod's ("dw.gunner"). The same role, seed and name
        /// give the same name and stats, so an offer needn't be saved. Throws for a role nothing registered.
        /// </summary>
        /// <param name="name">Null: one from the usual names.</param>
        public static HireCandidate Draw(string roleId, int seed, string name = null)
        {
            if (!BuiltInRoles.Current.IsKnown(roleId)) throw new ArgumentException("no role '" + roleId + "' is registered", nameof(roleId));
            var rng = new System.Random(seed);
            string drawn = CrewRoster.NamePool[rng.Next(CrewRoster.NamePool.Length)];
            var crewman = new Crewman(string.IsNullOrEmpty(name) ? drawn : name, BuiltInRoles.ToShipRole(roleId), rng);
            crewman.SetRoleId(roleId);
            return new HireCandidate(crewman);
        }

        /// <summary>Whether they could join now; <paramref name="why"/> not: "No more than two First Officers may be aboard."</summary>
        public static bool CanHire(HireCandidate candidate, out string why)
        {
            if (candidate == null) throw new ArgumentNullException(nameof(candidate));
            why = null;
            var manager = VirtualCrewManager.Instance;
            if (manager == null)
                why = "No game is loaded.";
            else if (manager.Roster.All.Contains(candidate.Crewman))
                why = candidate.Name + " is already in the crew.";
            else
                manager.Roster.CanJoin(candidate.Crewman.Role, out why);
            return why == null;
        }

        /// <summary>
        /// Takes them on: they join the roster, come aboard and find a place to rest, and <see cref="CrewMemberHired"/> is
        /// raised. Taking the money is up to you, after this returns true.
        /// </summary>
        public static bool Hire(HireCandidate candidate, out string why)
        {
            if (!CanHire(candidate, out why))
                return false;
            VirtualCrewManager.Instance.TakeOn(candidate.Crewman);
            return true;
        }
    }
}
