using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A crewman just hired at a port thanks the Captain where they stand (react.crew_hired, with a nod), then walks
    /// from beside the trader to the boat and comes aboard: round the port's buildings to the dock (or the landing,
    /// anchored), a leap onto the deck, then on to their rest spot. The same way back aboard a deckhand takes after
    /// selling cargo (<see cref="ShoreWalk.Aboard"/>). Started at once for the new hire (TaskBoard.AssignNow), who
    /// does nothing else meanwhile. With no way between the boat and the shore (the boat isn't held, or is anchored
    /// too far off) they are simply aboard, and thank the Captain from there (<see cref="CrewReactions"/>).
    /// </summary>
    public sealed class BoardTask : CrewTask
    {
        internal const string ThanksKey = "react.crew_hired";
        // Walking pace before ShoreWalk's walking factor (x1.5): an unhurried 3 m/s ashore.
        private const float WalkSpeed = 2f;
        // They stand this long thanking the Captain before they set off, nodding this far in.
        private const float ThanksSeconds = 2f;
        private const float NodAtSeconds = 0.35f;
        private const float TurnDegreesPerSecond = 300f;

        private readonly Crewman crewman;
        // World space, so moved along when the floating origin shifts the world (see FollowWorldShift).
        private Vector3 startWorld;
        private readonly Quaternion startRotation;
        private Transform boat;
        private ShoreRoute route;
        // Where the route's dock stood last frame: it moves with the world, so a jump in it is an origin shift.
        private Vector3 shiftFrameAt;
        private ShoreWalk walk;
        private bool started;
        private float thanksStart;
        private Quaternion facing;
        private bool thanked;
        private bool nodded;

        public BoardTask(Crewman crewman, Vector3 startWorld, Quaternion startRotation)
        {
            this.crewman = crewman;
            this.startWorld = startWorld;
            this.startRotation = startRotation;
        }

        public Crewman AssignedCrewman => crewman;
        public override string Label => "Come aboard";
        public override bool Preemptible => false;
        public override bool CanBeDoneBy(ICrewMember member) => ReferenceEquals(member, crewman);
        public override string StatusText => walk == null && started ? "thanking the Captain" : "coming aboard";
        public override double? Progress => walk != null ? walk.Progress : (double?)null;

        protected override void OnBegin()
        {
            var navigation = CrewNavigationCoordinator.Instance;
            boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (navigation == null || !boat || !ShoreRoute.IsBoatHeld() || !ShoreRoute.TryFind(boat.position, out route))
            {
                Finish(new CrewTaskResult(CrewTaskOutcome.Completed, "no way ashore; came straight aboard"));
                return;
            }

            Vector3 anchor = route.BoatAnchorWorld;
            Quaternion arrivalWorld = ShoreWalk.LookRotation(route.DockWorld, anchor, startRotation);
            Quaternion arrivalLocal = Quaternion.Inverse(boat.rotation) * arrivalWorld;
            if (!navigation.TryBeginBoarding(this, crewman, route.BoatAnchorLocal, arrivalLocal, startWorld, startRotation))
            {
                Finish(new CrewTaskResult(CrewTaskOutcome.Completed, "no body aboard to walk; came straight aboard"));
                return;
            }

            started = true;
            shiftFrameAt = route.DockWorld;
            thanksStart = Time.time;
            facing = startRotation;
            StartWorking();
        }

        protected override void OnFrame(double dtSeconds)
        {
            if (!started)
                return;

            // The player took another boat (or the scene went): they are aboard the one they joined.
            if (!boat || CrewBoatContextResolver.GetActiveWorldBoat() != boat)
            {
                Finish(CrewTaskResult.Abandoned("the boat is no longer the active one"));
                return;
            }

            FollowWorldShift();

            var navigation = CrewNavigationCoordinator.Instance;
            if (walk == null)
            {
                TickThanks(navigation, (float)dtSeconds);
                return;
            }

            if (!walk.TrySample(out var position, out var rotation, out _, out bool done))
            {
                Complete();
                return;
            }

            navigation.TrySetPoseOverrideWorld(this, position, rotation);
            if (done)
                Complete();
        }

        // The floating origin moved the world (boat, port and dock) mid-walk: move the walk and the hiring spot with it,
        // or they'd walk on where the port used to be.
        private void FollowWorldShift()
        {
            Vector3 dock = route.DockWorld;
            Vector3 delta = dock - shiftFrameAt;
            if (delta.sqrMagnitude < 1e-6f)
                return;

            shiftFrameAt = dock;
            startWorld += delta;
            walk?.Translate(delta);
            CrewDebugLog.Debug("Recruits", "World shifted by " + delta + "; moved " + crewman.Name + "'s walk aboard with it.");
        }

        // Standing where they were hired, turned to the Captain: their thanks on the first frame (once the body is
        // drawn there), a nod, and after ThanksSeconds they set off.
        private void TickThanks(CrewNavigationCoordinator navigation, float dt)
        {
            float elapsed = Time.time - thanksStart;
            var cam = Camera.main;
            if (cam)
            {
                Vector3 toCaptain = cam.transform.position - startWorld;
                toCaptain.y = 0f;
                if (toCaptain.sqrMagnitude > 0.01f)
                    facing = Quaternion.RotateTowards(facing, Quaternion.LookRotation(toCaptain.normalized, Vector3.up), TurnDegreesPerSecond * dt);
            }
            navigation.TrySetPoseOverrideWorld(this, startWorld, facing);

            var body = navigation.TryGetCrewBody(crewman);
            if (body != null && cam)
                body.SetLookTarget(cam.transform.position);

            if (!thanked)
            {
                thanked = true;
                SayThanks();
            }
            if (!nodded && elapsed >= NodAtSeconds)
            {
                nodded = true;
                body?.Nod();
            }
            if (elapsed < ThanksSeconds)
                return;

            walk = ShoreWalk.Aboard(startWorld, facing, route.DockWorld, route.BoatAnchorWorld, WalkSpeed);
            walk.Start();
            CrewDebugLog.Debug("Recruits", crewman.Name + " walks aboard via " + route.Label + " (" + walk.Count + " pieces)");
        }

        // The hire's thanks opens the crew's welcome (react.crew_hired, crewmates may reply); if the reaction
        // didn't give it to them (reactions off, the chatter gate), they say it on their own.
        private void SayThanks() => SayThanks(crewman);

        internal static void SayThanks(Crewman crewman)
        {
            var ctx = new LineContext().Set("target", crewman.Name);
            string fired = CrewReactions.Fire(ThanksKey, ctx, opener: crewman);
            string result = fired;
            if (fired == null || !fired.Contains(crewman.Name + " [" + ThanksKey + "]"))
                result = ChatterSystem.TrySay(crewman, ThanksKey, ctx, 1, null, 0, force: true);
            CrewDebugLog.Debug("Recruits", crewman.Name + " thanks the Captain: " + result);
        }

        protected override void OnFinished()
        {
            if (!started)
                return;
            started = false;
            var navigation = CrewNavigationCoordinator.Instance;
            if (navigation == null)
                return;
            // Landed: released where they stand on deck, they walk on to their rest spot. Cut short: back to the agent.
            if (Result.HasValue && Result.Value.Outcome == CrewTaskOutcome.Completed)
                navigation.Complete(this);
            else
                navigation.Cancel(this);
        }
    }
}
