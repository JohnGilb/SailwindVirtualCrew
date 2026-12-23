using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The list a vessel carries from the way she is loaded, and her heel measured to leeward, so the heel limit can tell
    /// what her sails do to her from what her cargo does (docs/HeelLimitedTrim.md, List). Worked out from what floats her
    /// (<see cref="VesselFlotation"/>), not learned: it is right as soon as the cargo is stowed, on either tack.
    /// </summary>
    internal static class HeelList
    {
        /// <summary>Solved again when she is loaded otherwise by this much, at most every <see cref="LeastSeconds"/>, and at least every <see cref="MostSeconds"/>.</summary>
        private const float MassShare = 0.005f, CentreMetres = 0.01f, LeastSeconds = 5f, MostSeconds = 60f;
        /// <summary>Wind nearer to dead ahead or astern than this (sine of the angle) may come over either side any moment.</summary>
        private const float EitherSide = 0.17f;

        private sealed class Solved
        {
            public float At, Mass, Starboard;
            public Vector3 Centre;
        }

        private static readonly Dictionary<Rigidbody, Solved> Known = new Dictionary<Rigidbody, Solved>();

        /// <summary>Her list at rest, degrees, + to starboard; 0 when it can't be worked out.</summary>
        internal static float Starboard(Rigidbody body)
        {
            if (!body) return 0f;
            float now = Time.time;
            if (Known.TryGetValue(body, out var k) && now >= k.At && now - k.At < MostSeconds
                && (now - k.At < LeastSeconds
                    || Mathf.Abs(body.mass - k.Mass) <= MassShare * k.Mass && (body.centerOfMass - k.Centre).magnitude <= CentreMetres))
                return k.Starboard;
            if (Known.Count > 20) Known.Clear();
            float list = VesselFlotation.TrySolve(body.transform, out var rest) ? rest.StarboardList : 0f;
            Known[body] = new Solved { At = now, Mass = body.mass, Centre = body.centerOfMass, Starboard = list };
            return list;
        }

        /// <summary>
        /// Her heel now and her list, degrees, both + to leeward. <paramref name="worstList"/> is the list to plan for: with
        /// the wind nearly ahead or astern either side may be leeward, so it counts as leaning the wrong way.
        /// </summary>
        internal static bool TryRead(Rigidbody body, out float heel, out float list, out float worstList, out bool leeToStarboard)
        {
            heel = list = worstList = 0f;
            leeToStarboard = true;
            if (!body) return false;
            var right = body.transform.right;
            var felt = Wind.currentWind - body.velocity;
            float aside = felt.sqrMagnitude > 0.01f ? Vector3.Dot(felt.normalized, right) : 0f;
            leeToStarboard = aside >= 0f;
            float lee = leeToStarboard ? 1f : -1f;
            // Her starboard side low is heel to starboard.
            heel = -Mathf.Asin(Mathf.Clamp(right.y, -1f, 1f)) * Mathf.Rad2Deg * lee;
            list = Starboard(body) * lee;
            worstList = Mathf.Abs(aside) < EitherSide ? Mathf.Abs(list) : list;
            return true;
        }

        /// <summary>The stiffness kept in her record; one learned before list was allowed for is forgotten.</summary>
        internal static void Restore(HeelBudgetEstimator estimator, VesselSaveData record) =>
            estimator.Restore(record?.heelStiffness ?? 0,
                record != null && record.heelStiffnessModel >= HeelBudgetEstimator.Model ? record.heelStiffnessWindows : 0);

        internal static void Save(HeelBudgetEstimator estimator, VesselSaveData record)
        {
            if (record == null) return;
            record.heelStiffness = estimator.Stiffness;
            record.heelStiffnessWindows = estimator.Windows;
            record.heelStiffnessModel = HeelBudgetEstimator.Model;
        }
    }
}
