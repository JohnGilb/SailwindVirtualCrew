using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Api;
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
    public sealed class CaulkHullTask : StationTask
    {
        // Like the lantern refill: only quartermasters caulk, and it must not take anyone from other work in All Hands.
        internal const int PriorityCaulk = 0;
        private const float MinPauseSeconds = 3f;
        private const float MaxPauseSeconds = 10f;

        private readonly BoatDamage damage;
        private readonly ShipItemOakum oakum;
        private double untilStep = MaintenanceRules.CaulkStepSeconds;

        // Roams the hold: a stop to caulk, then on to the next spot, until OnWorking finds the job done. Built on the
        // Crew API's StationTask (docs/CrewApi.md, step C) as the proof that a real task fits it.
        public CaulkHullTask(BoatDamage damage, ShipItemOakum oakum) : base(CrewStationRef.RandomDeckSpot(lowestDeck: true))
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

        // Progress toward the next oakum step, as before the move to StationTask.
        public override double? Progress =>
            Status == CrewTaskStatus.Working
                ? Mathf.Clamp01(1f - (float)untilStep / MaintenanceRules.CaulkStepSeconds)
                : (double?)null;

        public override bool AlreadyDone => IsDone();

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && c.Role == ShipRole.Quartermaster;

        // The most rested quartermaster goes.
        public override double EstimateCost(ICrewMember member) =>
            member is Crewman c && c.MaxStamina > 0 ? -(double)c.CurrentStamina / c.MaxStamina : 0;

        public override double EstimateCost(ICrewMember member, int slot) => EstimateCost(member);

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

        protected override IEnumerable<WorkStage> Stages
        {
            get
            {
                while (true)
                {
                    yield return WorkStage.Work("caulking", Random.Range(MinPauseSeconds, MaxPauseSeconds), CrewPose.Stand);
                    yield return WorkStage.Walk("looking for seams", CrewStationRef.RandomDeckSpot(lowestDeck: true));
                }
            }
        }

        protected override void OnBegin()
        {
            base.OnBegin();
            // Carried round the hold while working; it goes when the task does.
            HoldItem(CrewTemporaryItems.PrefabFor(oakum) ?? CrewTemporaryItems.FindOakumPrefab());
        }

        // Every CaulkStepSeconds of work (walking between seams included), 1% of a full oakum goes into the hull.
        protected override void OnWorking(GameSeconds dt)
        {
            if (IsDone())
            {
                Complete();
                return;
            }

            untilStep -= dt.Value;
            if (untilStep > 0)
                return;
            // Carried over, not restarted: the board ticks once a second, and restarting stretched 5 s steps to 6.
            untilStep = System.Math.Max(0, untilStep + MaintenanceRules.CaulkStepSeconds);
            ApplyStep();
            if (IsDone())
                Complete();
        }

        protected override void OnFinished()
        {
            CrewDebugLog.Debug("Caulk", "Caulking finished: result=" + Result + " applied=" + UnitsApplied.ToString("0.##")
                + " hullDamage=" + (damage ? damage.hullDamage.ToString("0.###") : "-")
                + " oakum=" + (damage ? damage.oakum.ToString("0.##") : "-")
                + " itemLeft=" + (oakum ? oakum.amount.ToString("0.##") : "-") + ".");
            // Stops the walk and puts the oakum copy away, however the task ended.
            base.OnFinished();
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
