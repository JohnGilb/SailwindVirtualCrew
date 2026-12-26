using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>Where the player stood when the steward picked them up to tuck them in, on the boat they were on.</summary>
    internal sealed class TuckInOrigin
    {
        internal readonly Transform Boat;
        /// <summary>The player's observer, boat-local.</summary>
        internal readonly Vector3 PlayerLocal;
        /// <summary>The way they faced, boat-local and level with the deck.</summary>
        internal readonly Vector3 FacingLocal;
        /// <summary>Height of the observer above the deck.</summary>
        internal readonly float StandHeight;

        internal TuckInOrigin(Transform boat, Transform observer, float standHeight)
        {
            Boat = boat;
            PlayerLocal = boat.InverseTransformPoint(observer.position);
            Vector3 facing = boat.InverseTransformDirection(observer.forward);
            facing.y = 0f;
            FacingLocal = facing.sqrMagnitude > 0.001f ? facing.normalized : Vector3.forward;
            StandHeight = standHeight;
        }

        internal Vector3 FeetLocal => PlayerLocal - Vector3.up * StandHeight;
    }

    /// <summary>
    /// The steward comes to the player's bed at the hour set (Rouse), wakes them and has them stand up. If the steward
    /// put them to bed (<see cref="StewardTuckInTask"/>), they then walk the player back to where they picked them up;
    /// the player moving off on their own ends that. An alarm should not fail for want of a path: a steward who can't
    /// reach the bedside wakes the player from where they are.
    /// </summary>
    public sealed class StewardRouseTask : CrewTask
    {
        private const float PositioningGraceSeconds = 30f;
        // On their feet, while their eyes open: the game fades in over 5 s from waking.
        private const float StandSeconds = 4f;
        // The player walks this far in front of the steward.
        private const float EscortDistance = 0.6f;
        // The steward's end of the walk may be this far off the spot (in all, and up or down).
        private const float SpotReach = 1.5f;
        private const float SpotHeightReach = 0.75f;

        private enum Phase
        {
            ToBed,
            Standing,
            Escorting
        }

        private readonly TuckInOrigin origin;
        private Phase phase = Phase.ToBed;
        private float phaseStartTime;
        private float walkSeconds;
        private bool unreachable;
        private bool woken;
        private bool playerControlTaken;

        /// <param name="origin">Where to walk the player back to; null if they went to bed on their own.</param>
        internal StewardRouseTask(TuckInOrigin origin)
        {
            this.origin = origin;
        }

        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;
        public override string Label => "Rouse the player";
        public override bool CanBeDoneBy(ICrewMember member) => member is Crewman c && c.Role == ShipRole.Steward;
        public override string StatusText => IsEscorting ? "walking the player back" : null;
        public bool IsEscorting => Status == CrewTaskStatus.Positioning && phase == Phase.Escorting;
        /// <summary>The player is out of bed: moving now means they go their own way.</summary>
        public bool PlayerIsUp => Status == CrewTaskStatus.Positioning && phase != Phase.ToBed;

        protected override void OnBegin()
        {
            // Asleep on a moored ship, time runs another nine times faster: the steward's walk would take the best part
            // of an hour. The player sleeps these last minutes at the usual rate (waking clears this anyway).
            Sleep.timeskipSleep = false;

            StartWalk(Phase.ToBed);
            var context = CrewBoatContextResolver.Resolve();
            if (context == null || !context.WorldBoat || !GameState.inBed)
            {
                unreachable = true;
                return;
            }
            CrewNavigationCoordinator.GetBedsideWorldPose(GameState.inBed, context.WorldBoat.up, out var standWorld, out var standWorldRotation);
            unreachable = !CrewNavigationCoordinator.Instance.TryBeginRolePositioning(this, AssignedCrewman,
                context.WorldBoat.InverseTransformPoint(standWorld),
                Quaternion.Inverse(context.WorldBoat.rotation) * standWorldRotation, "steward rouse player");
        }

        protected override void OnTick(double dtSeconds)
        {
            if (Status != CrewTaskStatus.Positioning)
                return;

            switch (phase)
            {
                case Phase.ToBed:
                    if (!GameState.inBed && woken)
                        NotePlayerUp(); // woken by the steward, and quicker out of bed
                    else if (!GameState.inBed)
                        Finish(CrewTaskResult.Abandoned("the player is already up"));
                    else if (unreachable || HasArrived())
                        GetPlayerUp();
                    break;

                case Phase.Standing:
                    if (GameState.inBed || GameState.sleeping)
                        Finish(CrewTaskResult.Abandoned("the player went back to bed"));
                    else if (Time.time >= phaseStartTime + StandSeconds)
                        StartEscort();
                    break;

                case Phase.Escorting:
                    if (HasArrived())
                        SetPlayerDown();
                    break;
            }
        }

        protected override void OnFrame(double dtSeconds)
        {
            if (IsEscorting && CrewNavigationCoordinator.Instance.TryGetOwnerWorldPose(this, out var crewPosition, out var crewRotation))
                StewardRequestNavigation.PlacePlayer(crewPosition + crewRotation * Vector3.forward * EscortDistance
                    + StewardRequestNavigation.GetBoatUp() * origin.StandHeight);
        }

        protected override void OnFinished()
        {
            // Cut short on the way: the player stands where the steward does, not in front of them, where a wall may be.
            if (playerControlTaken)
            {
                if (CrewNavigationCoordinator.Instance.TryGetOwnerWorldPose(this, out var crewPosition, out _))
                    StewardRequestNavigation.PlacePlayer(crewPosition + StewardRequestNavigation.GetBoatUp() * origin.StandHeight);
                ReturnControl();
            }
            CrewNavigationCoordinator.Instance.Complete(this);
        }

        private void StartWalk(Phase next)
        {
            phase = next;
            phaseStartTime = Time.time;
            walkSeconds = Mathf.Max(1f, 7f - AssignedCrewman.Dexterity) + PositioningGraceSeconds;
        }

        private bool HasArrived() =>
            CrewNavigationCoordinator.Instance.IsPositioningComplete(this) || Time.time >= phaseStartTime + walkSeconds;

        private void GetPlayerUp()
        {
            // Not behind the game's menu (waking sets the time scale), nor during a recovery, nor until the eyes have
            // closed: the game refuses to wake someone still falling asleep, and would leave them asleep on their feet.
            if (Sleep.instance == null || PlayClock.Paused || GameState.recovering || GameState.currentlyLoading
                || (GameState.sleeping && !GameState.eyesFullyClosed))
                return;

            // Woken first, and out of bed only once the game is done waking them (2 s), at normal speed. In sleep the ship
            // sails metres a frame, and the game's check for the player being aboard trails behind her until the frame
            // ends: in a bed low in the stern they count as swimming, and only being in bed keeps them aboard.
            if (GameState.sleeping)
            {
                Sleep.instance.WakeUp();
                if (GameState.sleeping)
                    return;
                woken = true;
                SayRouse();
                return;
            }
            if (GameState.justWokeUp)
                return;

            // Stands them where they were when they got into the bed.
            Sleep.instance.LeaveBed();
            if (!woken)
                SayRouse();
            NotePlayerUp();
        }

        private void SayRouse() =>
            ChatterSystem.TrySay(AssignedCrewman, "bark.steward.rouse", CrewChats.Situation(), 1.0, null, 0, force: true, loud: true);

        private void NotePlayerUp()
        {
            VirtualCrewManager.Instance.NoteRoused();
            if (origin == null || unreachable)
            {
                Complete();
                return;
            }
            phase = Phase.Standing;
            phaseStartTime = Time.time;
        }

        private void StartEscort()
        {
            var context = CrewBoatContextResolver.Resolve();
            if (context == null || !context.WorldBoat || context.WorldBoat != origin.Boat || !context.PlayerEmbarked
                || PlayerSwimming.swimming || Refs.observerMirror == null || Refs.charController == null)
            {
                Finish(CrewTaskResult.Abandoned("the player is not aboard"));
                return;
            }

            // The steward ends up behind the spot, so the player in front of them is on it; if there is no deck there
            // (a wall, the deck below), on the spot itself.
            if (!TryFindDeck(origin.FeetLocal - origin.FacingLocal * EscortDistance, out var destination)
                && !TryFindDeck(origin.FeetLocal, out destination))
            {
                Finish(CrewTaskResult.Abandoned("no way back to where the player was"));
                return;
            }

            if (!CrewNavigationCoordinator.Instance.TryRetargetRolePositioning(this, destination,
                    Quaternion.LookRotation(origin.FacingLocal, Vector3.up), "steward rouse escort"))
            {
                Finish(CrewTaskResult.Abandoned("could not walk back to where the player was"));
                return;
            }
            StartWalk(Phase.Escorting);
            Refs.SetPlayerControl(state: false);
            playerControlTaken = true;
        }

        private static bool TryFindDeck(Vector3 local, out Vector3 deck) =>
            CrewNavigationCoordinator.Instance.TryProjectLocalToNavMeshQuiet(local, SpotReach, out deck)
            && Mathf.Abs(deck.y - local.y) <= SpotHeightReach;

        private void SetPlayerDown()
        {
            // Exactly where they were, if the steward got there; out of time on the way, where the steward is (OnFinished).
            if (origin.Boat && CrewNavigationCoordinator.Instance.TryGetOwnerWorldPose(this, out var crewPosition, out _))
            {
                Vector3 off = origin.Boat.InverseTransformPoint(crewPosition) - origin.FeetLocal;
                if (Mathf.Abs(off.y) <= SpotHeightReach * 2f && new Vector2(off.x, off.z).magnitude <= SpotReach + EscortDistance)
                {
                    StewardRequestNavigation.PlacePlayer(origin.Boat.TransformPoint(origin.PlayerLocal));
                    ReturnControl();
                }
            }
            Complete();
        }

        private void ReturnControl()
        {
            playerControlTaken = false;
            if (!GameState.inBed && !GameState.sleeping)
                Refs.SetPlayerControl(state: true);
        }
    }
}
