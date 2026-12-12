using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The steward draws a cup from a water barrel and brings it to the thirsty player. A board task (architecture
    /// step 4); replaces StewardWaterRequest.
    /// </summary>
    public sealed class StewardWaterTask : CrewTask
    {
        internal const int StewardPriority = 0;
        private const float PositioningGraceSeconds = 6f;
        private const float WaterLiquidIndex = 1f;

        private readonly ShipItemBottle barrel;
        private float positioningStartTime;
        private float positioningTimeTotal;
        private Phase phase = Phase.ToSource;
        private bool carryingWater;

        private enum Phase
        {
            ToSource,
            ToPlayer
        }


        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;
        public override int Priority => StewardPriority;
        public override bool CanBeDoneBy(ICrewMember member) => member is Crewman c && c.Role == ShipRole.Steward;
        // The most rested steward goes.
        public override double EstimateCost(ICrewMember member) =>
            member is Crewman c && c.MaxStamina > 0 ? -(double)c.CurrentStamina / c.MaxStamina : 0;
        public override string StatusText => Status != CrewTaskStatus.Positioning ? null : phase == Phase.ToSource ? "fetching" : "bringing it";
        public override double? Progress => Status == CrewTaskStatus.Positioning ? GetPositioningProgress() / 100.0 : (double?)null;
        public override string Label => "Bring water (" + SourceName + ")";
        public string SourceName => barrel ? barrel.name : "water barrel";

        public StewardWaterTask(ShipItemBottle barrel)
        {
            this.barrel = barrel;
        }

        protected override void OnBegin()
        {
            var crewman = AssignedCrewman;
            positioningTimeTotal = Mathf.Max(1f, 7f - crewman.Dexterity);
            positioningStartTime = Time.time;

            if (barrel && CrewBoatContextResolver.TryResolveBoatTransforms(out _, out var worldBoat))
            {
                Vector3 localPosition = worldBoat.InverseTransformPoint(barrel.transform.position);
                Quaternion localRotation = Quaternion.Inverse(worldBoat.rotation) * barrel.transform.rotation;
                CrewNavigationCoordinator.Instance.TryBeginRolePositioning(
                    this, crewman, localPosition, localRotation, "steward water source='" + barrel.name + "'");
            }
        }

        protected override void OnTick(double dtSeconds)
        {
            if (Status != CrewTaskStatus.Positioning)
                return;

            if (!IsPositioningComplete() && !IsPositioningTimedOut())
                return;

            if (phase == Phase.ToSource)
                TakeWaterAndGoToPlayer();
            else
                FeedPlayer();
        }

        private float GetPositioningProgress()
        {
            if (CrewNavigationCoordinator.Instance.IsPositioningComplete(this))
                return 0f;

            return positioningTimeTotal <= 0f
                ? 0f
                : Mathf.Clamp01(1f - (Time.time - positioningStartTime) / positioningTimeTotal) * 100f;
        }

        private bool IsPositioningComplete()
        {
            return CrewNavigationCoordinator.Instance.IsPositioningComplete(this)
                || Time.time >= positioningStartTime + positioningTimeTotal;
        }

        private bool IsPositioningTimedOut()
        {
            return Time.time >= positioningStartTime + positioningTimeTotal + PositioningGraceSeconds;
        }

        private void TakeWaterAndGoToPlayer()
        {
            if (!barrel || barrel.health < 1f || Mathf.RoundToInt(barrel.amount) != Mathf.RoundToInt(WaterLiquidIndex))
            {
                Fail("no water left in " + SourceName);
                return;
            }

            barrel.health -= 1f;
            carryingWater = true;
            if (barrel.health <= 0f)
                barrel.EmptyBottle();
            else
                barrel.UpdateLookText();
            if (barrel.itemRigidbodyC != null)
                barrel.itemRigidbodyC.UpdateMass();

            phase = Phase.ToPlayer;
            positioningStartTime = Time.time;
            CrewNavigationCoordinator.Instance.HoldTemporaryItem(AssignedCrewman, this, CrewTemporaryItems.FindCupPrefab(), "cup");
            if (!StewardRequestNavigation.TryRetargetNearPlayer(this, "steward water player"))
                Fail("could not reach the player"); // the water goes back (OnFinished)
        }

        private void FeedPlayer()
        {
            PlayerNeeds.water += Liquids.GetLiquidHydration(WaterLiquidIndex);
            if (PlayerNeeds.instance != null)
                PlayerNeeds.instance.eatCooldown = 0.5f;
            PlayerNeedsUI.instance?.ShowFeedback();
            Refs.playerMouthCol?.PlayDrinkSound();
            carryingWater = false;
            Complete();
        }

        protected override void OnFinished()
        {
            // Not drunk (cancelled, or the player was out of reach): the cup goes back in the barrel.
            if (carryingWater && barrel)
            {
                if (barrel.health <= 0f)
                    barrel.amount = WaterLiquidIndex;
                barrel.health = Mathf.Min(barrel.GetCapacity(), barrel.health + 1f);
                barrel.UpdateLookText();
                if (barrel.itemRigidbodyC != null)
                    barrel.itemRigidbodyC.UpdateMass();
            }

            CrewNavigationCoordinator.Instance.ReleaseTemporaryItem(AssignedCrewman, this);
            carryingWater = false;
            CrewNavigationCoordinator.Instance.Complete(this);
        }
    }
}
