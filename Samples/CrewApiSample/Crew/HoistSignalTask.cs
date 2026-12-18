using System.Collections.Generic;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace CrewApiSample.Crew
{
    /// <summary>A crewman goes to the flag locker, bends a flag on and hoists it.</summary>
    internal sealed class HoistSignalTask : StationTask
    {
        // How much further (metres) a signaller will be sent before a nearer deckhand is.
        private const double DeckhandHandicap = 20;

        private readonly string _signal;

        internal HoistSignalTask(string signal) : base(CrewStations.Get(FlagLockerStations.LockerKey)) { _signal = signal; }

        /// <summary>Shown in Work Requests, and names the lines for starting it: [bark.task.hoist_signal].</summary>
        public override string Label => "Hoist signal";
        public override int Priority => CrewPriorities.Lanterns + 5;

        internal static bool CanHoist(ICrewMember member) =>
            VirtualCrewApi.Crew.IsRole(member, CrewBridge.Signaller) || VirtualCrewApi.Crew.IsDeckhand(member);

        // Both are asked each second while the task waits for crew: keep them cheap.
        public override bool CanBeDoneBy(ICrewMember member) => CanHoist(member);

        public override double EstimateCost(ICrewMember member, int slot) =>
            base.EstimateCost(member, slot) + (VirtualCrewApi.Crew.IsRole(member, CrewBridge.Signaller) ? 0 : DeckhandHandicap);

        // Wisdom tells one flag from another. Stats pass 5, so the line must still be above 0 at 7 or so.
        protected override StatCurve Speed => StatCurves.Linear("W", atOne: 1.5, atFive: 0.8);

        protected override IEnumerable<WorkStage> Stages
        {
            get
            {
                yield return new WorkStage
                {
                    Label = "bending on the " + _signal,
                    Duration = new GameSeconds(6),
                    Pose = CrewPose.Work,
                    HeldPrefab = SignalWorld.Bundle(Station.Anchor),   // a copy; the one on the locker stays
                };
                yield return new WorkStage
                {
                    Label = "hoisting the " + _signal,
                    Duration = new GameSeconds(4),
                    Pose = CrewPose.Heave,
                    DropHeld = true,
                    OnDone = Hoisted,
                };
            }
        }

        private void Hoisted(WorkContext work)
        {
            Transform boat = CrewStations.CrewBoat;
            if (!boat)
            {
                work.Fail("no ship to fly it from");
                return;
            }
            SignalWorld.Hoist(boat, _signal);
            VirtualCrewApi.Crew.Say(work.Crew[0], "sample.signal_up", new Dictionary<string, string> { { "thing", _signal } });
        }
    }
}
