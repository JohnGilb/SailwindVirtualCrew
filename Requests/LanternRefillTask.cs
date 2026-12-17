using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Refill one lantern: the quartermaster walks to the fuel, carries it to the lantern and loads it; fuel that
    /// isn't used goes back where it came from. Of a bundle of candles (<see cref="StoredGoods"/>) they take one. A board
    /// task (architecture step 4); replaces LanternRefillRequest.
    /// </summary>
    public sealed class LanternRefillTask : CrewTask
    {
        // Only quartermasters refill, and nothing else competes for them, so the priority only matters during
        // All Hands, where it must not take anyone from other work.
        internal const int PriorityLanternRefill = 0;
        private const float PositioningGraceSeconds = 6f;

        private readonly ShipItemLight lantern;
        // Below the eyes, so fuel off a hook isn't carried in front of the face.
        private const float MaxCarryHeight = 1.2f;
        // What they were sent for; once fetched, what they carry (one candle, if that was a bundle).
        private ShipItemLanternFuel fuel;
        private StoredGoods.Place takenFrom;
        private float positioningStartTime;
        private float positioningTimeTotal;
        private Phase phase = Phase.ToFuel;
        private bool concretePositioning;
        private bool carryingFuel;
        private CrateInventory originCrate;
        private Vector3 originLocalPosition;
        private Quaternion originLocalRotation;
        private float carryHeightOffset;

        private enum Phase
        {
            ToFuel,
            ToLantern
        }

        public LanternRefillTask(ShipItemLight lantern, ShipItemLanternFuel fuel)
        {
            this.lantern = lantern;
            this.fuel = fuel;
        }

        public ShipItemLight Lantern => lantern;
        public ShipItemLanternFuel Fuel => fuel;
        public string LanternName => lantern ? lantern.name : "lantern";
        public string FuelName => fuel ? fuel.name : "fuel";
        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;

        public override string Label => "Refill Lantern - " + LanternName;
        public override int Priority => PriorityLanternRefill;

        public override string StatusText =>
            Status == CrewTaskStatus.Positioning ? (phase == Phase.ToFuel ? "fetching fuel" : "carrying fuel") : null;

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && c.Role == ShipRole.Quartermaster;

        // The most rested quartermaster goes.
        public override double EstimateCost(ICrewMember member) =>
            member is Crewman c && c.MaxStamina > 0 ? -(double)c.CurrentStamina / c.MaxStamina : 0;

        public override bool AlreadyDone => IsDone();

        public override double? Progress
        {
            get
            {
                if (Status != CrewTaskStatus.Positioning)
                    return null;
                if (concretePositioning)
                    return CrewNavigationCoordinator.Instance.GetPositioningProgress(this) / 100.0;
                return positioningTimeTotal <= 0f ? 0.0 : Mathf.Clamp01(1f - (Time.time - positioningStartTime) / positioningTimeTotal);
            }
        }

        public bool IsDone()
        {
            return !CrewLanternService.NeedsRefill(lantern)
                || !CrewLanternService.IsServiceableLanternTarget(lantern)
                || !CrewLanternService.CanAcceptFuel(lantern, fuel);
        }

        protected override void OnBegin()
        {
            CrewLanternService.TraceRefill("Begin request crew='" + AssignedCrewman.Name + "' lantern='" + LanternName + "' fuel='" + FuelName + "'.");
            BeginPositionToFuel();
        }

        protected override void OnTick(double dtSeconds)
        {
            if (Status != CrewTaskStatus.Positioning)
                return;

            if (!IsPositioningComplete() && !IsPositioningTimedOut())
                return;

            if (phase == Phase.ToFuel)
                PickUpFuelAndGoToLantern();
            else
                RefillLantern();
        }

        protected override void OnFrame(double dtSeconds)
        {
            if (!carryingFuel || !fuel)
                return;

            if (!CrewNavigationCoordinator.Instance.TryGetOwnerWorldPose(this, out var crewPosition, out var crewRotation))
            {
                CrewLanternService.TraceRefill("Carry pose skipped: no owner world pose for fuel='" + FuelName + "' phase=" + phase + ".");
                return;
            }

            fuel.transform.position = crewPosition + crewRotation * Vector3.forward * 0.65f + Vector3.up * carryHeightOffset;
            fuel.transform.rotation = crewRotation;
        }

        protected override void OnFinished()
        {
            CrewLanternService.TraceRefill("Finished request lantern='" + LanternName + "' fuel='" + FuelName + "' phase=" + phase
                + " result=" + Result + " carryingFuel=" + carryingFuel + ".");
            // However it ended, fuel still in the crewman's hands goes back.
            if (carryingFuel)
                ReturnFuelToOrigin();
            carryingFuel = false;
            CrewNavigationCoordinator.Instance.Cancel(this);
            CrewNavigationCoordinator.Instance.Complete(this);
        }

        private void BeginPositionToFuel()
        {
            positioningTimeTotal = Mathf.Max(1f, 7f - AssignedCrewman.Dexterity);
            positioningStartTime = Time.time;
            concretePositioning = false;

            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (fuel && boat)
            {
                Vector3 localPosition = boat.InverseTransformPoint(GalleyInventory.Where(fuel));
                Quaternion localRotation = Quaternion.Inverse(boat.rotation) * fuel.transform.rotation;
                concretePositioning = CrewNavigationCoordinator.Instance.TryBeginRolePositioning(
                    this, AssignedCrewman, localPosition, localRotation, "lantern fuel source='" + fuel.name + "'");
                CrewLanternService.TraceRefill("Begin position to fuel='" + FuelName + "' concrete=" + concretePositioning + " local=" + FormatVector(localPosition) + ".");
            }
            else
            {
                CrewLanternService.TraceRefill("Begin position to fuel fallback: fuel='" + FuelName + "' boat=" + (boat ? boat.name : "<null>") + ".");
            }
        }

        private bool IsPositioningComplete()
        {
            if (concretePositioning)
                return CrewNavigationCoordinator.Instance.IsPositioningComplete(this);

            return Time.time >= positioningStartTime + positioningTimeTotal;
        }

        private bool IsPositioningTimedOut()
        {
            return Time.time >= positioningStartTime + positioningTimeTotal + PositioningGraceSeconds;
        }

        private void PickUpFuelAndGoToLantern()
        {
            if (IsDone())
            {
                CrewLanternService.TraceRefill("PickUpFuel aborted: request already done lantern='" + LanternName + "' fuel='" + FuelName + "'.");
                Finish(new CrewTaskResult(CrewTaskOutcome.Completed, "nothing left to do"));
                return;
            }

            if (!CrewLanternService.TryGetLanternServicePose(lantern, out var localPosition, out var localRotation))
            {
                CrewLanternService.TraceRefill("PickUpFuel aborted: no lantern service pose lantern='" + LanternName + "'.");
                Fail("no place to stand at the lantern");
                return;
            }

            var taken = StoredGoods.Take(fuel, out takenFrom);
            if (!taken)
            {
                Fail("could not take any " + FuelName);
                return;
            }
            fuel = taken;
            CaptureFuelOrigin();
            CrewLanternService.DetachFuelFromCrate(fuel);
            carryingFuel = true;
            CrewLanternService.TraceRefill("Picked up fuel='" + FuelName + "' originCrate=" + (originCrate ? originCrate.name : "<none>") + " lantern='" + LanternName + "'.");
            if (CrewNavigationCoordinator.Instance.TryGetOwnerWorldPose(this, out var crewPosition, out _))
                carryHeightOffset = Mathf.Min(fuel.transform.position.y - crewPosition.y, MaxCarryHeight);
            else
                carryHeightOffset = 0.6f;

            phase = Phase.ToLantern;
            positioningTimeTotal = Mathf.Max(1f, 7f - AssignedCrewman.Dexterity);
            positioningStartTime = Time.time;
            concretePositioning = CrewNavigationCoordinator.Instance.TryRetargetRolePositioning(
                this, localPosition, localRotation, "lantern refill target='" + LanternName + "'");
            CrewLanternService.TraceRefill("Retarget to lantern='" + LanternName + "' concrete=" + concretePositioning + " local=" + FormatVector(localPosition) + ".");
            if (!concretePositioning)
                Fail("could not walk to the lantern"); // the fuel goes back (OnFinished)
        }

        private void RefillLantern()
        {
            if (!CrewLanternService.NeedsRefill(lantern)
                || !CrewLanternService.IsServiceableLanternTarget(lantern)
                || !CrewLanternService.IsCompatibleFuel(lantern, fuel))
            {
                CrewLanternService.TraceRefill("Refill aborted before loading lantern='" + LanternName + "' fuel='" + FuelName
                    + "' needsRefill=" + CrewLanternService.NeedsRefill(lantern)
                    + " serviceable=" + CrewLanternService.IsServiceableLanternTarget(lantern)
                    + " compatibleFuel=" + CrewLanternService.IsCompatibleFuel(lantern, fuel) + ".");
                Finish(new CrewTaskResult(CrewTaskOutcome.Completed, "nothing left to do")); // the fuel goes back
                return;
            }

            carryingFuel = false;
            bool loaded = CrewLanternService.LoadFuel(lantern, fuel);
            CrewLanternService.TraceRefill("Refill load result lantern='" + LanternName + "' fuel='" + FuelName + "' loaded=" + loaded + ".");
            if (!loaded)
            {
                ReturnFuelToOrigin();
                Fail("the fuel would not load");
                return;
            }
            // A bottle from a hook is hung back up; a candle is used up.
            if (takenFrom != null && fuel && fuel.oilBottle)
                ReturnFuelToOrigin();
            Complete();
        }

        private void CaptureFuelOrigin()
        {
            originCrate = CrewLanternService.FindContainingCrate(fuel);
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (fuel && boat)
            {
                originLocalPosition = boat.InverseTransformPoint(fuel.transform.position);
                originLocalRotation = Quaternion.Inverse(boat.rotation) * fuel.transform.rotation;
                CrewLanternService.TraceRefill("Captured fuel origin fuel='" + FuelName + "' crate=" + (originCrate ? originCrate.name : "<none>") + " local=" + FormatVector(originLocalPosition) + ".");
            }
            else
            {
                originLocalPosition = Vector3.zero;
                originLocalRotation = Quaternion.identity;
                CrewLanternService.TraceRefill("Captured fuel origin fallback fuel='" + FuelName + "' crate=" + (originCrate ? originCrate.name : "<none>") + ".");
            }
        }

        private void ReturnFuelToOrigin()
        {
            carryingFuel = false;
            if (!fuel)
                return;

            if (originCrate)
            {
                originCrate.InsertItem(fuel);
                CrewLanternService.TraceRefill("Returned fuel='" + FuelName + "' to origin crate='" + originCrate.name + "'.");
                if (CrateInventoryUI.instance
                    && CrateInventoryUI.instance.showingUI
                    && CrateInventoryUI.instance.currentCrate == originCrate)
                    CrateInventoryUI.instance.RefreshButtons();
                return;
            }

            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (boat)
            {
                fuel.transform.position = boat.TransformPoint(originLocalPosition);
                fuel.transform.rotation = boat.rotation * originLocalRotation;
                StoredGoods.PutBack(fuel, takenFrom);
                CrewLanternService.TraceRefill("Returned fuel='" + FuelName + "' to origin local pose=" + FormatVector(originLocalPosition) + ".");
            }
            else
            {
                CrewLanternService.TraceRefill("Could not return fuel='" + FuelName + "': no active boat and no origin crate.");
            }
        }

        private static string FormatVector(Vector3 value)
        {
            return "(" + value.x.ToString("0.##") + "," + value.y.ToString("0.##") + "," + value.z.ToString("0.##") + ")";
        }
    }
}
