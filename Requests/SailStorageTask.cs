using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    public enum SailStorageRequestKind
    {
        Store,
        Restore
    }

    /// <summary>
    /// Take a sail down into the locker, or bend a stowed one back on: a deckhand works at its halyard winch for up to
    /// a minute (less for the strong). The sail changes only at the end, so a cancel leaves it as it was. Claims the
    /// halyard winch. A board task (architecture step 4); replaces SailStorageRequest.
    /// </summary>
    public sealed class SailStorageTask : CrewTask
    {
        internal const int PrioritySailStorage = 50;

        private float positioningStartTime;
        private float positioningTimeTotal;
        private bool concretePositioning;
        private float workStartTime;
        private float workDuration;

        public SailStorageTask(ICommonSailActions sail)
        {
            Kind = SailStorageRequestKind.Store;
            Sail = sail;
            HalyardWinch = sail?.getHalyardWinch();
        }

        public SailStorageTask(StowedSailSaveData data)
        {
            Kind = SailStorageRequestKind.Restore;
            StowedData = data;
            HalyardWinch = SailStorageService.FindHalyardWinch(data);
        }

        public SailStorageRequestKind Kind { get; }
        public ICommonSailActions Sail { get; }
        public StowedSailSaveData StowedData { get; }
        public GPButtonRopeWinch HalyardWinch { get; private set; }
        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;

        public string SailIdentifier => Sail != null ? Sail.getDefaultIdentifier() : StowedData?.sailIdentifier;
        public string CommandName => Kind == SailStorageRequestKind.Store ? "Store Sail in Locker" : "Restore Sail from Locker";

        public override string Label => DisplayLabel;
        public override int Priority => PrioritySailStorage;
        /// <summary>The halyard, and a lateen's pitch and ease: nobody works a sail being taken down.</summary>
        public override IEnumerable<object> Claims =>
            (HalyardWinch ? new object[] { HalyardWinch } : System.Array.Empty<object>())
                .Concat(SailDimension.Of(Sail, SailDimensionKind.Pitch))
                .Concat(SailDimension.Of(Sail, SailDimensionKind.Ease));

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && VirtualCrewManager.Instance.IsDeckhandCapable(c);

        public override double EstimateCost(ICrewMember member)
        {
            var winch = HalyardWinch;
            if (winch == null && Kind == SailStorageRequestKind.Restore)
                winch = SailStorageService.FindHalyardWinch(StowedData);
            return member is Crewman c && winch
                ? CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(c, winch)
                : float.MaxValue;
        }

        public override double? Progress
        {
            get
            {
                if (Status == CrewTaskStatus.Positioning)
                    return (concretePositioning
                        ? CrewNavigationCoordinator.Instance.GetPositioningProgress(this)
                        : positioningTimeTotal <= 0f ? 0f
                            : Mathf.Clamp01(1f - (Time.time - positioningStartTime) / positioningTimeTotal) * 100f) / 100.0;
                if (Status == CrewTaskStatus.Working)
                    return workDuration <= 0f ? 1.0 : Mathf.Clamp01((Time.time - workStartTime) / workDuration);
                return null;
            }
        }

        public string DisplayLabel
        {
            get
            {
                if (Sail != null)
                    return CommandName + " - " + Sail.getSailName();
                string name = StowedData != null && !string.IsNullOrEmpty(StowedData.friendlyName)
                    ? StowedData.friendlyName
                    : StowedData != null && !string.IsNullOrEmpty(StowedData.sailName)
                        ? StowedData.sailName
                        : "Sail";
                return CommandName + " - " + name;
            }
        }

        protected override void OnBegin()
        {
            var crewman = AssignedCrewman;
            HalyardWinch = Kind == SailStorageRequestKind.Store
                ? Sail?.getHalyardWinch()
                : SailStorageService.FindHalyardWinch(StowedData);

            positioningTimeTotal = 7f - crewman.Dexterity;
            positioningStartTime = Time.time;
            concretePositioning = HalyardWinch != null
                && CrewNavigationCoordinator.Instance.TryBeginWinchPositioning(this, crewman, HalyardWinch,
                    Kind == SailStorageRequestKind.Store ? CrewNavigationCoordinator.GetHalyardLookTarget(Sail, HalyardWinch) : null);
        }

        protected override void OnTick(double dtSeconds)
        {
            if (Status == CrewTaskStatus.Positioning)
            {
                if (concretePositioning && !CrewNavigationCoordinator.Instance.IsTracking(this))
                    concretePositioning = false;
                bool arrived = concretePositioning
                    ? CrewNavigationCoordinator.Instance.IsPositioningComplete(this)
                    : Time.time >= positioningStartTime + positioningTimeTotal;
                if (!arrived)
                    return;
                if (concretePositioning)
                {
                    CrewNavigationCoordinator.Instance.Complete(this);
                    concretePositioning = false;
                }
                workDuration = Mathf.Max(5f, 60f - AssignedCrewman.Strength * 5f);
                workStartTime = Time.time;
                StartWorking();
                return;
            }

            if (Time.time < workStartTime + workDuration)
                return;
            bool changed = VirtualCrewManager.Instance.ApplySailStorage(this);
            if (changed)
                Complete();
            else
                Fail(Kind == SailStorageRequestKind.Store ? "the sail could not be stored" : "the sail could not be restored");
        }

        protected override void OnFinished()
        {
            if (concretePositioning)
            {
                CrewNavigationCoordinator.Instance.Cancel(this);
                concretePositioning = false;
            }
            CrewNavigationCoordinator.Instance.Cancel(this);
        }
    }
}
