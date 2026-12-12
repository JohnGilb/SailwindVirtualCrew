using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Light or put out one lantern: a deckhand walks to it and works it for a few seconds. A board task
    /// (architecture step 4); replaces LanternRequest.
    /// </summary>
    public sealed class LanternTask : CrewTask
    {
        internal const int PriorityLantern = 30;
        private const float PositioningGraceSeconds = 6f;

        private readonly ShipItemLight lantern;
        private readonly bool lightState;
        private float positioningStartTime;
        private float positioningTimeTotal;
        private float workStartTime;
        private float workDuration;
        private bool concretePositioning;

        public LanternTask(ShipItemLight lantern, bool lightState)
        {
            this.lantern = lantern;
            this.lightState = lightState;
        }

        public ShipItemLight Lantern => lantern;
        public bool LightState => lightState;
        public string CommandName => lightState ? "Light Lantern" : "Extinguish Lantern";
        public string LanternName => lantern ? lantern.name : "lantern";
        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;

        public override string Label => CommandName + " - " + LanternName;
        public override int Priority => PriorityLantern;

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && VirtualCrewManager.Instance.IsDeckhandCapable(c);

        public override double EstimateCost(ICrewMember member) =>
            member is Crewman c ? CrewLanternService.EstimateDistanceToLantern(c, lantern) : double.MaxValue;

        public override bool AlreadyDone => IsDone();

        public override double? Progress
        {
            get
            {
                if (Status == CrewTaskStatus.Positioning)
                {
                    if (concretePositioning)
                        return CrewNavigationCoordinator.Instance.GetPositioningProgress(this) / 100.0;
                    return positioningTimeTotal <= 0f ? 0.0 : Mathf.Clamp01(1f - (Time.time - positioningStartTime) / positioningTimeTotal);
                }
                if (Status == CrewTaskStatus.Working)
                    return workDuration <= 0f ? 1.0 : Mathf.Clamp01((Time.time - workStartTime) / workDuration);
                return null;
            }
        }

        public bool IsDone()
        {
            return !lantern
                || !lantern.sold
                || !CrewLanternService.IsServiceableLanternTarget(lantern)
                || (lightState && lantern.health <= 0f)
                || CrewLanternService.IsLanternLit(lantern) == lightState;
        }

        protected override void OnBegin()
        {
            var crewman = AssignedCrewman;
            positioningTimeTotal = Mathf.Max(1f, 7f - crewman.Dexterity);
            positioningStartTime = Time.time;
            concretePositioning = false;
            if (CrewLanternService.TryGetLanternServicePose(lantern, out var localPosition, out var localRotation))
            {
                concretePositioning = CrewNavigationCoordinator.Instance.TryBeginRolePositioning(
                    this, crewman, localPosition, localRotation, CommandName.ToLowerInvariant());
            }
        }

        protected override void OnTick(double dtSeconds)
        {
            if (Status == CrewTaskStatus.Positioning)
            {
                bool arrived = concretePositioning
                    ? CrewNavigationCoordinator.Instance.IsPositioningComplete(this)
                    : Time.time >= positioningStartTime + positioningTimeTotal;
                bool timedOut = Time.time >= positioningStartTime + positioningTimeTotal + PositioningGraceSeconds;
                if (!arrived && !timedOut)
                    return;

                if (IsDone())
                {
                    Complete();
                    return;
                }
                StartWorking();
                workStartTime = Time.time;
                workDuration = Mathf.Max(1f, 4f - AssignedCrewman.Dexterity * 0.35f);
                return;
            }

            if (Time.time < workStartTime + workDuration)
                return;

            // Re-check: the lantern may have been picked up, stowed in a crate, etc. while the crewman worked.
            if (!IsDone())
                CrewLanternService.SetLight(lantern, lightState);
            Complete();
        }

        protected override void OnFinished()
        {
            CrewNavigationCoordinator.Instance.Cancel(this);
            CrewNavigationCoordinator.Instance.Complete(this);
        }
    }
}
