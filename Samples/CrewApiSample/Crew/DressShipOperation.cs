using System.Collections.Generic;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;

namespace CrewApiSample.Crew
{
    /// <summary>
    /// Every flag aboard, one after another. It keeps the crew's automation off the sails while the rigging is full of
    /// flags; the Captain can still work them.
    /// </summary>
    internal sealed class DressShipOperation : CrewOperation
    {
        private static readonly string[] Flags = { "ensign", "string of pennants" };

        private int _next;
        private HoistSignalTask _hoisting;

        public override string Label => "Dress ship";
        public override IEnumerable<ControlKey> Holds => new[] { ControlKey.AllSails };
        public override double? Progress => (double)_next / Flags.Length;

        protected override void OnStart() => HoistNext();

        // Once a second while it runs.
        protected override void OnTick(double dtSeconds)
        {
            if (_hoisting.Status != CrewTaskStatus.Finished)
                return;
            if (_hoisting.Result?.Outcome != CrewTaskOutcome.Completed)
            {
                Fail(_hoisting.Result?.Reason ?? "the flags went no further");
                return;
            }
            _next++;
            if (_next == Flags.Length) Finish("ship dressed");
            else HoistNext();
        }

        private void HoistNext()
        {
            Stage = "hoisting the " + Flags[_next];
            _hoisting = Submit(new HoistSignalTask(Flags[_next]));   // cancelled with the operation
            if (_hoisting == null)
                Fail(LastRefusal);
        }

        // However it ends. Half-dressed won't do.
        protected override void OnEnded()
        {
            if (Status != OperationStatus.Finished)
                SignalWorld.StrikeAll();
        }
    }
}
