using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Caulk the hull: the quartermaster takes a handful of oakum and works it into the seams, roaming the lowest
    /// deck and stopping here and there. Every <see cref="MaintenanceRules.CaulkStepSeconds"/> 1% of a full oakum
    /// moves from the oakum aboard into the hull (BoatDamage.oakum), as the player's own use of oakum does, until the
    /// hull is caulked or the oakum is used up. The oakum item stays where it is; the crewman holds a copy.
    /// A board task (architecture step 4).
    /// </summary>
    public sealed class CaulkHullTask : CrewTask
    {
        // Like the lantern refill: only quartermasters caulk, and it must not take anyone from other work in All Hands.
        internal const int PriorityCaulk = 0;
        private const float MinPauseSeconds = 3f;
        private const float MaxPauseSeconds = 10f;
        /// <summary>A walk that hasn't arrived by now is given up for a new spot.</summary>
        private const float WalkTimeoutSeconds = 30f;

        private readonly BoatDamage damage;
        private readonly ShipItemOakum oakum;
        private float nextStepTime;
        private float walkStartTime;
        private float pauseUntil;
        private bool walking;

        public CaulkHullTask(BoatDamage damage, ShipItemOakum oakum)
        {
            this.damage = damage;
            this.oakum = oakum;
        }

        public BoatDamage Damage => damage;
        public ShipItemOakum Oakum => oakum;
        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;
        /// <summary>Oakum units this task has put into the hull.</summary>
        public float UnitsApplied { get; private set; }

        public override string Label => "Caulk Hull";
        public override int Priority => PriorityCaulk;
        public override IEnumerable<object> Claims => oakum ? new object[] { oakum } : System.Array.Empty<object>();

        public override string StatusText =>
            Status != CrewTaskStatus.Working ? null : walking ? "looking for seams" : "caulking";

        public override double? Progress =>
            Status == CrewTaskStatus.Working
                ? Mathf.Clamp01(1f - (nextStepTime - Time.time) / MaintenanceRules.CaulkStepSeconds)
                : (double?)null;

        public override bool AlreadyDone => IsDone();

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && c.Role == ShipRole.Quartermaster;

        // The most rested quartermaster goes.
        public override double EstimateCost(ICrewMember member) =>
            member is Crewman c && c.MaxStamina > 0 ? -(double)c.CurrentStamina / c.MaxStamina : 0;

        /// <summary>The hull takes no more oakum, or this oakum is gone, empty or off the boat.</summary>
        public bool IsDone() =>
            !damage
            || MaintenanceRules.OakumNeeded(damage.hullDamage, damage.oakum, damage.waterUnitsCapacity) <= MaintenanceRules.CaulkMinUnits
            || !IsUsable(oakum);

        /// <summary>Oakum the quartermaster can use: bought, with some left, aboard the crew's boat, not a crew prop.</summary>
        public static bool IsUsable(ShipItemOakum item) =>
            item
            && item.sold
            && item.amount > MaintenanceRules.CaulkMinUnits
            && !CrewTemporaryItems.IsTemporary(item)
            && CrewLanternService.IsOnCurrentBoat(item);

        protected override void OnBegin()
        {
            StartWorking();
            nextStepTime = Time.time + MaintenanceRules.CaulkStepSeconds;
            WalkToNextSpot();
            // Carried round the hold while working; it goes when the task does.
            CrewNavigationCoordinator.Instance.HoldTemporaryItem(AssignedCrewman, this,
                CrewTemporaryItems.PrefabFor(oakum) ?? CrewTemporaryItems.FindOakumPrefab(), "oakum");
        }

        protected override void OnTick(double dtSeconds)
        {
            if (Status != CrewTaskStatus.Working)
                return;

            if (IsDone())
            {
                Complete();
                return;
            }

            if (Time.time >= nextStepTime)
            {
                // From the last step's time, not the tick's: the board ticks once a second, and restarting the clock
                // at each tick stretched 5 s steps to 6.
                nextStepTime = Mathf.Max(nextStepTime + MaintenanceRules.CaulkStepSeconds, Time.time);
                ApplyStep();
                if (IsDone())
                {
                    Complete();
                    return;
                }
            }

            var navigation = CrewNavigationCoordinator.Instance;
            if (walking)
            {
                if (navigation.IsPositioningComplete(this))
                {
                    walking = false;
                    pauseUntil = Time.time + Random.Range(MinPauseSeconds, MaxPauseSeconds);
                }
                else if (Time.time >= walkStartTime + WalkTimeoutSeconds)
                {
                    WalkToNextSpot();
                }
            }
            else if (Time.time >= pauseUntil)
            {
                WalkToNextSpot();
            }
        }

        protected override void OnFinished()
        {
            CrewDebugLog.Debug("Caulk", "Caulking finished: result=" + Result + " applied=" + UnitsApplied.ToString("0.##")
                + " hullDamage=" + (damage ? damage.hullDamage.ToString("0.###") : "-")
                + " oakum=" + (damage ? damage.oakum.ToString("0.##") : "-")
                + " itemLeft=" + (oakum ? oakum.amount.ToString("0.##") : "-") + ".");
            // Stops the walk and puts the oakum copy away, however the task ended.
            CrewNavigationCoordinator.Instance.Cancel(this);
        }

        private void WalkToNextSpot()
        {
            walkStartTime = Time.time;
            walking = CrewNavigationCoordinator.Instance.TryBeginRandomDeckMovement(this, AssignedCrewman, "caulk hull", lowestDeck: true);
            if (!walking)
                pauseUntil = Time.time + Random.Range(MinPauseSeconds, MaxPauseSeconds); // nowhere to go: keep working here
        }

        private void ApplyStep()
        {
            float units = MaintenanceRules.OakumStepUnits(damage.hullDamage, damage.oakum, damage.waterUnitsCapacity,
                oakum.amount, oakum.maxAmount);
            if (units <= 0f)
                return;

            oakum.amount -= units;
            damage.oakum += units;
            UnitsApplied += units;
            oakum.UpdateLookText();
        }
    }
}
