using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Carry one marked item ashore to the trader and sell it, then walk back. Cancelled mid-haul, the cargo is carried
    /// back aboard first (a slow cancel). A board task (architecture step 4); replaces HaulSellRequest.
    /// </summary>
    public sealed class HaulSellTask : CrewTask
    {
        internal const int PriorityHaulSell = 20;
        private const float PositioningGraceSeconds = 6f;
        private const float SellDistance = 2.5f;
        private const float HaulSpeed = 2.25f;
        private const float ReturnSpeed = 2.75f;
        private const float JumpHeight = ShoreWalk.JumpHeight;
        // A haul walk that ends further than SellDistance from the trader is walked again from there when the trader is
        // this close, at most MaxSellRewalks times; otherwise the cargo is put back aboard and the sale given up.
        private const float SellRewalkRange = 30f;
        private const int MaxSellRewalks = 1;

        private readonly ShipItem item;
        private readonly PortDude portDude;
        private readonly Port port;
        private readonly IslandMarket market;
        private readonly int goodIndex;

        private Transform originBoat;
        private Transform originTopBoat;
        private float positioningStartTime;
        private float positioningTimeTotal;
        private bool concretePositioning;
        private ShoreWalk route;
        private bool routeCarriesCargo;
        private Vector3 haulStartPosition;
        private Quaternion haulStartRotation;
        private Vector3 haulEndPosition;
        private Quaternion haulEndRotation;
        private Vector3 returnLocalPosition;
        private Quaternion returnLocalRotation;
        private Collider itemCollider;
        private bool itemColliderWasEnabled;
        private ItemRigidbody itemRigidbody;
        private bool itemRigidbodyDisableColWasSet;
        private bool itemRigidbodyWasEnabled;
        private Rigidbody itemBody;
        private bool itemBodyWasKinematic;
        private bool itemBodyDetectCollisionsWasEnabled;
        private Collider[] itemRigidbodyColliders;
        private bool[] itemRigidbodyColliderStates;
        private Collider[] itemChildColliders;
        private bool[] itemChildColliderStates;
        private BoatMass boatMass;
        private bool removedFromBoatMass;
        private Phase phase = Phase.Waiting;
        private bool restoringCanceledCargo;
        private ShoreRoute activeRoute;
        private bool navigatingToMooring;
        private float cargoCarryHeightOffset;
        private bool suspendedForSave;
        // The routes are world space; the floating origin moves the world under them (see FollowWorldShift). The
        // trader moves with it, so where it stood last frame says how far.
        private Vector3 shiftFrameAt;
        // A haul walk that ended out of reach of the trader (see FinishHaulOutOfReach): how many times re-walked.
        private int sellRewalks;
        // A dockhand hired ashore (Dockhands) walks to the mooring and aboard before going to the cargo.
        private ShoreWalk boardingWalk;
        // A dockhand stoops for the cargo first: when they began to.
        private float liftStartedAt;
        private const float LiftSeconds = 0.7f;

        private enum Phase
        {
            Waiting,
            Hauling,
            Returning
        }

        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;
        // Set once a path below has put the cargo and its sale mark right; otherwise OnFinished does it.
        private bool cleanedUp;

        public override string Label => "Haul & Sell " + ItemName;
        public override int Priority => PriorityHaulSell;

        public override string StatusText =>
            IsReturningCanceledCargo ? "returning canceled cargo" : IsReturning ? "returning from sale" : null;

        public override double? Progress =>
            Status == CrewTaskStatus.Positioning ? GetPositioningProgress() / 100.0
            : Status == CrewTaskStatus.Working ? GetProgress() / 100.0
            : (double?)null;

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && (VirtualCrewManager.IsDeckhand(c) || Dockhands.Is(c));

        public override double EstimateCost(ICrewMember member)
        {
            if (!(member is Crewman crewman) || !item)
                return float.MaxValue;

            Transform worldBoat = item.currentActualBoat
                ? item.currentActualBoat
                : CrewBoatContextResolver.GetActiveWorldBoat();
            if (!worldBoat)
                return float.MaxValue;

            Vector3 localPosition = worldBoat.InverseTransformPoint(item.transform.position);
            return CrewNavigationCoordinator.Instance.EstimateDistanceToLocalPosition(crewman, localPosition);
        }

        // Don't pick up new cargo, or abort-and-restore suspended cargo, while a save is capturing items.
        protected override void OnWaiting(double dtSeconds)
        {
            if (!VirtualCrewManager.Instance.IsHaulSellSuspendedForSave)
                AbortIfPlayerLeftOriginBoat();
        }

        protected override void OnTick(double dtSeconds)
        {
            if (VirtualCrewManager.Instance.IsHaulSellSuspendedForSave || AbortIfPlayerLeftOriginBoat())
                return;
            if (Status != CrewTaskStatus.Positioning || boardingWalk != null || liftStartedAt > 0f || !IsPositioningComplete() && !IsPositioningTimedOut())
                return;
            if (Dockhands.Is(AssignedCrewman))
                liftStartedAt = Time.time;
            else
                BeginHaul();
        }

        protected override void OnFrame(double dtSeconds)
        {
            if (Status == CrewTaskStatus.Positioning)
                UpdateDockhandFrame();
            else
                UpdateFrame();
        }

        // Before the haul: a dockhand comes aboard, and once at the cargo stoops to take hold of it.
        private void UpdateDockhandFrame()
        {
            if (VirtualCrewManager.Instance.IsHaulSellSuspendedForSave)
                return;
            if (boardingWalk != null)
            {
                FollowWorldShift();
                if (boardingWalk.TrySample(out var position, out var rotation, out _, out bool done))
                    CrewNavigationCoordinator.Instance.TrySetPoseOverrideWorld(this, position, rotation);
                if (!done)
                    return;
                boardingWalk = null;
                positioningStartTime = Time.time;
                if (item && IsOriginBoatActive())
                    CrewNavigationCoordinator.Instance.TryRetargetRolePositioning(this,
                        originBoat.InverseTransformPoint(item.transform.position),
                        Quaternion.Inverse(originBoat.rotation) * item.transform.rotation, "haul sell cargo='" + item.name + "'");
                return;
            }
            if (liftStartedAt <= 0f)
                return;
            float t = (Time.time - liftStartedAt) / LiftSeconds;
            Dockhands.Stoop(AssignedCrewman, Mathf.SmoothStep(0f, 1f, t * 1.4f));
            if (t >= 1f)
                BeginHaul();
        }

        public string CommandName => "Haul & Sell";
        public ShipItem Item => item;
        public string ItemName => item ? item.name : "cargo";
        public bool IsReturning => phase == Phase.Returning && Status == CrewTaskStatus.Working;
        public bool IsReturningCanceledCargo => restoringCanceledCargo && IsReturning;

        public bool AbortIfPlayerLeftOriginBoat()
        {
            if (Status == CrewTaskStatus.Finished || IsOriginBoatActive())
                return false;

            AbortAndUnmark();
            return true;
        }

        public HaulSellTask(ShipItem item, PortDude portDude, int goodIndex)
        {
            this.item = item;
            this.portDude = portDude;
            this.port = portDude ? portDude.GetPort() : null;
            this.market = port ? port.GetComponent<IslandMarket>() : null;
            this.goodIndex = goodIndex;
            this.originBoat = item ? item.currentActualBoat : null;
            this.originTopBoat = originBoat && originBoat.parent ? originBoat.parent : CrewBoatContextResolver.GetActiveTopBoat();
        }

        protected override void OnBegin()
        {
            var crewman = AssignedCrewman;
            positioningTimeTotal = Mathf.Max(1f, 7f - crewman.Dexterity);
            positioningStartTime = Time.time;

            concretePositioning = false;
            ResolveOriginBoat();

            // A dockhand ashore already has a body on this job, where they stand.
            if (item && IsOriginBoatActive() && CrewNavigationCoordinator.Instance.IsTracking(this)
                && CrewNavigationCoordinator.Instance.TryGetCrewWorldPose(crewman, out var from, out var facing)
                && ShoreRoute.TryFind(item.transform.position, out var way, crewman, forLeave: false, quiet: true))
            {
                concretePositioning = true;
                if (portDude)
                    shiftFrameAt = portDude.transform.position;
                boardingWalk = ShoreWalk.Aboard(from, facing, way.DockWorld, way.BoatAnchorWorld, ReturnSpeed);
                boardingWalk.Start();
                return;
            }

            if (item && IsOriginBoatActive())
            {
                Vector3 localPosition = originBoat.InverseTransformPoint(item.transform.position);
                Quaternion localRotation = Quaternion.Inverse(originBoat.rotation) * item.transform.rotation;
                concretePositioning = CrewNavigationCoordinator.Instance.TryBeginRolePositioning(
                    this, crewman, localPosition, localRotation, "haul sell cargo='" + item.name + "'");
            }
        }

        private bool IsPositioningComplete()
        {
            if (Status != CrewTaskStatus.Positioning)
                return false;

            if (concretePositioning)
                return CrewNavigationCoordinator.Instance.IsPositioningComplete(this);

            return Time.time >= positioningStartTime + positioningTimeTotal;
        }

        private bool IsPositioningTimedOut()
        {
            return Status == CrewTaskStatus.Positioning
                && Time.time >= positioningStartTime + positioningTimeTotal + PositioningGraceSeconds;
        }

        private float GetPositioningProgress()
        {
            if (concretePositioning)
                return CrewNavigationCoordinator.Instance.GetPositioningProgress(this);

            return positioningTimeTotal <= 0f
                ? 0f
                : Mathf.Clamp01(1f - (Time.time - positioningStartTime) / positioningTimeTotal) * 100f;
        }

        private void BeginHaul()
        {
            if (Status != CrewTaskStatus.Positioning)
                return;

            if (!IsOriginBoatActive())
            {
                AbortAndUnmark();
                return;
            }

            if (concretePositioning)
            {
                concretePositioning = false;
            }

            if (!item || !portDude || market == null)
            {
                AbortAndUnmark();
                return;
            }

            DisableCargoCollision();
            RemoveCargoFromBoatMass();
            shiftFrameAt = portDude.transform.position;
            sellRewalks = 0;
            haulStartPosition = item.transform.position;
            haulStartRotation = item.transform.rotation;
            ResolveOriginBoat();
            returnLocalPosition = originBoat
                ? originBoat.InverseTransformPoint(haulStartPosition)
                : Vector3.zero;
            returnLocalRotation = originBoat
                ? Quaternion.Inverse(originBoat.rotation) * haulStartRotation
                : haulStartRotation;
            if (!ShoreRoute.TryFind(haulStartPosition, out activeRoute, AssignedCrewman))
            {
                ReturnCargoToOrigin();
                RestoreCargoCollision();
                RestoreCargoToBoatMass();
                SupercargoTradeService.RemoveSellStamp(item);
                Done(CrewTaskResult.Failed("no way ashore from here"));
                return;
            }

            haulEndPosition = portDude.transform.position + Vector3.up * GetCarryLift();
            haulEndRotation = GetLookRotation(haulStartPosition, haulEndPosition, haulStartRotation);
            if (!BeginNavigateToMooring())
                BeginRoute(BuildRoute(haulStartPosition, haulStartRotation, haulEndPosition, haulEndRotation, activeRoute, toPort: true), carriesCargo: true);
            phase = Phase.Hauling;
            StartWorking();
        }

        private void UpdateFrame()
        {
            if (Status != CrewTaskStatus.Working)
                return;

            FollowWorldShift();

            if (suspendedForSave)
            {
                // Fallback if the save never completed (e.g. the game refused to save).
                if (VirtualCrewManager.Instance.IsHaulSellSuspendedForSave)
                    return;
                ResumeAfterSave();
            }

            if (!IsOriginBoatActive())
            {
                AbortAndUnmark();
                return;
            }

            if (phase == Phase.Returning)
            {
                UpdateReturnFrame();
                return;
            }

            if (!item || !portDude || market == null)
            {
                BeginReturn();
                return;
            }

            if (navigatingToMooring)
            {
                UpdateCargoDuringMooringNavigation();
                if (!CrewNavigationCoordinator.Instance.IsPositioningComplete(this))
                    return;

                navigatingToMooring = false;
                Vector3 start = item.transform.position;
                Quaternion startRotation = item.transform.rotation;
                BeginRoute(BuildPortRouteFromBoatAnchor(start, startRotation, haulEndPosition, haulEndRotation, activeRoute), carriesCargo: true);
                return;
            }

            if (!UpdateRoute())
                return;

            if (Vector3.Distance(item.transform.position, portDude.transform.position) > SellDistance)
            {
                FinishHaulOutOfReach();
                return;
            }

            if (!SupercargoTradeService.TrySellCargoAtPort(item, market, goodIndex, AssignedCrewman))
            {
                BeginCanceledCargoReturn();
                return;
            }
            if (Dockhands.Is(AssignedCrewman))
            {
                // Paid, and done: they're home. The next job is given to them from here.
                Dockhands.Delivered(AssignedCrewman);
                Done();
                return;
            }
            BeginReturn();
        }

        // The floating origin moved the world (boat, port and trader) while the walk was in hand: move the walk and
        // the world-space ends with it, or it finishes where the trader used to be.
        private void FollowWorldShift()
        {
            if (!portDude)
                return;

            Vector3 delta = portDude.transform.position - shiftFrameAt;
            if (delta.sqrMagnitude < 1e-6f)
                return;

            shiftFrameAt = portDude.transform.position;
            haulStartPosition += delta;
            haulEndPosition += delta;
            route?.Translate(delta);
            boardingWalk?.Translate(delta);
            CrewDebugLog.Debug("HaulSell", "World shifted by " + delta + "; moved " + AssignedCrewman?.Name + "'s haul of " + ItemName + " with it.");
        }

        // The haul walk is over but the cargo isn't at the trader. Walk the rest when it's close; otherwise (or after
        // a re-walk that missed too) put the cargo and the deckhand back aboard and give up the sale, rather than
        // standing there for good.
        private void FinishHaulOutOfReach()
        {
            float distance = Vector3.Distance(item.transform.position, portDude.transform.position);
            if (sellRewalks < MaxSellRewalks && distance <= SellRewalkRange)
            {
                sellRewalks++;
                CrewDebugLog.Warn("HaulSell", AssignedCrewman?.Name + " ended the haul of " + ItemName + " " + distance.ToString("0.0") + " m from the trader; walking the rest.");
                var walk = new ShoreWalk();
                walk.AddShoreWalk(item.transform.position, item.transform.rotation, haulEndPosition, haulEndRotation, GetHaulSpeed(), GetCarryLift());
                BeginRoute(walk, carriesCargo: true);
                return;
            }

            CrewDebugLog.Warn("HaulSell", AssignedCrewman?.Name + " ended the haul of " + ItemName + " " + distance.ToString("0.0") + " m from the trader; putting it back aboard.");
            ReturnCargoToOrigin();
            RestoreCargoCollision();
            RestoreCargoToBoatMass();
            SupercargoTradeService.RemoveSellStamp(item);
            CrewNavigationCoordinator.Instance.TrySetPoseOverrideWorld(this, GetReturnWorldPosition(), GetReturnWorldRotation());
            Done(CrewTaskResult.Failed("lost the way to the trader; the cargo is back aboard"));
        }

        private float GetProgress()
        {
            if (Status != CrewTaskStatus.Working)
                return 0f;

            return route != null ? route.Progress * 100f : 0f;
        }

        // Mid-haul the cargo is carried back aboard first; the task finishes when it is down (see Done).
        protected override void OnCancel(CrewTaskResult why)
        {
            if (concretePositioning)
            {
                CrewNavigationCoordinator.Instance.Cancel(this);
                concretePositioning = false;
            }

            if (Status == CrewTaskStatus.Working && item && phase == Phase.Hauling)
            {
                SupercargoTradeService.RemoveSellStamp(item);
                BeginCanceledCargoReturn();
                return;
            }

            if (phase != Phase.Waiting)
                ReturnCargoToOrigin();
            RestoreCargoCollision();
            RestoreCargoToBoatMass();
            SupercargoTradeService.RemoveSellStamp(item);
            Done();
        }

        private float GetHaulSpeed()
        {
            float statBonus = AssignedCrewman != null ? AssignedCrewman.Strength * 0.15f : 0f;
            return HaulSpeed + statBonus;
        }

        private float GetCargoHalfHeight()
        {
            var renderer = item ? item.GetComponent<Renderer>() : null;
            return renderer != null ? renderer.bounds.extents.y : 0.5f;
        }

        // How high the cargo is carried above the ground ashore.
        private float GetCarryLift()
        {
            return Mathf.Max(0.25f, GetCargoHalfHeight());
        }

        private void DisableCargoCollision()
        {
            // The warehouse trigger won't notice colliders switched off inside it: tell it the crate left.
            WarehouseLedger.NoteCarriedAway(item);
            itemCollider = item ? item.GetComponent<Collider>() : null;
            if (itemCollider != null)
                itemColliderWasEnabled = itemCollider.enabled;

            CaptureAndDisableItemChildColliders();

            if (itemCollider != null)
                itemCollider.enabled = false;

            itemRigidbody = item ? item.GetItemRigidbody() : null;
            if (itemRigidbody != null)
            {
                itemRigidbodyWasEnabled = itemRigidbody.enabled;
                itemRigidbodyDisableColWasSet = itemRigidbody.disableCol;
                itemRigidbody.disableCol = true;
                itemRigidbody.ToggleCollider(false);
                CaptureAndDisableItemRigidbodyPhysics();
                itemRigidbody.enabled = false;
            }
        }

        private void RemoveCargoFromBoatMass()
        {
            if (removedFromBoatMass || itemRigidbody == null || !itemRigidbody.GetBody())
                return;

            var context = CrewBoatContextResolver.Resolve();
            boatMass = context?.BoatMass;
            if (boatMass == null)
                return;

            boatMass.RemoveItem(itemRigidbody);
            removedFromBoatMass = true;
        }

        private void RestoreCargoToBoatMass()
        {
            if (!removedFromBoatMass || boatMass == null || itemRigidbody == null || !item)
                return;

            ResolveOriginBoat();

            if (item.currentActualBoat == originBoat)
                boatMass.AddItem(itemRigidbody);

            removedFromBoatMass = false;
        }

        private void RestoreCargoCollision()
        {
            if (itemCollider != null)
                itemCollider.enabled = itemColliderWasEnabled;

            if (itemRigidbody != null)
            {
                SyncSuspendedItemRigidbody(item.transform.position, item.transform.rotation);
                RestoreItemRigidbodyPhysics();
                itemRigidbody.disableCol = itemRigidbodyDisableColWasSet;
                itemRigidbody.enabled = itemRigidbodyWasEnabled;
                itemRigidbody.ToggleCollider(!itemRigidbody.disableCol);
            }

            RestoreItemChildColliders();

            // Put back down in a warehouse area: count it there again.
            WarehouseLedger.NoteSetDown(item);
        }

        private void CaptureAndDisableItemChildColliders()
        {
            if (!item)
                return;

            itemChildColliders = item.GetComponentsInChildren<Collider>(true);
            itemChildColliderStates = new bool[itemChildColliders.Length];
            for (int i = 0; i < itemChildColliders.Length; i++)
            {
                if (itemChildColliders[i] == null)
                    continue;

                itemChildColliderStates[i] = itemChildColliders[i].enabled;
                itemChildColliders[i].enabled = false;
            }
        }

        private void RestoreItemChildColliders()
        {
            if (itemChildColliders == null || itemChildColliderStates == null)
                return;

            for (int i = 0; i < itemChildColliders.Length && i < itemChildColliderStates.Length; i++)
                if (itemChildColliders[i] != null)
                    itemChildColliders[i].enabled = itemChildColliderStates[i];

            itemChildColliders = null;
            itemChildColliderStates = null;
        }

        private void CaptureAndDisableItemRigidbodyPhysics()
        {
            itemBody = itemRigidbody.GetBody();
            if (itemBody != null)
            {
                itemBodyWasKinematic = itemBody.isKinematic;
                itemBodyDetectCollisionsWasEnabled = itemBody.detectCollisions;
                itemBody.isKinematic = true;
                itemBody.detectCollisions = false;
                itemBody.velocity = Vector3.zero;
                itemBody.angularVelocity = Vector3.zero;
            }

            itemRigidbodyColliders = itemRigidbody.GetComponentsInChildren<Collider>(true);
            itemRigidbodyColliderStates = new bool[itemRigidbodyColliders.Length];
            for (int i = 0; i < itemRigidbodyColliders.Length; i++)
            {
                if (itemRigidbodyColliders[i] == null)
                    continue;

                itemRigidbodyColliderStates[i] = itemRigidbodyColliders[i].enabled;
                itemRigidbodyColliders[i].enabled = false;
            }
        }

        private void RestoreItemRigidbodyPhysics()
        {
            if (itemRigidbodyColliders != null && itemRigidbodyColliderStates != null)
            {
                for (int i = 0; i < itemRigidbodyColliders.Length && i < itemRigidbodyColliderStates.Length; i++)
                    if (itemRigidbodyColliders[i] != null)
                        itemRigidbodyColliders[i].enabled = itemRigidbodyColliderStates[i];
            }

            if (itemBody != null)
            {
                itemBody.isKinematic = itemBodyWasKinematic;
                itemBody.detectCollisions = itemBodyDetectCollisionsWasEnabled;
                itemBody.velocity = Vector3.zero;
                itemBody.angularVelocity = Vector3.zero;
            }

            itemRigidbodyColliders = null;
            itemRigidbodyColliderStates = null;
            itemBody = null;
        }

        private void SyncSuspendedItemRigidbody(Vector3 position, Quaternion rotation)
        {
            if (itemBody == null)
                return;

            if (item && item.currentActualBoat && item.currentWalkCol)
            {
                Vector3 boatLocalPosition = item.currentActualBoat.InverseTransformPoint(position);
                Quaternion boatLocalRotation = Quaternion.Inverse(item.currentActualBoat.rotation) * rotation;
                itemBody.transform.position = item.currentWalkCol.TransformPoint(boatLocalPosition);
                itemBody.transform.rotation = item.currentWalkCol.rotation * boatLocalRotation;
            }
            else
            {
                itemBody.transform.position = position;
                itemBody.transform.rotation = rotation;
            }

            itemBody.velocity = Vector3.zero;
            itemBody.angularVelocity = Vector3.zero;
        }

        private void BeginReturn()
        {
            phase = Phase.Returning;
            restoringCanceledCargo = false;
            Vector3 start = portDude ? portDude.transform.position : haulEndPosition;
            Quaternion startRotation = haulEndRotation;
            if (TryFindReturnRoute(out var returnRoute))
                BeginRoute(BuildCrewReturnRouteToBoatAnchor(start, startRotation, returnRoute), carriesCargo: false);
            else
                BeginRoute(ShoreWalk.Single(start, startRotation, GetReturnWorldPosition(), GetReturnWorldRotation(), 0f, ReturnSpeed), carriesCargo: false);
        }

        private void BeginCanceledCargoReturn()
        {
            phase = Phase.Returning;
            restoringCanceledCargo = true;
            Vector3 start = item ? item.transform.position : haulEndPosition;
            Quaternion startRotation = item ? item.transform.rotation : haulEndRotation;

            if (route == null || route.Index <= 0)
                BeginRoute(ShoreWalk.Single(start, startRotation, GetReturnWorldPosition(), GetReturnWorldRotation(), 0f, ReturnSpeed), carriesCargo: true);
            else if (ShoreRoute.TryFind(GetReturnWorldPosition(), out var activeRoute, AssignedCrewman))
                BeginRoute(BuildRoute(start, startRotation, GetReturnWorldPosition(), GetReturnWorldRotation(), activeRoute, toPort: false), carriesCargo: true);
            else
                BeginRoute(ShoreWalk.Single(start, startRotation, GetReturnWorldPosition(), GetReturnWorldRotation(), 0f, ReturnSpeed), carriesCargo: true);
        }

        private void UpdateReturnFrame()
        {
            if (!UpdateRoute())
                return;

            if (restoringCanceledCargo)
            {
                ReturnCargoToOrigin();
                RestoreCargoCollision();
                RestoreCargoToBoatMass();
                SupercargoTradeService.RemoveSellStamp(item);
            }

            Done();
        }

        private void BeginRoute(ShoreWalk walk, bool carriesCargo)
        {
            CrewNavigationCoordinator.Instance.TryStopOwnerMotion(this);
            route = walk;
            route.Start();
            routeCarriesCargo = carriesCargo;
            navigatingToMooring = false;
        }

        private bool BeginNavigateToMooring()
        {
            if (activeRoute == null || AssignedCrewman == null)
                return false;

            Quaternion arrivalRotation = GetLookRotation(activeRoute.BoatAnchorWorld, activeRoute.DockWorld, haulStartRotation);
            if (!CrewNavigationCoordinator.Instance.TryRetargetRolePositioning(
                    this,
                    activeRoute.BoatAnchorLocal,
                    arrivalRotation,
                    "haul sell via " + activeRoute.Label))
                return false;

            navigatingToMooring = true;
            route = null;

            if (CrewNavigationCoordinator.Instance.TryGetOwnerWorldPose(this, out var crewPosition, out _))
                cargoCarryHeightOffset = haulStartPosition.y - crewPosition.y;
            else
                cargoCarryHeightOffset = 0f;

            return true;
        }

        private void UpdateCargoDuringMooringNavigation()
        {
            if (!item || !CrewNavigationCoordinator.Instance.TryGetOwnerWorldPose(this, out var crewPosition, out var crewRotation))
                return;

            Vector3 position = crewPosition + crewRotation * Vector3.forward * 0.75f + Vector3.up * cargoCarryHeightOffset;
            item.transform.position = position;
            item.transform.rotation = crewRotation;
            SyncSuspendedItemRigidbody(position, crewRotation);
            CrewNavigationCoordinator.Instance.HoldItemThisFrame(this, item);
        }

        private bool UpdateRoute()
        {
            if (route == null || !route.TrySample(out var position, out var rotation, out float crewDrop, out bool done))
                return true;

            if (routeCarriesCargo && item)
            {
                item.transform.position = position;
                item.transform.rotation = rotation;
                SyncSuspendedItemRigidbody(position, rotation);
                MoveDeckhandWithCargo(position - Vector3.up * crewDrop, rotation);
                CrewNavigationCoordinator.Instance.HoldItemThisFrame(this, item);
            }
            else
            {
                CrewNavigationCoordinator.Instance.TrySetPoseOverrideWorld(this, position, rotation);
            }

            return done;
        }

        private bool TryFindReturnRoute(out ShoreRoute returnRoute)
        {
            returnRoute = activeRoute;
            return returnRoute != null || ShoreRoute.TryFind(GetReturnWorldPosition(), out returnRoute, AssignedCrewman);
        }

        private ShoreWalk BuildRoute(
            Vector3 start,
            Quaternion startRotation,
            Vector3 end,
            Quaternion endRotation,
            ShoreRoute activeRoute,
            bool toPort)
        {
            Vector3 boatAnchor = originBoat
                ? originBoat.TransformPoint(activeRoute.BoatAnchorLocal)
                : activeRoute.BoatAnchorWorld;
            Vector3 dock = activeRoute.DockWorld;

            var walk = new ShoreWalk();
            if (toPort)
            {
                walk.Add(start, startRotation, boatAnchor, GetLookRotation(start, boatAnchor, startRotation), 0f, GetHaulSpeed());
                walk.Add(boatAnchor, GetLookRotation(start, dock, startRotation), dock, GetLookRotation(boatAnchor, dock, startRotation), JumpHeight, GetHaulSpeed());
                walk.AddShoreWalk(dock, GetLookRotation(dock, end, endRotation), end, endRotation, GetHaulSpeed(), GetCarryLift());
                return walk;
            }

            walk.AddShoreWalk(start, startRotation, dock, GetLookRotation(start, dock, startRotation), ReturnSpeed, GetCarryLift());
            walk.Add(dock, GetLookRotation(dock, boatAnchor, startRotation), boatAnchor, GetLookRotation(dock, boatAnchor, startRotation), JumpHeight, ReturnSpeed);
            walk.Add(boatAnchor, GetLookRotation(boatAnchor, end, endRotation), end, endRotation, 0f, ReturnSpeed);
            return walk;
        }

        private ShoreWalk BuildCrewReturnRouteToBoatAnchor(
            Vector3 start,
            Quaternion startRotation,
            ShoreRoute returnRoute)
        {
            Vector3 boatAnchor = originBoat
                ? originBoat.TransformPoint(returnRoute.BoatAnchorLocal)
                : returnRoute.BoatAnchorWorld;
            return ShoreWalk.Aboard(start, startRotation, returnRoute.DockWorld, boatAnchor, ReturnSpeed);
        }

        private ShoreWalk BuildPortRouteFromBoatAnchor(
            Vector3 start,
            Quaternion startRotation,
            Vector3 end,
            Quaternion endRotation,
            ShoreRoute route)
        {
            Vector3 dock = route.DockWorld;
            var walk = ShoreWalk.Single(start, startRotation, dock, GetLookRotation(start, dock, startRotation), JumpHeight, GetHaulSpeed());
            walk.AddShoreWalk(dock, GetLookRotation(dock, end, endRotation), end, endRotation, GetHaulSpeed(), GetCarryLift());
            return walk;
        }

        private static Quaternion GetLookRotation(Vector3 from, Vector3 to, Quaternion fallback) =>
            ShoreWalk.LookRotation(from, to, fallback);

        private void ReturnCargoToOrigin()
        {
            if (!item)
                return;

            Vector3 position = GetReturnWorldPosition();
            Quaternion rotation = GetReturnWorldRotation();
            item.transform.position = position;
            item.transform.rotation = rotation;
            SyncSuspendedItemRigidbody(position, rotation);
        }

        // True while the cargo is out of its normal state: moved off its resting spot with collision,
        // physics and boat mass suppressed. Queued and positioning requests leave the cargo untouched.
        private bool IsCarryingCargo =>
            Status == CrewTaskStatus.Working && item
            && (phase == Phase.Hauling || restoringCanceledCargo);

        // The game records item positions and physics shortly after SaveGame is called. Put carried cargo
        // back where it started, with normal physics, so the save never captures it mid-haul (which could
        // reload strangely, or strand it if the mod is removed). The haul pauses and resumes afterwards.
        public void SuspendForSave()
        {
            if (suspendedForSave || !IsCarryingCargo)
                return;

            ReturnCargoToOrigin();
            RestoreCargoCollision();
            RestoreCargoToBoatMass();
            suspendedForSave = true;
        }

        public void ResumeAfterSave()
        {
            if (!suspendedForSave)
                return;

            suspendedForSave = false;
            if (!IsCarryingCargo)
                return;

            // The next UpdateFrame puts the cargo back on its route position.
            DisableCargoCollision();
            RemoveCargoFromBoatMass();
        }

        private bool IsOriginBoatActive()
        {
            ResolveOriginBoat();

            if (!originBoat)
                return false;

            if (originTopBoat)
                return CrewBoatContextResolver.IsActiveTopBoat(originTopBoat);

            var activeWorldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
            return activeWorldBoat && activeWorldBoat == originBoat;
        }

        private void ResolveOriginBoat()
        {
            if (!originBoat && item)
                originBoat = item.currentActualBoat ? item.currentActualBoat : CrewBoatContextResolver.GetActiveWorldBoat();

            if (!originTopBoat)
            {
                if (originBoat && originBoat.parent)
                    originTopBoat = originBoat.parent;
                else
                    originTopBoat = CrewBoatContextResolver.GetActiveTopBoat();
            }
        }

        /// <summary>Ends the sale now, the cargo straight back where it was.</summary>
        internal void AbortAndUnmark()
        {
            if (concretePositioning)
            {
                CrewNavigationCoordinator.Instance.Cancel(this);
                concretePositioning = false;
            }

            if (phase != Phase.Waiting)
            {
                ReturnCargoToOrigin();
                RestoreCargoCollision();
                RestoreCargoToBoatMass();
            }
            SupercargoTradeService.RemoveSellStamp(item);
            Done(CrewTaskResult.Failed("the cargo, the trader or the boat is gone"));
        }

        private void MoveDeckhandWithCargo(Vector3 cargoPosition, Quaternion cargoRotation)
        {
            if (AssignedCrewman == null)
                return;

            Vector3 crewPosition = cargoPosition - (cargoRotation * Vector3.forward * 0.75f);
            CrewNavigationCoordinator.Instance.TrySetPoseOverrideWorld(this, crewPosition, cargoRotation);
        }

        private Vector3 GetReturnWorldPosition()
        {
            return originBoat
                ? originBoat.TransformPoint(returnLocalPosition)
                : haulStartPosition;
        }

        private Quaternion GetReturnWorldRotation()
        {
            return originBoat
                ? originBoat.rotation * returnLocalRotation
                : haulStartRotation;
        }

        /// <summary>
        /// Ends the task once the cargo is settled: as cancelled when it was cancelled, failed when the sale fell
        /// through and the cargo came back, else completed.
        /// </summary>
        private void Done(CrewTaskResult? result = null)
        {
            cleanedUp = true;
            Finish(result
                ?? (Cancelling && PendingCancel.HasValue ? PendingCancel.Value
                    : restoringCanceledCargo ? CrewTaskResult.Failed("the trader would not buy it; it is back aboard")
                    : CrewTaskResult.Completed));
        }

        protected override void OnFinished()
        {
            Dockhands.OnJobOver(this);
            // Cancelled while still waiting for a deckhand: only the sale mark to take off.
            if (!cleanedUp)
            {
                if (concretePositioning)
                {
                    CrewNavigationCoordinator.Instance.Cancel(this);
                    concretePositioning = false;
                }
                if (phase != Phase.Waiting)
                {
                    ReturnCargoToOrigin();
                    RestoreCargoCollision();
                }
                SupercargoTradeService.RemoveSellStamp(item);
            }
            RestoreCargoToBoatMass();
            phase = Phase.Waiting;
            restoringCanceledCargo = false;
            CrewNavigationCoordinator.Instance.Complete(this);
        }
    }
}
