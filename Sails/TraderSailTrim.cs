using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Experimental, off unless <see cref="Plugin.TrimTraderSails"/> is set.
    /// Trims the sails of Economy Overhaul's trading ships (optional) as our trim solver would. Those ships are sailed
    /// along their lanes, not by their sails, which are only posed: every frame the mod turns each one to an angle from a
    /// rule of thumb. It braces square yards to the very edge of luffing, and turns sails further than their rigging
    /// lets them go. There are no sheets to haul, so this replaces the angle in that step, and leaves the rest (which
    /// side each sail is on, furling, easing over to the new angle) to the mod.
    ///
    /// Each sail is solved about once a minute, as a crew would see to it, or sooner when it changes sides or the wind
    /// has come round. Lateens are trimmed by the sheet alone, with or without Breathing Lateens: these have no ropes or
    /// yard controls for <see cref="LateenTrimSolver"/> to work.
    /// </summary>
    internal static class TraderSailTrim
    {
        internal const string PluginGuid = "DogEggz.EconomyOverhaul";

        private const float SecondsBetweenTrims = 60f;
        /// <summary>The apparent wind has come round this far (degrees) since the last trim: don't wait for the next.</summary>
        private const float WindShiftToTrim = 12f;
        /// <summary>The furthest a sail is let out, or a yard braced round (degrees), as in the mod.</summary>
        private const int Most = 80;
        /// <summary>
        /// A sail its rigging stops nearer in than this (some swing 5 degrees to one side) would be held amidships on
        /// any wind: that limit is ignored.
        /// </summary>
        private const int LeastReach = 20;
        private const int SquareKind = 3;

        private static AccessTools.FieldRef<object, object> copyTemplate;
        private static AccessTools.FieldRef<object, GameObject> copyShip;
        private static AccessTools.FieldRef<object, Transform[]> copySailTransforms;
        private static AccessTools.FieldRef<object, Sail[]> copySails;
        private static AccessTools.FieldRef<object, object> templateRigs;
        private static AccessTools.FieldRef<object, Quaternion> rigBase;
        private static AccessTools.FieldRef<object, Vector3> rigAxis;
        private static AccessTools.FieldRef<object, float> rigZero, rigStar, rigClosest, rigLow, rigHigh;
        private static AccessTools.FieldRef<object, bool> rigYard;
        private static AccessTools.FieldRef<object, int> rigKind;

        // Ships are pooled and reused, and the pool is dropped now and then.
        private static readonly ConditionalWeakTable<object, ShipTrim> Ships = new ConditionalWeakTable<object, ShipTrim>();
        // The ship whose sails the mod is posing now.
        private static ShipTrim posing;
        private static bool failed;

        private sealed class SailTrim
        {
            internal Transform Transform;
            internal Sail Sail;
            internal int Side;
            internal float Awa, At, Angle;
        }

        private sealed class ShipTrim
        {
            internal Transform Hull;
            internal readonly Dictionary<object, SailTrim> Sails = new Dictionary<object, SailTrim>();
            internal float Awa;
        }

        internal static void Initialize(Harmony harmony)
        {
            if (!Plugin.TrimTraderSails.Value || !Chainloader.PluginInfos.ContainsKey(PluginGuid))
                return;

            try
            {
                var copy = AccessTools.TypeByName("EconomyOverhaul.TraderCopy");
                var template = AccessTools.TypeByName("EconomyOverhaul.HullTemplate");
                var rig = AccessTools.TypeByName("EconomyOverhaul.SailRig");
                var pose = AccessTools.Method(AccessTools.TypeByName("EconomyOverhaul.TraderPool"), "PoseSails");
                var at = AccessTools.Method(rig, "At", new[] { typeof(int), typeof(float) });
                if (pose == null || at == null)
                {
                    CrewDebugLog.Warn("Integrations", "Economy Overhaul found, but not how it poses its ships' sails: they keep its own trim.");
                    return;
                }

                copyTemplate = AccessTools.FieldRefAccess<object>(copy, "Template");
                copyShip = AccessTools.FieldRefAccess<GameObject>(copy, "Go");
                copySailTransforms = AccessTools.FieldRefAccess<Transform[]>(copy, "SailT");
                copySails = AccessTools.FieldRefAccess<Sail[]>(copy, "Sails");
                templateRigs = AccessTools.FieldRefAccess<object>(template, "Sails");
                rigBase = AccessTools.FieldRefAccess<Quaternion>(rig, "Base");
                rigAxis = AccessTools.FieldRefAccess<Vector3>(rig, "Axis");
                rigZero = AccessTools.FieldRefAccess<float>(rig, "Zero");
                rigStar = AccessTools.FieldRefAccess<float>(rig, "Star");
                rigClosest = AccessTools.FieldRefAccess<float>(rig, "Closest");
                rigLow = AccessTools.FieldRefAccess<float>(rig, "Lo");
                rigHigh = AccessTools.FieldRefAccess<float>(rig, "Hi");
                rigYard = AccessTools.FieldRefAccess<bool>(rig, "Yard");
                rigKind = AccessTools.FieldRefAccess<int>(rig, "Kind");

                harmony.Patch(at, prefix: new HarmonyMethod(typeof(TraderSailTrim), nameof(AtPrefix)));
                harmony.Patch(pose, prefix: new HarmonyMethod(typeof(TraderSailTrim), nameof(PoseSailsPrefix)),
                    postfix: new HarmonyMethod(typeof(TraderSailTrim), nameof(PoseSailsPostfix)));
                CrewDebugLog.Info("Integrations", "Economy Overhaul's ships trim their sails by our solver.");
            }
            catch (Exception ex)
            {
                failed = true;
                CrewDebugLog.Warn("Integrations", "Economy Overhaul's ships keep its own sail trim: " + ex.Message);
            }
        }

        // TraderPool.PoseSails(TraderCopy c, int side, float awa, float blend, ...): awa is off the bow, either side; a
        // blend of 1 sets the sails at once, when the ship is put on the water (perhaps another ship than it last was).
        public static void PoseSailsPrefix(object c, float awa, float blend)
        {
            posing = null;
            if (failed || c == null)
                return;

            try
            {
                if (!Ships.TryGetValue(c, out var ship))
                    Ships.Add(c, ship = Read(c));
                if (blend >= 1f)
                    foreach (var sail in ship.Sails.Values)
                        sail.Side = 0;
                ship.Awa = awa;
                posing = ship;
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        public static void PoseSailsPostfix() => posing = null;

        // SailRig.At(int side, float angle): the sail's local rotation, swung that far to that side.
        public static void AtPrefix(object __instance, int side, ref float angle)
        {
            if (posing == null || side == 0 || !posing.Sails.TryGetValue(__instance, out var sail) || !sail.Transform)
                return;

            try
            {
                float now = Time.time;
                if (sail.Side != side || now - sail.At >= SecondsBetweenTrims || Mathf.Abs(posing.Awa - sail.Awa) >= WindShiftToTrim)
                {
                    sail.Angle = Solve(__instance, sail, posing, side);
                    sail.Side = side;
                    sail.Awa = posing.Awa;
                    sail.At = now;
                }
                angle = sail.Angle;
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        private static void Fail(Exception ex)
        {
            failed = true;
            posing = null;
            CrewDebugLog.Warn("Integrations", "Trimming Economy Overhaul's ships failed; they go back to its own trim: " + ex);
        }

        private static ShipTrim Read(object copy)
        {
            var ship = new ShipTrim { Hull = copyShip(copy).transform };
            var rigs = (IList)templateRigs(copyTemplate(copy));
            var transforms = copySailTransforms(copy);
            var sails = copySails(copy);
            for (int i = 0; i < rigs.Count && i < transforms.Length; i++)
                if (rigKind(rigs[i]) != 0)
                    ship.Sails[rigs[i]] = new SailTrim { Transform = transforms[i], Sail = i < sails.Length ? sails[i] : null };
            return ship;
        }

        private static float Solve(object rig, SailTrim sail, ShipTrim ship, int side)
        {
            bool yard = rigYard(rig), square = rigKind(rig) == SquareKind;
            float zero = rigZero(rig), turn = rigStar(rig) * side, low = rigLow(rig), high = rigHigh(rig);
            // From the sail's own frame to the hull's.
            var mast = Quaternion.Inverse(ship.Hull.rotation) * sail.Transform.parent.rotation * rigBase(rig);
            var axis = rigAxis(rig);

            // Which way the sail pushes at each angle, to leeward (a square sail: ahead).
            var push = new Vector3[Most + 1];
            for (int a = 0; a <= Most; a++)
            {
                var n = mast * Quaternion.AngleAxis(zero + turn * a, axis) * (yard ? Vector3.right : Vector3.up);
                push[a] = (square ? n.z : n.x * side) < 0f ? -n : n;
            }

            // A yard is the same line turned end for end.
            bool InReach(int a)
            {
                float at = zero + turn * a;
                return at >= low && at <= high || yard && (at - 180f >= low || at + 180f <= high);
            }

            bool limited = false;
            for (int a = LeastReach; a <= Most && !limited; a++)
                limited = InReach(a);

            return SailTrimSolver.IdealSwing(push, Mathf.CeilToInt(rigClosest(rig)), a => !limited || InReach(a), ship.Awa, side,
                sail.Sail ? sail.Sail.upwindEfficiency : 0.5f);
        }
    }
}
