using System;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The ship's navigator takes one reading with an instrument (a copy of the ship's own is held while they work)
    /// and reports a result. A reading that must be taken in its time window and misses it is dropped with a
    /// message. While the Captain sleeps a reading is instant: sleep runs up to 9 times as many game hours per second
    /// (moored), so a few timed readings in a row would outlast the noon window.
    /// A board task (architecture step 4); replaces NavigateRequest.
    /// </summary>
    public sealed class NavigateTask : CrewTask
    {
        private float startTime;
        private float duration;

        public NavigateTask(NavigationMethod method, Action<NavigationResult> onComplete, bool requireTimeWindow = true)
        {
            Method = method;
            RequireTimeWindow = requireTimeWindow;
            OnComplete = onComplete;
        }

        public NavigationMethod Method { get; }
        public bool RequireTimeWindow { get; }
        public bool CanEstimateLatitude => NavigationRules.MeasuresLatitude(Method);
        public bool CanEstimateLongitude => NavigationRules.MeasuresLongitude(Method);
        public Action<NavigationResult> OnComplete { get; }
        public Crewman Navigator => Assigned.Count > 0 ? Assigned[0] as Crewman : null;
        public float DurationTotal => duration;

        public override string Label => NavigationRules.MeasuresSpeed(Method)
            ? "Heaving the " + VirtualCrewManager.GetNavigationToolLabel(Method)
            : "Plotting Vessel (" + VirtualCrewManager.GetNavigationToolLabel(Method) + ")";

        /// <summary>A reading has its time window: it takes the navigator off chart work rather than wait for it.</summary>
        public override bool PreemptsAtAnyPriority => true;

        // The ship's navigator, whoever holds the post.
        public override bool CanBeDoneBy(ICrewMember member) => ReferenceEquals(member, VirtualCrewManager.Instance.Navigator);

        public override double? Progress =>
            Status == CrewTaskStatus.Working ? (duration <= 0f ? 1.0 : Mathf.Clamp01((Time.time - startTime) / duration)) : (double?)null;

        // A reading tied to its time window is dropped when the navigator is free to take it and the window is gone.
        protected override void OnWaiting(double dtSeconds)
        {
            var mgr = VirtualCrewManager.Instance;
            var navigator = mgr.Navigator;
            if (navigator == null || navigator.IsOccupied || !RequireTimeWindow || mgr.IsNavigationMethodInTimeWindow(Method))
                return;
            mgr.AddNavigationMessage(VirtualCrewManager.GetNavigationToolLabel(Method) + " missed its time window.");
            CrewRuntime.Publish(new NavigationReading { CrewId = navigator.Id, Method = Method.ToString(), Failed = true, Reason = "time", Hours = CrewReactions.GameHoursNow });
            Fail("missed its time window");
        }

        protected override void OnBegin()
        {
            var navigator = Navigator;
            duration = 10f - navigator.Dexterity;
            startTime = Time.time;
            StartWorking();

            // Done before the board looks at the next pair, so every reading waiting is taken in the same pass.
            if (GameState.sleeping)
            {
                TakeReading();
                return;
            }

            // Take the reading with a copy of the ship's own instrument; it goes when the task does.
            var tool = LocatorUtils.FindItemOnCurrentVessel(VirtualCrewManager.GetNavigationToolItemName(Method));
            CrewNavigationCoordinator.Instance.HoldTemporaryItem(
                navigator, this, CrewTemporaryItems.PrefabFor(tool), VirtualCrewManager.GetNavigationToolItemName(Method));
        }

        protected override void OnTick(double dtSeconds)
        {
            // One under way when the Captain falls asleep is finished at once too.
            if (Status == CrewTaskStatus.Working && (GameState.sleeping || Time.time >= startTime + duration))
                TakeReading();
        }

        private void TakeReading()
        {
            Complete();
            VirtualCrewManager.Instance.ReportNavigationReading(this);
        }

        protected override void OnFinished()
        {
            CrewNavigationCoordinator.Instance.ReleaseTemporaryItem(Navigator, this);
        }
    }
}
