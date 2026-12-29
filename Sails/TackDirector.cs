using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A tack with Pre-Tack, In Irons and Post-Tack standing orders (docs/TackStandingOrders.md): the sails are set for it
    /// before the pilot puts the helm over, backed if she sticks head to wind, and set again once she is through. While it lasts (<see cref="Active"/>) the other
    /// automatic sail work stands aside, except the heel and water orders. The phases are <see cref="TackSequence"/>'s;
    /// this gives the orders, and the autopilot holds or releases the helm by <see cref="HoldsHelm"/>.
    /// </summary>
    internal sealed class TackDirector
    {
        private readonly VirtualCrewManager mgr;
        private readonly TackSequence sequence = new TackSequence();
        // Work the helm waits for, and the part of it given for this tack (withdrawn with it).
        private readonly List<CrewTask> awaited = new List<CrewTask>();
        private readonly List<CrewTask> preTack = new List<CrewTask>();
        // Work given for the In Irons orders: sails still to be backed are no use once she is out of irons.
        private readonly List<CrewTask> backing = new List<CrewTask>();
        // What heel and water orders set during the tack, by sail: nothing later in the sequence touches those settings.
        private readonly Dictionary<string, StandingOrderTargets> emergency = new Dictionary<string, StandingOrderTargets>();

        internal TackDirector(VirtualCrewManager manager)
        {
            mgr = manager;
        }

        internal bool Active => sequence.Active;
        internal TackPhase Phase => sequence.Phase;
        /// <summary>The side of the wind she is bound for: +1 starboard, -1 port, 0 when not tacking.</summary>
        internal int NewSide => sequence.NewSide;
        /// <summary>The pilot holds the present course until the sails are ready.</summary>
        internal bool HoldsHelm => sequence.Phase == TackPhase.Preparing && sequence.HelmWaits;
        /// <summary>The sails are being got ready on the way to the spot where she tacks (docking).</summary>
        internal bool PreparingAhead => sequence.Phase == TackPhase.Preparing && !sequence.HelmWaits;
        /// <summary>She stuck head to wind, and the crew are backing her out of it.</summary>
        internal bool InIrons => sequence.Phase == TackPhase.InIrons;

        // How long the Pre-Tack work took the last time, on this vessel: when to start it for a tack at a set spot.
        private const float FirstGuessSeconds = 20f, LeastLeadSeconds = 5f, MostLeadSeconds = 45f, SpareSeconds = 3f;
        private float preparedIn = FirstGuessSeconds, beganAt;
        private string preparedOn;
        private bool measured;

        /// <summary>How long before a tack at a set spot its Pre-Tack orders should be given.</summary>
        internal float LeadSeconds =>
            Mathf.Clamp((preparedOn == mgr.CurrentVesselKey ? preparedIn : FirstGuessSeconds) + SpareSeconds, LeastLeadSeconds, MostLeadSeconds);

        /// <summary>The Captain gave a new helm order.</summary>
        internal void OnHelmOrder() => sequence.AllowRetry();

        /// <summary>
        /// The pilot is about to tack onto <paramref name="newSide"/>. False when she tacks without ceremony: no orders
        /// saved for it, standing orders off, no First Officer about, or too soon after a failed tack.
        /// </summary>
        internal bool TryBegin(int newSide) => TryBegin(newSide, helmWaits: true);

        /// <summary>
        /// Docking, she tacks at a set spot on the route, coming up: the sails are got ready on the way there, and
        /// <see cref="HelmOver"/> follows when she reaches it, ready or not. The route's tacks are meant, so one that
        /// failed lately doesn't hold this one up.
        /// </summary>
        internal bool PrepareAhead(int newSide)
        {
            sequence.AllowRetry();
            return TryBegin(newSide, helmWaits: false);
        }

        /// <summary>The helm goes over at once, with no time to prepare: the orders are carried out as she turns.</summary>
        internal bool BeginAtOnce(int newSide)
        {
            if (!TryBegin(newSide, helmWaits: false))
                return false;
            HelmOver();
            return true;
        }

        /// <summary>She has reached the spot.</summary>
        internal void HelmOver()
        {
            if (!PreparingAhead)
                return;
            sequence.HelmOver(Time.time);
            NoteHelmOver();
        }

        private bool TryBegin(int newSide, bool helmWaits)
        {
            if (!sequence.CanBegin(Time.time) || !Served() || GameState.currentlyLoading || GameState.justStarted
                || (DockingOrder.Current?.SailsStruck ?? false))
                return false;
            var pre = TackSequence.PreTack(-newSide);
            if (!mgr.HasStandingOrders(pre) && !mgr.HasStandingOrders(TackSequence.PostTack(newSide))
                && !(helmWaits && mgr.HasStandingOrders(TackSequence.Irons(-newSide))))
                return false;

            Clear();
            sequence.Begin(newSide, Time.time, helmWaits);
            beganAt = Time.time;
            measured = false;
            Note("preparing, from " + Side(-newSide) + " to " + Side(newSide));
            mgr.CancelAutomaticTrimWork();
            mgr.IssueTackOrders(pre, preTack, awaited);
            if (awaited.Count > 0)
                RoleWatch.OnReadyAbout();
            else
                Step(null);
            return true;
        }

        /// <summary>Every frame.</summary>
        internal void Frame()
        {
            if (!Active)
                return;
            if (!Served())
                Abandon("standing orders are off or stood down, or there is no First Officer");
            else if (!(Autopilot.Instance?.autopilotEngaged ?? false))
                Withdraw("the pilot let go of the helm");
            else if (PreparingAhead && DockingOrder.Current?.Now != DockingOrder.Stage.Sailing && PutToSeaOrder.Current?.Now != PutToSeaOrder.Stage.Sailing)
                Withdraw("no longer sailing a planned route");
            else if (InIrons && OnPlannedRoute())
                Withdraw("no room to go astern on a planned route");
            else
                Step(Wind());
        }

        // Docking or putting to sea: there may be land close astern, so she isn't backed out of irons.
        private static bool OnPlannedRoute() =>
            Autopilot.Instance?.DockingSteers == true
            || DockingOrder.Current?.Now == DockingOrder.Stage.Sailing || PutToSeaOrder.Current?.Now == PutToSeaOrder.Stage.Sailing;

        private void Step(float? angle)
        {
            int newSide = NewSide;
            bool ready = awaited.All(t => t.Status == CrewTaskStatus.Finished);
            if (ready && !measured)
            {
                measured = true;
                preparedIn = Time.time - beganAt;
                preparedOn = mgr.CurrentVesselKey;
            }
            var irons = TackSequence.Irons(-newSide);
            bool canBack = Phase != TackPhase.Preparing && sequence.HelmWaits && !OnPlannedRoute() && mgr.HasStandingOrders(irons);
            float speed = Autopilot.Instance?.ForwardSpeed ?? float.MaxValue;
            switch (sequence.Tick(Time.time, angle, ready, Autopilot.DestinationMinWindAngleDegrees, speed, canBack))
            {
                case TackStep.InIrons:
                    Note("in irons at " + Degrees(angle) + ", " + speed.ToString("0.0", CultureInfo.InvariantCulture) + " m/s: backing the sails");
                    mgr.IssueTackOrders(irons, backing, null);
                    RoleWatch.OnBackSails();
                    break;
                case TackStep.HelmOver:
                    NoteHelmOver();
                    break;
                case TackStep.ThroughTheWind:
                    Note("through the wind at " + Degrees(angle));
                    CancelWork(backing);
                    mgr.IssueTackOrders(TackSequence.PostTack(newSide), null, null);
                    break;
                case TackStep.Completed:
                    Finish("completed at " + Degrees(angle), angle, newSide, withdrawWork: false);
                    break;
                case TackStep.Failed:
                    Finish("failed at " + Degrees(angle), angle, -newSide, withdrawWork: true);
                    break;
            }
        }

        /// <summary>The tack is off (a new helm order, no pilot): back to the standing orders for the wind she has.</summary>
        internal void Withdraw(string why)
        {
            if (!Active)
                return;
            int newSide = NewSide;
            bool through = sequence.Phase == TackPhase.Settling;
            sequence.End();
            Finish("ended: " + why, Wind(), through ? newSide : -newSide, withdrawWork: !through);
        }

        /// <summary>The sequence just stops, ordering nothing more.</summary>
        internal void Abandon(string why)
        {
            if (Active)
                Note("abandoned: " + why);
            sequence.End();
            Clear();
        }

        // The sequence is over. Pre-Tack work still on the board goes with a tack that didn't come off. After one that did,
        // the closing orders replace what they cover and the rest is still carried out: nothing else would set a sail again
        // that only the Post-Tack orders set.
        private void Finish(string how, float? angle, int side, bool withdrawWork)
        {
            Note(how);
            if (withdrawWork)
            {
                CancelWork(preTack);
                CancelWork(backing);
            }
            mgr.IssueClosingOrders(TackSequence.ClosingState(angle, side));
            mgr.HeelTrim.OnTackOver();
            Clear();
        }

        private void CancelWork(List<CrewTask> work)
        {
            foreach (var task in work)
                if (task.Status != CrewTaskStatus.Finished && task.Replaceable)
                    mgr.Tasks?.Cancel(task, "the tack has moved on");
            work.Clear();
        }

        private void Clear()
        {
            backing.Clear();
            awaited.Clear();
            preTack.Clear();
            emergency.Clear();
        }

        private bool Served() => mgr.StandingOrdersActive && mgr.FirstOfficerOnDuty;

        private static float? Wind() => WindAngleUtils.TryGetApparentWindAngle(out float angle) ? angle : (float?)null;

        // ------------------------------------------------------------------ emergency orders

        /// <summary>A heel or water order set this during the tack: the rest of the sequence leaves it be.</summary>
        internal void NoteEmergency(ICommonSailActions sail, StandingOrderTargets targets)
        {
            if (!Active)
                return;
            string id = sail.getDefaultIdentifier();
            if (!emergency.TryGetValue(id, out var taken))
                emergency[id] = taken = new StandingOrderTargets();
            taken.Add(targets);
        }

        /// <summary>The order less what an emergency order set during this tack.</summary>
        internal StandingOrderTargets LessEmergency(ICommonSailActions sail, StandingOrderTargets targets) =>
            emergency.TryGetValue(sail.getDefaultIdentifier(), out var taken) ? targets.Except(taken) : targets;

        // ------------------------------------------------------------------ saying so

        private void NoteHelmOver()
        {
            var late = awaited.Where(t => t.Status != CrewTaskStatus.Finished).Select(t => t.Label).ToArray();
            Note("helm over" + (late.Length == 0 ? "" : ", not waiting for " + string.Join(", ", late)));
        }

        private static void Note(string what)
        {
            CrewDebugLog.Info("Tack", "Tack " + what + ".");
            DiagnosticRecorder.Note("Tack " + what);
        }

        private static string Side(int side) => side > 0 ? "starboard" : "port";

        private static string Degrees(float? angle) =>
            angle.HasValue ? angle.Value.ToString("0", CultureInfo.InvariantCulture) + " degrees" : "an unknown angle";
    }
}
