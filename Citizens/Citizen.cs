using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// One of a port's people: where they are, where they're going and what for. Made up on the spot and forgotten when
    /// the player leaves them behind. Places are in the port's frame. Run by <see cref="Citizens"/>.
    /// </summary>
    internal sealed class Citizen
    {
        internal enum Step
        {
            /// <summary>Nothing to do yet; the next plan is made within a moment.</summary>
            Idle,
            Walking,
            /// <summary>At their place, doing what they came for.</summary>
            Busy,
            /// <summary>Stooping for a crate, or to set one down.</summary>
            Lifting,
            /// <summary>Working for the Supercargo (<see cref="Dockhands"/>), who says where they go.</summary>
            Hired,
        }

        internal string Name;
        internal bool Female;
        internal VoiceProfile Voice;
        internal CitizenBody Body;
        /// <summary>In the world now (false once culled).</summary>
        internal bool Out;

        internal Vector3 Position;
        internal float Yaw;
        internal Step Doing;
        internal CitizenActivity Activity, LastActivity;
        internal CitizenSpot Spot;
        /// <summary>What they're doing ends at this time (<see cref="PlayClock.Now"/>).</summary>
        internal float Until;

        // The walk: points in the port's frame and the one walked to now; from FirstStraight on they're off the NavMesh.
        internal List<Vector3> Path;
        internal int Next;
        internal int FirstStraight;
        /// <summary>Their own share of the usual walking pace.</summary>
        internal float Pace;
        /// <summary>How they go about moving cargo.</summary>
        internal CitizenGait Gait;
        /// <summary>Taken on as a dockhand: no plans of their own until let go. Still <see cref="Step.Lifting"/> while setting down what they carried.</summary>
        internal bool Enlisted;
        internal bool Hauling => Crate != null || Activity == CitizenActivity.Haul;
        /// <summary>Back out the way they came in (the tavern, a seat) before the next walk.</summary>
        internal List<Vector3> WayOut;
        /// <summary>How far they've stepped aside of their line, to the right (m).</summary>
        internal float Aside;
        internal float AsideWanted;
        /// <summary>How long the player has stood in their way (s).</summary>
        internal float BlockedFor;
        // What the last look at who else is on the path came to, and when to look again (PlayClock).
        internal float ShareForOthers = 1f, AsideForOthers, NextLookAhead;
        /// <summary>The Captain is facing their way; and whether scenery stands between, as last looked into.</summary>
        internal bool Ahead, Hidden;
        internal float NextSight;

        internal CitizenCrate Crate;
        /// <summary>Lifting: setting the crate down rather than picking it up, and whether it has changed hands yet.</summary>
        internal bool SettingDown;
        internal bool Handed;

        internal Citizen Partner;
        /// <summary>They came over to <see cref="Partner"/>, and open the talk.</summary>
        internal bool Leads;
        internal float NextWord;
        /// <summary>Leader only: the line to answer, after 'a' (the leader said it) or 'b' (the other did); null: start afresh.</summary>
        internal string Answering;

        internal float WaveUntil;
        internal float NextHail;
        /// <summary>A hail to answer, at this time; 0 for none.</summary>
        internal float AnswerHailAt;
        internal string HailedBy;
        internal float NextRemark;
        internal float NextGreeting;
        internal float WatchPlayerUntil;

        /// <summary>Time since the body was last posed (it is posed less often far off).</summary>
        internal float Unposed;
        /// <summary>From the player (m).</summary>
        internal float Distance;

        internal string Describe() =>
            Name + " " + Activity + "/" + Doing + " at " + Position.ToString("F1") + (Crate != null ? " with a crate" : "") + (Hauling ? " (" + Gait + ")" : "")
            + (Partner != null ? " and " + Partner.Name : "") + " " + Distance.ToString("0") + " m";
    }

    /// <summary>A crate (or cask) the citizens move about the port: a copy with no physics, conserved as it's carried.</summary>
    internal sealed class CitizenCrate
    {
        internal Transform Object;
        /// <summary>Half its size: across, up, deep. Its pivot is its middle.</summary>
        internal Vector3 Half;
        /// <summary>Where it stands, or null while carried.</summary>
        internal CitizenSpot At;
        /// <summary>Who is on their way to fetch it.</summary>
        internal Citizen Wanted;
    }
}
