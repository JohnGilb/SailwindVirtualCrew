using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The Captain is asleep, or waiting out the hours, and the pilot can't carry out their order: she hangs in irons, or
    /// nobody is left to steer. They are woken and told, once for each time it happens. Docking and
    /// leaving harbour call the Captain themselves (<see cref="DockingOrder.WakeAndCall"/>).
    /// </summary>
    internal static class HelmAlarm
    {
        // Seconds of the ship's time: a slow tack or a change of pilot is over well before.
        private const double StalledSeconds = 60, UnmannedSeconds = 120;

        private static readonly HeldLatch _stalled = new HeldLatch(StalledSeconds, 30), _unmanned = new HeldLatch(UnmannedSeconds, 5);
        private static float _next;
        // A pilot had the helm at some time in this sleep: a helm nobody had when the Captain turned in is no news.
        private static bool _hadPilot;

        internal static bool CaptainAway => GameState.sleeping || PlayerWaitingState.IsActive;

        internal static void Tick()
        {
            if (Time.unscaledTime < _next || PlayClock.Paused || !GameState.playing)
                return;
            _next = Time.unscaledTime + 0.25f;
            var mgr = VirtualCrewManager.Instance;
            var ap = Autopilot.Instance;
            if (!CaptainAway || mgr == null || ap == null)
            {
                // One she is already in when the Captain turns in was theirs to see: the latch stays on, and only a new one wakes them.
                _hadPilot = false;
                if (ap != null) _stalled.Update(IsStalled(ap), Time.time);
                _unmanned.Reset();
                return;
            }
            bool pilot = mgr.ActivePilotTask != null;
            _hadPilot |= pilot;
            if (_stalled.Update(IsStalled(ap), Time.time) > 0)
                DockingOrder.WakeAndCall("in irons", "bark.helm.irons", null,
                    "The ship is in irons and won't answer the helm. She needs you, " + CrewSpeech.AnyTitle() + "!", ShipRole.Pilot, ShipRole.ChiefOfficer);
            if (_unmanned.Update(_hadPilot && !pilot && !VirtualCrewManager.IsCurrentBoatMooredOrAnchored(), Time.time) > 0)
                DockingOrder.WakeAndCall("nobody at the helm", "bark.fo.helm_empty", null,
                    "There is nobody left to take the helm, " + CrewSpeech.AnyTitle() + "!", ShipRole.ChiefOfficer, ShipRole.Lookout, ShipRole.Pilot);
        }

        // Head to wind with no way on, when she should be sailing: the harbour orders bring her to a stop on purpose.
        private static bool IsStalled(Autopilot ap)
        {
            // While the crew are backing her out of irons they have it in hand.
            if (!ap.autopilotEngaged || VirtualCrewManager.Instance?.Tack.InIrons == true || DockingOrder.Current?.SailsStruck == true || PutToSeaOrder.Current != null && PutToSeaOrder.Current.Now != PutToSeaOrder.Stage.None)
                return false;
            var body = ap.GetSailInfoBoatRigidbody(ap.GetSailInfoBoatTransform());
            if (body == null)
                return false;
            Vector3 v = body.velocity;
            v.y = 0f;
            return Irons.Stalled(ap.GetApparentWindAngle(), v.magnitude) && !VirtualCrewManager.IsCurrentBoatMooredOrAnchored();
        }

        internal static void Reset()
        {
            _stalled.Reset();
            _unmanned.Reset();
            _hadPilot = false;
        }
    }
}
