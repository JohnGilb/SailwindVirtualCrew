using System.Collections.Generic;
using SailwindVirtualCrew.Api;
using UnityEngine;

namespace CrewApiSample.Crew
{
    /// <summary>The flag locker as a place to work. The player can move its stand point in the Workstation Customizer.</summary>
    internal sealed class FlagLockerStations : IStationProvider
    {
        /// <summary>One locker to a ship, so one key. With several objects, make it from something that lasts: a saved id, a position.</summary>
        internal const string LockerKey = "sample.flag_locker";

        public string ModId => CrewBridge.ModId;

        // Asked when the crew's boat changes too, so each ship they board gets a locker.
        public IEnumerable<StationSpec> GetStations(Transform boat)
        {
            var locker = SignalWorld.Locker(boat);
            if (!locker) yield break;
            yield return new StationSpec
            {
                Key = LockerKey,
                DisplayName = "Flag locker",
                Anchor = locker,
                // Anchor-local, so the locker's scale counts: 0.7 m to one side, down to the deck.
                StandOffsets = new[] { locker.InverseTransformPoint(locker.position + locker.right * 0.7f - locker.up) },
                FaceTowardLocal = Vector3.zero,
                RoleHint = CrewBridge.Signaller,
            };
        }
    }
}
