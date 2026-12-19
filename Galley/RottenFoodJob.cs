using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The steward's daily round (StewardSettings.ThrowOutRotten): the rotten food aboard, a piece at a time, carried to
    /// the rail and thrown overboard. A task for each piece, so the Captain's food and water come in between.
    /// </summary>
    internal sealed class RottenFoodJob : GalleyJob
    {
        private readonly Action _done;
        // What couldn't be fetched or thrown: left for the next day's round.
        private readonly HashSet<ShipItem> _left = new HashSet<ShipItem>();
        private ShipItemFood _item;
        private int _thrown;
        private bool _announced;

        internal RottenFoodJob(Action done)
        {
            _done = done;
        }

        internal override string Name => "clearing out rotten food";
        internal override bool KeepsCook => false;

        internal override string Describe() =>
            Name + ": " + _thrown + " thrown, " + _left.Count + " left" + (Current != null ? " [" + Current + " " + Current.Status + "]" : "");

        internal override void Start() => Next();

        internal override void Interrupt(string reason)
        {
            CancelCurrent(reason);
            ForgetCurrent(); // the next tick looks again
        }

        internal override void Tick()
        {
            if (!CurrentDone)
                return;
            if (CurrentCompleted)
                _thrown++;
            else if (Current != null && _item)
                _left.Add(_item);
            ForgetCurrent();
            Next();
        }

        private void Next()
        {
            _item = VirtualCrewManager.Instance.Settings.Steward.ThrowOutRotten
                ? Galley.RottenFood().FirstOrDefault(f => !_left.Contains(f)) : null;
            if (!_item)
            {
                Finish("done: " + _thrown + " thrown overboard" + (_left.Count > 0 ? ", " + _left.Count + " out of reach" : ""));
                _done?.Invoke();
                return;
            }
            string name = FoodPortion.FoodName(_item);
            var steps = new List<GalleyStep> { new PickUpStep(_item, "rotten " + name), new ThrowOverboardStep() };
            if (!Submit(new GalleyTask("Throw out rotten " + name, 0, steps, _announced ? null : "bark.steward.rotten",
                    new object[] { _item }) { Dish = name }, CommandSource.Crew("steward")))
                Finish("failed: no task board");
            _announced = true;
        }
    }

    /// <summary>Walk to the rail (the nearest mooring line's place) with rotten food in hand and throw it in the sea.</summary>
    internal sealed class ThrowOverboardStep : GalleyStep
    {
        private const float FlightSeconds = 1.2f;
        private const float OutMeters = 3.5f;
        private const float RiseMeters = 0.8f;
        private const float DropMeters = 5f;

        private Vector3 _outwardLocal;
        private Vector3 _fromLocal;
        private float _thrownAt = -1f;

        internal override string Status => "throwing it overboard";

        internal override bool Begin(GalleyTask t)
        {
            // Of a bundle, the piece in hand is what counts.
            if (!t.Carried || !VirtualCrewManager.IsRotten(t.Carried))
                return Refuse("nothing rotten in hand");
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!boat || !MooringLocator.TryScan(out var scan) || scan.Ropes.Count == 0 || scan.SideMap == null)
                return Refuse("no place at the rail");
            Vector3 here = boat.InverseTransformPoint(t.Carried.transform.position);
            Vector3 rail = scan.Ropes.OrderBy(r => (r.AnchorLocal - here).sqrMagnitude).First().AnchorLocal;
            float side = Mathf.Sign(scan.SideMap.AxisValue(rail));
            _outwardLocal = scan.SideMap.Axis == MooringBeamAxis.LocalX ? new Vector3(side, 0f, 0f) : new Vector3(0f, 0f, side);
            return t.WalkToLocal(rail, Quaternion.LookRotation(_outwardLocal, Vector3.up), "rail") || Refuse("could not walk to the rail");
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!t.Carried || !boat)
                return Fail("nothing in hand");
            if (_thrownAt < 0f)
            {
                if (!t.Arrived())
                    return GalleyStepResult.Running;
                _fromLocal = boat.InverseTransformPoint(t.Carried.transform.position);
                _thrownAt = Time.time;
                t.CarriedOffered = true; // out of the hands: moved by Frame from here
                return GalleyStepResult.Running;
            }
            if (Time.time < _thrownAt + FlightSeconds)
                return GalleyStepResult.Running;
            var item = t.Carried;
            CrewDebugLog.Debug("Galley", "'" + item.name + "' thrown overboard");
            t.ForgetCarried(item);
            StoredGoods.MakeSingle(item);
            item.DestroyItem();
            return GalleyStepResult.Done;
        }

        internal override void Frame(GalleyTask t)
        {
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (_thrownAt < 0f || !t.Carried || !boat)
                return;
            float f = Mathf.Clamp01((Time.time - _thrownAt) / FlightSeconds);
            float height = 4f * RiseMeters * f * (1f - f) - DropMeters * f * f;
            t.MoveCarried(boat.TransformPoint(_fromLocal + _outwardLocal * (OutMeters * f)) + Vector3.up * height, t.Carried.transform.rotation);
        }
    }
}
