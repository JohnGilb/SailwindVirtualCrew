using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Bail the bilge until it is nearly empty: at the ship's bilge pump when it has a free one, cranking it the way
    /// a player does, else scooping and dumping with a bucket or a mug where the deckhand stands.
    /// A board task (architecture step 4): the board assigns it, ticks it and releases the crewman.
    /// </summary>
    public sealed class BailTask : CrewTask
    {
        internal const int PriorityBail = 70;
        /// <summary>Bailing by hand stops at 5% water: a scoop can't take up the last of it.</summary>
        internal const float DoneThreshold = Core.MaintenanceRules.BailDoneLevel;

        /// <summary>Where this bail stops: a pump draws the bilge dry, a bucket or mug stops at <see cref="DoneThreshold"/>.</summary>
        public float DoneLevel => UsesPump ? 0f : DoneThreshold;
        /// <summary>
        /// How hard a deckhand cranks the pump per point of Strength, in the pump's own input units (a player's
        /// mouse crank is capped at 50); the same scale as a winch's MaxPower.
        /// </summary>
        private const float PumpInputPerStrength = 5f;

        private readonly BoatDamage boatDamage;
        private float phaseStart;
        private float phaseDuration;
        private bool inPickupPhase;
        private bool concretePositioning;
        private float positioningStart;
        private float positioningTimeTotal;
        private float nearlyDryFor;
        // Set the frame the pump is done: water coming in may have raised the level again by the next tick.
        private bool pumpedDry;

        /// <summary>The bilge pump this deckhand works, or null when bailing with a bucket or a mug.</summary>
        public BilgePump Pump { get; }
        public float UnitsPerScoop { get; }
        public bool UsesPump => Pump != null;
        public string ToolName => UsesPump ? "pump" : UnitsPerScoop >= 10f ? "bucket" : "mug";

        public BailTask(BoatDamage damage, float unitsPerScoop)
        {
            boatDamage = damage;
            UnitsPerScoop = unitsPerScoop;
        }

        public BailTask(BoatDamage damage, BilgePump pump)
        {
            boatDamage = damage;
            Pump = pump;
        }

        public override string Label => "Bail (" + ToolName + ")";
        public override int Priority => PriorityBail;
        /// <summary>Water in the bilge is an emergency: a deckhand is taken off lower work for it.</summary>
        public override bool PreemptsAtAnyPriority => true;
        public override IEnumerable<object> Claims => UsesPump ? new object[] { Pump } : System.Array.Empty<object>();
        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;
        public bool IsPickingUp => !UsesPump && inPickupPhase && Status == CrewTaskStatus.Working;

        public override string StatusText =>
            Status != CrewTaskStatus.Working ? null
            : UsesPump ? "pumping"
            : inPickupPhase ? "scooping" : "dumping";

        public override double? Progress =>
            Status == CrewTaskStatus.Positioning && UsesPump
                ? (concretePositioning
                    ? CrewNavigationCoordinator.Instance.GetPositioningProgress(this) / 100.0
                    : Mathf.Clamp01((Time.time - positioningStart) / Mathf.Max(0.01f, positioningTimeTotal)))
            : Status != CrewTaskStatus.Working || UsesPump ? (double?)null
            : phaseDuration <= 0f ? 1.0
            : Mathf.Clamp01((Time.time - phaseStart) / phaseDuration);

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && VirtualCrewManager.Instance.IsDeckhandCapable(c);

        // A bucket has no fixed place, so distance doesn't discriminate; the pump does.
        public override double EstimateCost(ICrewMember member) =>
            UsesPump && member is Crewman c
                ? CrewNavigationCoordinator.Instance.EstimateDistanceToControl(c, Pump)
                : 0;

        /// <summary>
        /// The bilge pumps aboard the boat <paramref name="damage"/> belongs to that a crewman can work: live (on a
        /// boat part that is built) and draining that boat.
        /// </summary>
        internal static List<BilgePump> UsablePumps(BoatDamage damage)
        {
            var pumps = new List<BilgePump>();
            if (damage == null)
                return pumps;
            foreach (var pump in damage.GetComponentsInChildren<BilgePump>(false))
                if (pump && pump.damage == damage && CrewStationScanner.RejectReason(pump) == null)
                    pumps.Add(pump);
            return pumps;
        }

        protected override void OnBegin()
        {
            if (UsesPump)
            {
                nearlyDryFor = 0f;
                pumpedDry = false;
                StartPositioning();
                positioningStart = Time.time;
                positioningTimeTotal = Mathf.Max(1f, 7f - AssignedCrewman.Dexterity);
                concretePositioning = CrewNavigationCoordinator.Instance.TryBeginControlPositioning(this, AssignedCrewman, Pump);
                return;
            }

            StartWorking();
            StartPickup();
        }

        protected override void OnTick(double dtSeconds)
        {
            if (boatDamage == null || pumpedDry || boatDamage.waterLevel <= DoneLevel)
            {
                Complete();
                return;
            }

            if (UsesPump)
            {
                if (!Pump || !Pump.gameObject.activeInHierarchy)
                {
                    Fail("the bilge pump is gone");
                    return;
                }
                if (Status == CrewTaskStatus.Positioning)
                {
                    if (concretePositioning && !CrewNavigationCoordinator.Instance.IsTracking(this))
                        concretePositioning = false;
                    bool arrived = concretePositioning
                        ? CrewNavigationCoordinator.Instance.IsPositioningComplete(this)
                        : Time.time >= positioningStart + positioningTimeTotal;
                    if (!arrived)
                        return;
                    if (concretePositioning)
                    {
                        CrewNavigationCoordinator.Instance.Complete(this);
                        concretePositioning = false;
                    }
                    StartWorking();
                }
                return; // the pumping itself runs every frame
            }

            if (Status != CrewTaskStatus.Working)
                return;

            if (Time.time < phaseStart + phaseDuration)
                return;

            if (inPickupPhase)
            {
                float removal = boatDamage.waterUnitsCapacity > 0f
                    ? UnitsPerScoop / boatDamage.waterUnitsCapacity
                    : 0f;
                boatDamage.waterLevel = Mathf.Max(0f, boatDamage.waterLevel - removal);
                if (boatDamage.waterLevel <= DoneThreshold)
                    Complete();
                else
                    StartThrow();
            }
            else
            {
                StartPickup();
            }
        }

        // Cranks the pump as the game does for a player (BilgePump.Update): the water drains at input × drainRate, the
        // handle turns and the pump is heard. The game's own Update fades the sound back out once the crank stops.
        protected override void OnFrame(double dtSeconds)
        {
            if (!UsesPump || pumpedDry || Status != CrewTaskStatus.Working || !Pump || boatDamage == null || boatDamage.sunk)
                return;

            float dt = (float)dtSeconds;
            float input = Mathf.Clamp(AssignedCrewman.Strength * PumpInputPerStrength, PumpInputPerStrength, 50f);
            boatDamage.waterLevel = Mathf.Max(0f, boatDamage.waterLevel - dt * input * Pump.drainRate);
            pumpedDry = Core.MaintenanceRules.PumpDone(boatDamage.waterLevel, dt, ref nearlyDryFor);

            float turn = input * dt * 1.4f * Pump.rotationSpeed * (boatDamage.waterLevel > 0f ? 0.75f : 2.25f);
            Pump.transform.Rotate(Vector3.forward, turn, Space.Self);

            var audio = Pump.GetComponent<AudioSource>();
            if (audio && boatDamage.waterLevel > 0f)
                audio.volume += dt * 3f;
        }

        protected override void OnFinished()
        {
            if (UsesPump)
            {
                CrewNavigationCoordinator.Instance.Cancel(this);
                concretePositioning = false;
            }
        }

        private void StartPickup()
        {
            inPickupPhase = true;
            phaseStart = Time.time;
            phaseDuration = Mathf.Max(1f, 8f - AssignedCrewman.Dexterity);
        }

        private void StartThrow()
        {
            inPickupPhase = false;
            phaseStart = Time.time;
            phaseDuration = Mathf.Max(1f, 6f - AssignedCrewman.Dexterity);
        }
    }
}
