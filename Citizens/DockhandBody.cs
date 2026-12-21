using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A citizen's own body doing a crewman's work (<see cref="Dockhands"/>): it goes under the crew body's root for as
    /// long as they have one, walks as fast as that moves, and carries real cargo in its arms. Destroying the crew body
    /// hands it back to the port's citizens where it stands.
    /// </summary>
    internal sealed class DockhandBody : ICrewBodyAnimator
    {
        private readonly CitizenBody _body;
        private Transform _item;
        private Vector3? _look;
        private float _stoop;

        internal DockhandBody(CitizenBody body, Transform crewRoot)
        {
            _body = body;
            body.Root.SetParent(crewRoot, false);
            body.Root.localPosition = Vector3.zero;
            body.Root.localRotation = Quaternion.identity;
            body.Show(true, true);
        }

        /// <summary>This frame: 0 upright to 1 down with hands at the ground.</summary>
        internal float Stoop { set { _stoop = value; } }

        public float SpeedMps { private get; set; }
        public void SetLookTarget(Vector3 worldPoint) => _look = worldPoint;

        // The body places it (Tick).
        public bool SetHeldItem(Transform item, bool big, float sip = 0f)
        {
            _item = item;
            return item;
        }

        public void ClearHeldItem()
        {
            _item = null;
            _body.ReleaseCargo();
        }

        public bool Visible => _body.Object && _body.Visible;

        public void Tick(float deltaTime)
        {
            if (!_body.Object)
                return;
            if (!_item)
                _body.ReleaseCargo();
            else
                _body.HoldCargo(_item);
            _body.Speed = SpeedMps;
            _body.Running = Mathf.InverseLerp(1.6f, 4.8f, SpeedMps);
            _body.Stoop = _stoop;
            _body.LookAt = _look;
            _body.Tick(deltaTime);
            _item = null;
            _look = null;
            _stoop = 0f;
        }

        public bool TryGetEye(out Vector3 eye)
        {
            eye = _body.Object ? _body.Mouth : Vector3.zero;
            return _body.Object;
        }

        public void Destroy()
        {
            if (!_body.Object)
                return;
            _body.ReleaseCargo();
            _body.Speed = _body.Running = _body.Stoop = 0f;
            Citizens.TakeBack(_body);
        }

        // Cargo is all they do: no posts, seats or bunks.
        public void SetAction(CrewBodyAction action, Transform target) { }
        public void Nod() { }
        public void SetHeadLook(Vector3 worldPoint) { }
        // Their skeleton isn't the crew's: no bones or poses for mods.
        public Transform GetBone(string name) => null;
        public bool SetCustomPose(CustomPoseRequest pose) => false;
        public bool TryGetSkeleton(Vector3[] into) => false;
        public void SetLying(Vector3 headWorld, Vector3 alongWorld, Vector3 upWorld) { }
        public void SetLyingCurve(HammockProfile profile) { }
        public void SetSeat(Vector3 hipsWorld, Vector3 forwardWorld, CrewSeatPose pose, float floorWorldY) { }
        public bool SetSwimming(Vector3 velocityWorld) => false;
        public void RefreshAppearance(string appearance) { }
    }
}
