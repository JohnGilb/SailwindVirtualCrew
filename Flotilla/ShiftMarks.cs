using System;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// When the game moves its origin it marks every ship, and her sails, rudder and anchor, and takes the marks off right after.
    /// It passes over a ship it has switched off, kilometres away: she keeps them until the next move. Let go with them on, her
    /// speed through the water counts as nothing, no water holds her, and she slides off sideways.
    /// </summary>
    internal sealed class ShiftMarks
    {
        // Crest isn't referenced by the mod.
        private static readonly Type Probes = AccessTools.TypeByName("Crest.BoatProbes");
        private static readonly AccessTools.FieldRef<object, bool> SpeedIgnored =
            Probes != null && AccessTools.Field(Probes, "dontUpdateVelocity") != null ? AccessTools.FieldRefAccess<bool>(Probes, "dontUpdateVelocity") : null;

        private readonly Transform _ship;
        private readonly BoatMooringRopes _ropes;
        private readonly ShiftingRigidbody _hull;
        private readonly Component _probes;
        private readonly LeftMarkWatch _watch = new LeftMarkWatch();

        internal ShiftMarks(Transform ship, BoatMooringRopes ropes)
        {
            _ship = ship;
            _ropes = ropes;
            _hull = ship.GetComponent<ShiftingRigidbody>();
            _probes = SpeedIgnored != null ? ship.GetComponent(Probes) : null;
        }

        /// <summary>Every physics step: takes off marks that the game has left on her.</summary>
        internal void FixedTick(string key)
        {
            if (!_hull)
                return;
            // Other mods mark a ship as well while they move her, and say she is being recovered.
            bool busy = FlotillaSea.Shifting || GameState.recovering || !_ship.gameObject.activeInHierarchy;
            bool marked = _hull.IsShifting() || _hull.stopProbes && _probes && SpeedIgnored(_probes);
            if (!_watch.Step(marked, busy))
                return;
            int parts = 0;
            foreach (var part in _ship.GetComponentsInChildren<ShiftingRigidbody>())
                if (part == _hull || part.IsShifting())
                {
                    Restore(part);
                    parts++;
                }
            // The anchor is no part of her.
            var anchor = _ropes && _ropes.GetAnchorController() ? _ropes.GetAnchorController().joint : null;
            var shifting = anchor ? anchor.GetComponent<ShiftingRigidbody>() : null;
            if (shifting && shifting.IsShifting())
            {
                Restore(shifting);
                parts++;
            }
            CrewDebugLog.Info("Flotilla", key + " was switched off when the game last moved its origin: marks taken off " + parts + " of her parts.");
        }

        // The game's own way, but with the speed the part has now: the one it kept is from long ago.
        private static void Restore(ShiftingRigidbody part)
        {
            var body = part.GetComponent<Rigidbody>();
            bool moves = body && !body.isKinematic;
            Vector3 way = moves ? body.velocity : Vector3.zero, turn = moves ? body.angularVelocity : Vector3.zero;
            part.RestoreMomentum();
            if (!moves)
                return;
            body.velocity = way;
            body.angularVelocity = turn;
        }
    }
}
