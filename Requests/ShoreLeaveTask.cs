using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// One crewman's shore leave (docs/ShoreLeave.md): wait their turn, walk to the way ashore (the mooring rope, or
    /// the deck edge when anchored) and leap onto the dock or the beach; then, until called back, keep choosing
    /// somewhere to go (<see cref="ShoreLeaveSpots"/>) — a stall to look over, the tavern's bar for a drink, a spot
    /// with a view — walk there round the buildings and spend a while. Called back, they walk to the dock and leap
    /// aboard; stranded (the boat no longer held), they are put on the ground by the ship and leap straight aboard.
    /// One hired during the leave is ashore already, and starts from where they were hired.
    ///
    /// The body is posed from here every frame (the navigation agent waits on deck at the way ashore, as for a haul).
    /// Places are kept in world space and moved with the port when the floating origin shifts the world.
    /// </summary>
    public sealed class ShoreLeaveTask : CrewTask
    {
        internal const int PriorityShoreLeave = 5;
        private const string Phase = "ShoreLeave";
        // Strolling pace before ShoreWalk's walking factor (x1.5): about 2 m/s.
        private const float StrollSpeed = 1.3f;
        private const float HurrySpeed = 2.2f;
        private const float LeapSpeed = 2.5f;
        private const float GangwayTimeoutSeconds = 25f;
        private const float TurnDegreesPerSecond = 240f;
        private const float SeatedHipsAboveGround = 0.10f;
        // At a stall that closes: a few seconds more before moving on.
        private const float ClosedStallLinger = 4f;
        // Just hired: this long with the Captain before they wander off.
        private const float HiredLinger = 4f;

        private enum Step
        {
            Waiting,
            ToGangway,
            Leaping,
            Ashore,
            ToDock,
            LeapAboard,
        }

        private readonly Crewman crewman;
        private readonly float releaseAt;
        private readonly Pose? hiredAt;
        /// <summary>Hired during the leave, where the Captain stands: they say their thanks themselves.</summary>
        internal bool StartedAshore { get; private set; }
        private readonly System.Random random;
        private Step step = Step.Waiting;
        private Transform boat;
        private bool hasBody;
        private bool navStarted;
        private float gangwayStart;
        private ShoreWalk walk;
        private Vector3 standWorld;
        private Quaternion standRotation = Quaternion.identity;
        private Quaternion facing = Quaternion.identity;
        private Transform frame;
        private Vector3 frameAt;
        private ShoreLeaveSpot spot;
        // The leave's route, kept from when it was given: the service may already have let go of it (shut down
        // mid-leave) by the time a cancelled crewman walks back.
        private ShoreRoute route;
        private ShoreRoute Route => route ?? (route = ShoreLeave.Route);
        // Standing inside (a tavern off the NavMesh): the way back out, walked straight, before walking on.
        private List<Vector3> wayOut;
        private ShoreLeaveActivity lastActivity;
        private int roundsNowhere; // in a row without a place to go
        private float dwellUntil;
        private float arrivedAt;
        private bool arrived;
        private float nextLookAt;
        private Vector3 lookTarget;
        private bool hasLookTarget;
        private bool spoke;
        private bool chatted;
        private float nextSipAt;
        private float sipStart = -1f;
        private bool holdingDrink;
        private CrewSeatPose seatPose;
        private bool recalled;
        private bool hurry;

        /// <param name="hiredAt">Where they stand ashore, just hired (world); null for one aboard.</param>
        public ShoreLeaveTask(Crewman crewman, float releaseAt, int seed, Pose? hiredAt = null)
        {
            this.crewman = crewman;
            this.releaseAt = releaseAt;
            this.hiredAt = hiredAt;
            random = new System.Random(seed);
        }

        public Crewman AssignedCrewman => crewman;
        public override string Label => "Shore leave";
        public override int Priority => PriorityShoreLeave;
        public override bool Preemptible => false;
        public override bool PausesStaminaDrain => true;
        public override bool CanBeDoneBy(ICrewMember member) => ReferenceEquals(member, crewman);

        /// <summary>Ashore (counting time and resting): off the boat and not yet leaping back aboard.</summary>
        internal bool IsAshore => step == Step.Ashore || step == Step.ToDock || (step == Step.Leaping && !hasBody);

        /// <summary>Has left the ship (so must come back to it).</summary>
        internal bool HasLeft => step >= Step.Leaping;

        internal ShoreLeaveSpot Spot => step == Step.Ashore && arrived ? spot : null;

        /// <summary>
        /// What they're up to, for <c>(leave=...)</c> in look.shore: <c>going</c> (still aboard or crossing over),
        /// <c>walking</c>, <c>shop</c>, <c>tavern</c>, <c>seated</c> (at a tavern table), <c>wander</c>,
        /// <c>resting</c> (sat down somewhere with a view) or <c>returning</c>.
        /// </summary>
        internal string LookActivity
        {
            get
            {
                switch (step)
                {
                    case Step.Waiting:
                    case Step.ToGangway:
                    case Step.Leaping: return "going";
                    case Step.ToDock:
                    case Step.LeapAboard: return "returning";
                }
                if (!arrived || spot == null) return "walking";
                switch (spot.Activity)
                {
                    case ShoreLeaveActivity.Shop: return "shop";
                    case ShoreLeaveActivity.Tavern: return spot.SeatHips.HasValue ? "seated" : "tavern";
                    default: return spot.Sit ? "resting" : "wander";
                }
            }
        }

        /// <summary>The Captain's look ashore: what they're doing and, at a stall, one of its goods and its price.</summary>
        internal LineContext FillLook(LineContext ctx)
        {
            string activity = LookActivity;
            ctx.Set("leave", activity);
            if (activity == "shop" && spot?.Shop)
            {
                ctx.Set("open", ShoreLeaveSpots.IsOpen(spot.Shop));
                var goods = ShoreLeaveSpots.Goods(spot.Shop);
                var item = goods.Count > 0 ? goods[random.Next(goods.Count)] : null;
                string name = ShoreLeaveSpots.ItemName(item);
                if (name != null) ctx.Set("item", name);
                string price = ShoreLeaveSpots.PriceOf(spot.Shop, item);
                if (price != null) ctx.Set("price", price);
            }
            return ctx;
        }

        /// <summary>What the crew window shows.</summary>
        public override string StatusText
        {
            get
            {
                switch (step)
                {
                    case Step.Waiting: return "waiting to go ashore";
                    case Step.ToGangway:
                    case Step.Leaping: return "going ashore";
                    case Step.ToDock:
                    case Step.LeapAboard: return "coming back aboard";
                }
                if (!arrived || spot == null) return "walking about ashore";
                switch (spot.Activity)
                {
                    case ShoreLeaveActivity.Shop: return "at the market";
                    case ShoreLeaveActivity.Tavern: return "in the tavern";
                    default: return "looking around";
                }
            }
        }

        public override double? Progress => walk != null && step != Step.Ashore ? walk.Progress : (double?)null;

        // ------------------------------------------------------------------ orders from the leave

        /// <summary>All hands return: stop what they're doing and come back aboard (or don't go at all).</summary>
        internal void Recall()
        {
            if (recalled || Status == CrewTaskStatus.Finished)
                return;
            recalled = true;
            switch (step)
            {
                case Step.Waiting:
                case Step.ToGangway:
                    Complete();   // never left
                    return;
                case Step.Ashore:
                    BeginReturn();
                    return;
            }
            // Leaping ashore: they turn round once they land. Already on the way back: carry on.
        }

        /// <summary>
        /// The boat isn't held any more: on the ground at <paramref name="ground"/> by the ship (or, with nowhere to
        /// stand, straight to the deck) and a leap aboard.
        /// </summary>
        internal void Strand(Vector3? ground)
        {
            if (Status == CrewTaskStatus.Finished)
                return;
            recalled = true;
            if (step == Step.Waiting || step == Step.ToGangway)
            {
                Complete();
                return;
            }
            if (step == Step.LeapAboard)
                return;   // mid-leap aboard: let them land
            ReleaseDrink();
            ShoreLeaveSpots.Release(this);
            if (!hasBody || !ground.HasValue || !boat)
            {
                Complete();   // straight to their spot on deck
                return;
            }
            Vector3 anchor = boat.TransformPoint(Route != null ? Route.BoatAnchorLocal : Vector3.zero);
            Quaternion rotation = ShoreWalk.LookRotation(ground.Value, anchor, facing);
            standWorld = ground.Value;
            facing = rotation;
            wayOut = null;
            CrewNavigationCoordinator.Instance.TrySetPoseOverrideWorld(this, standWorld, facing);
            walk = ShoreWalk.Single(ground.Value, rotation, anchor, rotation, ShoreWalk.JumpHeight, LeapSpeed);
            walk.Start();
            step = Step.LeapAboard;
            CrewDebugLog.Debug(Phase, crewman.Name + " stranded: put ashore by the ship, leaping aboard");
        }

        /// <summary>They are in the crew no longer: the leave ends where they stand, with no walk back to the ship.</summary>
        internal void LeftCrew(string reason) => Finish(CrewTaskResult.Abandoned(reason));

        // ------------------------------------------------------------------ task hooks

        protected override void OnBegin()
        {
            boat = CrewBoatContextResolver.GetActiveWorldBoat();
            step = Step.Waiting;
            if (hiredAt.HasValue)
                BeginAshore(hiredAt.Value);
        }

        protected override void OnTick(double dtSeconds)
        {
            if (!IsAshore)
                return;
            float minutes = VirtualCrewManager.Instance != null ? VirtualCrewManager.Instance.LastTickGameMinutes : 0f;
            if (minutes <= 0f)
                return;
            ShoreLeave.AddMinutesAshore(crewman, minutes);
            crewman.RestoreStamina(ShoreLeaveRules.StaminaRestored(crewman, minutes));
        }

        protected override void OnFrame(double dtSeconds)
        {
            float dt = (float)dtSeconds;
            if (!boat || CrewBoatContextResolver.GetActiveWorldBoat() != boat)
            {
                Finish(CrewTaskResult.Abandoned("the boat is no longer the active one"));
                return;
            }

            FollowWorldShift();
            var navigation = CrewNavigationCoordinator.Instance;
            switch (step)
            {
                case Step.Waiting:
                    if (Time.unscaledTime >= releaseAt)
                        BeginGangway(navigation);
                    break;
                case Step.ToGangway:
                    TickGangway(navigation);
                    break;
                case Step.Leaping:
                    if (SampleWalk(navigation))
                        Landed();
                    break;
                case Step.Ashore:
                    TickAshore(navigation, dt);
                    break;
                case Step.ToDock:
                    if (SampleWalk(navigation))
                        LeapAboard(navigation);
                    break;
                case Step.LeapAboard:
                    if (SampleWalk(navigation))
                        Complete();
                    break;
            }
        }

        // Asked to stop (the crew window, the leave torn down): like All Hands Return, a walk back first.
        protected override void OnCancel(CrewTaskResult why)
        {
            if (hasBody && step == Step.Ashore)
            {
                recalled = true;
                BeginReturn();
                return;
            }
            if (step == Step.ToDock || step == Step.LeapAboard || step == Step.Leaping)
            {
                recalled = true;
                return;   // already on the way; finishes when aboard
            }
            Finish(why);
        }

        protected override void OnFinished()
        {
            ReleaseDrink();
            ShoreLeaveSpots.Release(this);
            var navigation = CrewNavigationCoordinator.Instance;
            if (!navStarted || navigation == null)
                return;
            navStarted = false;
            // Landed on deck: released where they stand, they walk on to their rest spot. Cut short: back to the agent.
            if (Result.HasValue && Result.Value.Outcome == CrewTaskOutcome.Completed)
                navigation.Complete(this);
            else
                navigation.Cancel(this);
        }

        // ------------------------------------------------------------------ leaving the ship

        // Hired during the leave: their body stands where it stood by the trader, turned to the Captain. With no body to
        // place there they go over the side like the rest (still Waiting).
        private void BeginAshore(Pose at)
        {
            var navigation = CrewNavigationCoordinator.Instance;
            if (navigation == null || !boat || Route == null)
                return;
            Quaternion arrival = Quaternion.Inverse(boat.rotation) * ShoreWalk.LookRotation(Route.DockWorld, Route.BoatAnchorWorld, at.rotation);
            if (!navigation.TryBeginBoarding(this, crewman, Route.BoatAnchorLocal, arrival, at.position, at.rotation))
                return;
            hasBody = true;
            navStarted = true;
            standWorld = at.position;
            facing = at.rotation;
            standRotation = at.rotation;
            dwellUntil = Time.unscaledTime + HiredLinger;
            var cam = Camera.main;
            if (cam)
            {
                standRotation = ShoreWalk.LookRotation(standWorld, cam.transform.position, facing);
                SetLook(cam.transform.position);
                nextLookAt = dwellUntil;
            }
            arrived = true;
            StartedAshore = true;
            step = Step.Ashore;
            StartWorking();
            BoardTask.SayThanks(crewman);
            CrewDebugLog.Debug(Phase, crewman.Name + " starts ashore, where they were hired");
        }

        private void BeginGangway(CrewNavigationCoordinator navigation)
        {
            var route = ShoreLeave.Route;
            if (recalled || route == null)
            {
                Complete();
                return;
            }
            Quaternion arrival = Quaternion.Inverse(boat.rotation) * ShoreWalk.LookRotation(route.BoatAnchorWorld, route.DockWorld, boat.rotation);
            hasBody = navigation != null
                && navigation.TryBeginRolePositioning(this, crewman, route.BoatAnchorLocal, arrival, "shore leave");
            if (!hasBody)
            {
                // Nobody to walk: they are ashore in spirit (counted and rested), back the moment they're called.
                step = Step.Leaping;
                StartWorking();
                CrewDebugLog.Debug(Phase, crewman.Name + " goes ashore (no body to walk)");
                return;
            }
            navStarted = true;
            gangwayStart = Time.time;
            step = Step.ToGangway;
        }

        private void TickGangway(CrewNavigationCoordinator navigation)
        {
            if (recalled)
            {
                Complete();
                return;
            }
            bool there = navigation.IsPositioningComplete(this);
            if (!there && Time.time - gangwayStart < GangwayTimeoutSeconds)
                return;
            if (!there)
                navigation.ForceArrival(this);

            navigation.TryStopOwnerMotion(this);
            if (!navigation.TryGetCrewWorldPose(crewman, out var start, out var startRotation))
                navigation.TryGetOwnerWorldPose(this, out start, out startRotation);
            Vector3 dock = Route.DockWorld;
            Quaternion rotation = ShoreWalk.LookRotation(start, dock, startRotation);
            walk = ShoreWalk.Single(start, rotation, dock, rotation, ShoreWalk.JumpHeight, LeapSpeed);
            walk.Start();
            facing = rotation;
            step = Step.Leaping;
            StartWorking();
            CrewDebugLog.Debug(Phase, crewman.Name + " leaps ashore via " + Route.Label);
        }

        private void Landed()
        {
            walk = null;
            standWorld = Route.DockWorld;
            if (ShoreNavMesh.TrySnap(standWorld, 3f, out var ground))
                standWorld = ground;
            step = Step.Ashore;
            arrived = true;
            spot = null;
            dwellUntil = Time.unscaledTime + 1f + (float)random.NextDouble() * 2f;
            if (recalled)
                BeginReturn();
        }

        // ------------------------------------------------------------------ ashore

        private void TickAshore(CrewNavigationCoordinator navigation, float dt)
        {
            if (!hasBody)
                return;   // nothing to pose; they come back when recalled

            if (walk != null)
            {
                if (!SampleWalk(navigation))
                    return;
                walk = null;
                Arrive();
                return;
            }

            if (Time.unscaledTime >= dwellUntil)
            {
                ChooseNext();
                if (walk != null)
                    return;
            }

            // Standing (or sitting) there: turn to the spot's facing and do whatever the place is for.
            facing = Quaternion.RotateTowards(facing, standRotation, TurnDegreesPerSecond * dt);
            navigation.TrySetPoseOverrideWorld(this, standWorld, facing);
            var body = navigation.TryGetCrewBody(crewman);
            if (spot == null)
            {
                LookAround(body, 6f);
                return;
            }
            switch (spot.Activity)
            {
                case ShoreLeaveActivity.Shop:
                    TickShop(body);
                    break;
                case ShoreLeaveActivity.Tavern:
                    TickTavern(navigation, body);
                    break;
                default:
                    TickWander(body);
                    break;
            }
        }

        private void ChooseNext()
        {
            ReleaseDrink();
            Vector3 landing = ShoreLeave.LandingGround;
            var next = ShoreLeaveSpots.Choose(this, landing, OutsideNow, random, lastActivity);
            if (next == null)
            {
                // Nothing yet (the shore still being surveyed, or cut off): stand and look about a little longer.
                // One round may only have had bad luck with its random places.
                if (++roundsNowhere >= 5)
                    ShoreLeave.NoteNowhereToGo(crewman);
                spot = null;
                standRotation = facing;
                dwellUntil = Time.unscaledTime + 4f;
                return;
            }
            roundsNowhere = 0;
            spot = next;
            lastActivity = next.Activity;
            ShoreLeaveSpots.Claim(this, next.StandWorld);
            if (next.WayIn == null)
            {
                walk = WalkTo(next.StandWorld, next.Facing, StrollSpeed);
            }
            else
            {
                var way = new List<Vector3>(next.WayIn) { next.StandWorld };
                walk = WalkTo(way[0], ShoreWalk.LookRotation(way[0], way[1], facing), StrollSpeed);
                for (int i = 1; i < way.Count; i++)
                {
                    Quaternion along = ShoreWalk.LookRotation(way[i - 1], way[i], facing);
                    walk.Add(way[i - 1], along, way[i], i + 1 < way.Count ? ShoreWalk.LookRotation(way[i], way[i + 1], along) : next.Facing, 0f, StrollSpeed);
                }
            }
            walk.Start();
            arrived = false;
            CrewDebugLog.Debug(Phase, crewman.Name + " heads for " + next);
        }

        private void Arrive()
        {
            if (spot == null)
                return;
            standWorld = spot.StandWorld;
            standRotation = spot.Facing;
            if (spot.WayIn != null)
            {
                wayOut = new List<Vector3>(spot.WayIn);
                wayOut.Reverse();
            }
            else
            {
                wayOut = null;
            }
            arrived = true;
            arrivedAt = Time.unscaledTime;
            spoke = false;
            chatted = false;
            hasLookTarget = false;
            nextLookAt = 0f;
            seatPose = (CrewSeatPose)random.Next(4);
            switch (spot.Activity)
            {
                case ShoreLeaveActivity.Shop:
                    dwellUntil = arrivedAt + Range(25f, 55f);
                    break;
                case ShoreLeaveActivity.Tavern:
                    dwellUntil = arrivedAt + Range(70f, 160f);
                    holdingDrink = spot.DrinkPrefab
                        && CrewNavigationCoordinator.Instance.HoldTemporaryItem(crewman, this, spot.DrinkPrefab, "drink");
                    nextSipAt = arrivedAt + Range(3f, 6f);
                    break;
                default:
                    dwellUntil = arrivedAt + Range(spot.Sit ? 45f : 25f, spot.Sit ? 100f : 60f);
                    break;
            }
        }

        private void TickShop(ICrewBodyAnimator body)
        {
            // The keeper went home (evening): move on shortly.
            if (!ShoreLeaveSpots.IsOpen(spot.Shop) && dwellUntil > Time.unscaledTime + ClosedStallLinger)
                dwellUntil = Time.unscaledTime + ClosedStallLinger;
            var goods = ShoreLeaveSpots.Goods(spot.Shop);
            if (Time.unscaledTime >= nextLookAt)
            {
                nextLookAt = Time.unscaledTime + Range(2.5f, 5f);
                var keeper = spot.Shop ? spot.Shop.GetShopkeeper() : null;
                if (goods.Count > 0 && random.NextDouble() < 0.8)
                    SetLook(goods[random.Next(goods.Count)].transform.position);
                else if (keeper)
                    SetLook(keeper.transform.position + Vector3.up * 1.6f);
            }
            if (hasLookTarget)
                body?.SetLookTarget(lookTarget);

            if (!spoke && Time.unscaledTime - arrivedAt > 3f)
            {
                spoke = true;
                var item = goods.Count > 0 ? goods[random.Next(goods.Count)] : null;
                var ctx = new LineContext();
                string name = ShoreLeaveSpots.ItemName(item);
                if (name != null) ctx.Set("item", name);
                string price = ShoreLeaveSpots.PriceOf(spot.Shop, item);
                if (price != null) ctx.Set("price", price);
                if (item) SetLook(item.transform.position);
                string said = ChatterSystem.TrySay(crewman, "shore.shop", ctx, 0.6, "shore.shop", 20);
                CrewDebugLog.Debug(Phase, crewman.Name + " at the stall: " + said);
            }
            TryChat("chat.shore_shop", 8f);
        }

        private void TickTavern(CrewNavigationCoordinator navigation, ICrewBodyAnimator body)
        {
            if (spot.SeatHips.HasValue && body != null && Time.unscaledTime - arrivedAt > 0.5f)
                body.SetSeat(spot.SeatHips.Value, standRotation * Vector3.forward, CrewSeatPose.FeetDown, standWorld.y);
            if (Time.unscaledTime >= nextLookAt)
            {
                nextLookAt = Time.unscaledTime + Range(3f, 7f);
                var mate = ShoreLeave.CompanionAt(this, spot);
                if (mate != null && navigation.TryGetCrewWorldPose(mate, out var matePosition, out _) && random.NextDouble() < 0.6)
                    SetLook(matePosition + Vector3.up * 1.6f);
                else
                    SetLook(standWorld + standRotation * new Vector3(Range(-2f, 2f), 0f, 4f) + Vector3.up * Range(1.2f, 1.8f));
            }
            if (hasLookTarget)
                body?.SetLookTarget(lookTarget);

            if (holdingDrink && !navigation.IsHoldingTemporaryItem(crewman, this))
                holdingDrink = false;
            if (holdingDrink)
                TickSip(navigation);

            if (!spoke && Time.unscaledTime - arrivedAt > 5f)
            {
                spoke = true;
                string said = ChatterSystem.TrySay(crewman, "shore.tavern", new LineContext(), 0.4, "shore.tavern", 30);
                CrewDebugLog.Debug(Phase, crewman.Name + " at the bar: " + said);
            }
            TryChat("chat.shore_tavern", 12f);
        }

        // Every so often a sip: the drink raised to the lips and lowered again, about two and a half seconds.
        private void TickSip(CrewNavigationCoordinator navigation)
        {
            float now = Time.unscaledTime;
            if (sipStart < 0f)
            {
                if (now < nextSipAt || !ChatterSystem.CanTalk(crewman))   // not mid-sentence
                    return;
                sipStart = now;
            }
            float t = (now - sipStart) / 2.6f;
            float sip = t < 0.3f ? Mathf.SmoothStep(0f, 1f, t / 0.3f) : t < 0.7f ? 1f : Mathf.SmoothStep(1f, 0f, (t - 0.7f) / 0.3f);
            if (t >= 1f)
            {
                sip = 0f;
                sipStart = -1f;
                nextSipAt = now + Range(7f, 16f);
            }
            navigation.SetHeldSip(crewman, this, sip);
        }

        private void TickWander(ICrewBodyAnimator body)
        {
            if (spot.Sit && body != null && Time.unscaledTime - arrivedAt > 1f)
            {
                Vector3 forward = standRotation * Vector3.forward;
                body.SetSeat(standWorld + Vector3.up * SeatedHipsAboveGround, forward, seatPose, standWorld.y);
            }
            LookAround(body, 15f);
            if (!spoke && Time.unscaledTime - arrivedAt > 6f)
            {
                spoke = true;
                string said = ChatterSystem.TrySay(crewman, "shore.wander", new LineContext(), 0.25, "shore.wander", 60);
                CrewDebugLog.Debug(Phase, crewman.Name + " looking around: " + said);
            }
        }

        // Slow looks across the view: a point some way off, a little left or right of where they face.
        private void LookAround(ICrewBodyAnimator body, float distance)
        {
            if (Time.unscaledTime >= nextLookAt)
            {
                nextLookAt = Time.unscaledTime + Range(3f, 6.5f);
                Vector3 dir = Quaternion.Euler(0f, Range(-75f, 75f), 0f) * (standRotation * Vector3.forward);
                SetLook(standWorld + dir * distance + Vector3.up * Range(0.5f, 3.5f));
            }
            if (hasLookTarget)
                body?.SetLookTarget(lookTarget);
        }

        // Two crew at the same stall (or both at the bar) may talk; the one who got there second opens.
        private void TryChat(string topic, float afterSeconds)
        {
            if (chatted || Time.unscaledTime - arrivedAt < afterSeconds)
                return;
            chatted = true;
            var mate = ShoreLeave.CompanionAt(this, spot);
            if (mate == null || random.NextDouble() > 0.6)
                return;
            string result = CrewChats.Start(crewman, mate, topic);
            CrewDebugLog.Debug(Phase, crewman.Name + " and " + mate.Name + ": " + result);
        }

        private void SetLook(Vector3 world)
        {
            lookTarget = world;
            hasLookTarget = true;
        }

        private void ReleaseDrink()
        {
            if (!holdingDrink)
                return;
            holdingDrink = false;
            sipStart = -1f;
            CrewNavigationCoordinator.Instance?.ReleaseTemporaryItem(crewman, this);
        }

        // ------------------------------------------------------------------ coming back

        private void BeginReturn()
        {
            ReleaseDrink();
            ShoreLeaveSpots.Release(this);
            if (!hasBody)
            {
                Complete();
                return;
            }
            if (Route == null)
            {
                Complete();   // no way back known: straight to their spot on deck
                return;
            }
            hurry = true;
            Vector3 dock = Route.DockWorld;
            walk = WalkTo(dock, ShoreWalk.LookRotation(OutsideNow, dock, facing), HurrySpeed);
            walk.Start();
            step = Step.ToDock;
            CrewDebugLog.Debug(Phase, crewman.Name + " heads back to " + Route.Label);
        }

        private void LeapAboard(CrewNavigationCoordinator navigation)
        {
            Vector3 dock = Route.DockWorld;
            Vector3 anchor = Route.BoatAnchorWorld;
            Quaternion rotation = ShoreWalk.LookRotation(dock, anchor, facing);
            walk = ShoreWalk.Single(standWorld, rotation, anchor, rotation, ShoreWalk.JumpHeight, LeapSpeed);
            walk.Start();
            step = Step.LeapAboard;
        }

        // ------------------------------------------------------------------ helpers

        // Where the crewman is, or the doorway when inside: where a walk round the buildings starts.
        private Vector3 OutsideNow => wayOut != null && wayOut.Count > 0 ? wayOut[wayOut.Count - 1] : standWorld;

        // A walk from where the crewman stands: out through the doorway first when inside, then round the buildings.
        private ShoreWalk WalkTo(Vector3 to, Quaternion toRotation, float speed)
        {
            var result = new ShoreWalk();
            Vector3 from = standWorld;
            Quaternion rotation = facing;
            if (wayOut != null)
            {
                foreach (var point in wayOut)
                {
                    Quaternion along = ShoreWalk.LookRotation(from, point, rotation);
                    result.Add(from, rotation, point, along, 0f, speed);
                    from = point;
                    rotation = along;
                }
                wayOut = null;
            }
            result.AddShoreWalk(from, rotation, to, toRotation, speed, 0f);
            return result;
        }

        // Walks the current walk one frame; true when it has ended (the pose is then its end).
        private bool SampleWalk(CrewNavigationCoordinator navigation)
        {
            if (walk == null)
                return true;
            if (!walk.TrySample(out var position, out var rotation, out _, out bool done))
                return true;
            standWorld = position;
            facing = rotation;
            navigation.TrySetPoseOverrideWorld(this, position, rotation);
            return done;
        }

        // The floating origin moves the world under the crew: move what's kept in world space with the port.
        private void FollowWorldShift()
        {
            var current = ShoreNavMesh.Frame;
            if (current != frame)
            {
                frame = current;
                frameAt = frame ? frame.position : Vector3.zero;
                return;
            }
            if (!frame)
                return;
            Vector3 delta = frame.position - frameAt;
            if (delta.sqrMagnitude < 1e-6f)
                return;
            frameAt = frame.position;
            standWorld += delta;
            lookTarget += delta;
            walk?.Translate(delta);
            if (wayOut != null)
                for (int i = 0; i < wayOut.Count; i++)
                    wayOut[i] += delta;
            if (spot != null)
            {
                spot.StandWorld += delta;
                if (spot.SeatHips.HasValue)
                    spot.SeatHips = spot.SeatHips.Value + delta;
                if (spot.WayIn != null)
                    for (int i = 0; i < spot.WayIn.Count; i++)
                        spot.WayIn[i] += delta;
            }
        }

        private float Range(float min, float max) => min + (float)random.NextDouble() * (max - min);
    }
}
