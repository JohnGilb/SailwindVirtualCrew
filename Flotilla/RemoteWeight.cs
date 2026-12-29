using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the Captain's other ships weigh (docs/Flotilla.md, Her cargo). The game only weighs the ship the Captain was last
    /// aboard, so cargo loaded into another added nothing to her: she lay as high as before, and sailed as if empty. Here each one
    /// the game floats is weighed once a second, by the game's own reckoning (hull, parts, sails, cargo and where it lies).
    /// Cargo stowed to one side lists her, so she is held under <see cref="AssistRules.HeelClamp"/> as one under orders is.
    /// </summary>
    internal static class RemoteWeight
    {
        private const float Seconds = 1f;
        /// <summary>A change this big, as a share of what she weighed when last told of, is worth a line in the log and new figures.</summary>
        private const float Matters = 0.01f;

        private sealed class Ship
        {
            internal Transform Top;
            internal Rigidbody Body;
            internal BoatMass Mass;
            internal BoatLocalItems Items;
            internal float Told;
        }

        private static readonly Dictionary<string, Ship> Ships = new Dictionary<string, Ship>();
        private static float _next;

        internal static void Tick(string flagship)
        {
            if (Time.time < _next)
                return;
            _next = Time.time + Seconds;
            var owned = VesselIdentity.OwnedVessels().Where(t => t).ToDictionaryFirst(VesselIdentity.KeyFor);
            foreach (string gone in Ships.Keys.Where(k => k == flagship || !owned.ContainsKey(k)).ToList())
                Ships.Remove(gone);
            foreach (var pair in owned)
                if (pair.Key != flagship)
                    Weigh(pair.Key, pair.Value);
        }

        private static void Weigh(string key, Transform top)
        {
            // The one the Captain was last aboard is the game's to weigh, whoever is flagship.
            if (!top.gameObject.activeInHierarchy || GameState.lastBoat == top)
                return;
            if (!Ships.TryGetValue(key, out var ship) || ship.Top != top)
            {
                ship = new Ship { Top = top, Body = top.GetComponent<Rigidbody>(), Mass = top.GetComponent<BoatMass>(), Items = top.GetComponent<BoatLocalItems>() };
                if (!ship.Body || !ship.Mass)
                    return;
                ship.Told = ship.Body.mass;
                Ships[key] = ship;
            }
            // Far off the game packs her cargo away, and she would weigh as if empty: she keeps what she weighed with it aboard.
            if (ship.Body.isKinematic || ship.Items && ship.Items.HasLocalItems())
                return;
            ship.Mass.UpdateMass();
            if (Mathf.Abs(ship.Body.mass - ship.Told) < ship.Told * Matters)
                return;
            CrewDebugLog.Info("Flotilla", key + " weighs " + ship.Body.mass.ToString("F0") + ", from " + ship.Told.ToString("F0") + ".");
            ship.Told = ship.Body.mass;
            FlotillaService.CaptainOf(key)?.Reweighed();
        }

        /// <summary>Each physics step: those with no captain of ours, who would hold her heel herself.</summary>
        internal static void FixedTick()
        {
            foreach (var pair in Ships)
                if (pair.Value.Body && !pair.Value.Body.isKinematic && GameState.lastBoat != pair.Value.Top && FlotillaService.CaptainOf(pair.Key) == null)
                    RemoteCaptain.HoldHeel(pair.Value.Top, pair.Value.Body, 1f);
        }

        internal static void Reset()
        {
            Ships.Clear();
            _next = 0f;
        }

        private static Dictionary<string, Transform> ToDictionaryFirst(this IEnumerable<Transform> ships, System.Func<Transform, string> key) =>
            ships.Where(t => !string.IsNullOrEmpty(key(t))).GroupBy(key).ToDictionary(g => g.Key, g => g.First());
    }
}
