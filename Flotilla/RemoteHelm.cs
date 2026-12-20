using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The wheel of a remote vessel (docs/Flotilla.md): steered by the same controller as the flagship's
    /// (<see cref="Autopilot"/>), one for each ship, with the rudder's hinge stiffened the same way while it is held.
    /// </summary>
    internal sealed class RemoteHelm
    {
        private static readonly AccessTools.FieldRef<GPButtonSteeringWheel, bool> WheelHeld =
            AccessTools.FieldRefAccess<GPButtonSteeringWheel, bool>("locked");

        private readonly Transform _ship;
        private readonly Rigidbody _body;
        private readonly PilotController _pilot = new PilotController();
        private GPButtonSteeringWheel _wheel;
        private HingeJoint _stiffened;
        private float _spring, _damper, _heading, _nextSearch;
        private bool _hasHeading;

        internal RemoteHelm(Transform ship, Rigidbody body)
        {
            _ship = ship;
            _body = body;
        }

        /// <summary>Her compass heading, with the waves' jitter taken out.</summary>
        internal float Heading => RemoteCourse.Compass(_hasHeading ? _heading : _ship.eulerAngles.y);
        internal bool HasWheel => _wheel;

        internal void ReadHeading()
        {
            float raw = _ship.eulerAngles.y;
            _heading = _hasHeading ? Mathf.LerpAngle(_heading, raw, 1f - Mathf.Exp(-Time.deltaTime / Autopilot.HeadingFilterSeconds)) : raw;
            _hasHeading = true;
        }

        /// <summary>Every frame while she is under way, after <see cref="ReadHeading"/>.</summary>
        internal void Steer(float compass, float forwardSpeed)
        {
            if (!_wheel || !_wheel.gameObject.activeInHierarchy)
                FindWheel();
            if (!_wheel || !_wheel.attachedRudder)
                return;
            // The Captain has hold of it.
            if (_wheel.IsCliked() || _wheel.IsStickyClicked())
            {
                Release();
                return;
            }
            Stiffen();
            _pilot.UpdateSternway(forwardSpeed);
            _pilot.UpdateTarget(compass);
            float command = Mathf.Clamp(_pilot.Tick(Heading, Time.deltaTime, _body.angularVelocity.y * Mathf.Rad2Deg), -1f, 1f);
            WheelHeld(_wheel) = true;
            _wheel.currentInput = command * _wheel.attachedRudder.limits.max * _wheel.gearRatio;
        }

        /// <summary>Lets go: the wheel and the rudder are the game's again.</summary>
        internal void Release()
        {
            if (_pilot.TargetHeading.HasValue)
                _pilot.ClearTarget();
            if (_stiffened)
                SetSpring(_stiffened, _spring, _damper);
            _stiffened = null;
            if (_wheel)
                WheelHeld(_wheel) = false;
        }

        private void FindWheel()
        {
            if (Time.time < _nextSearch)
                return;
            _nextSearch = Time.time + 3f;
            Release();
            _wheel = null;
            var rudder = _ship.GetComponentInChildren<Rudder>();
            if (!rudder)
                return;
            foreach (var wheel in _ship.GetComponentsInChildren<GPButtonSteeringWheel>())
                if (wheel.attachedRudder && wheel.attachedRudder.GetComponent<Rudder>() == rudder)
                {
                    _wheel = wheel;
                    return;
                }
        }

        private void Stiffen()
        {
            var hinge = _wheel.attachedRudder;
            if (_stiffened == hinge)
                return;
            _stiffened = hinge;
            Vector2 own = RudderSprings.Of(hinge);
            _spring = own.x;
            _damper = own.y;
            SetSpring(hinge, Autopilot.StiffRudderSpring, Autopilot.StiffRudderDamper);
        }

        private static void SetSpring(HingeJoint hinge, float spring, float damper)
        {
            var s = hinge.spring;
            s.spring = spring;
            s.damper = damper;
            hinge.spring = s;
        }
    }
}
