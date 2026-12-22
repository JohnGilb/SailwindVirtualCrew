using System;
using HarmonyLib;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Watches in ordinary sailing how hard the sails really push, against what the game's own formula gives
    /// (<see cref="ShipReader"/>). The difference is what that formula leaves out: other mods' sails, one sail in the lee of
    /// another, how well the crew keep them trimmed. Nothing is asked of the player, and nothing is moved.
    /// </summary>
    internal sealed class SailWatch
    {
        private const float Every = 1f, ReadEvery = 20f, Settling = 3f, LeastWind = 2f;
        private static readonly System.Reflection.FieldInfo Ahead = AccessTools.Field(typeof(Sail), "unamplifiedForwardForce");
        private static readonly System.Reflection.FieldInfo Aside = AccessTools.Field(typeof(Sail), "unamplifiedSidewayForce");

        internal static SailWatch Current => CrewRuntime.Current?.SailWatch;

        private readonly SailCorrection _seen = new SailCorrection();
        private Rigidbody _body;
        private ShipModel _model;
        private float _next, _nextRead, _hoist, _changed;

        /// <summary>What has been seen of the vessel under way, for the log.</summary>
        internal string Describe() => _seen.Describe();

        internal void Tick()
        {
            if (Time.time < _next || Time.timeScale <= 0f || !GameState.playing) return;
            _next = Time.time + Every;
            var context = CrewBoatContextResolver.Resolve();
            if (context == null || !context.Rigidbody) return;
            // Nobody tends the sails of a ship made fast, and until she has way on they are still coming round.
            var leaving = PutToSeaOrder.Current;
            if (DockingOrder.TiedUp() || leaving != null && leaving.GettingUnderWay) return;
            Look(context);
        }

        private void Look(CrewBoatContext context)
        {
            var body = context.Rigidbody;
            var sails = body.GetComponentsInChildren<Sail>();
            float hoist = 0f, ahead = 0f, aside = 0f;
            foreach (var sail in sails)
            {
                if (sail.shipRigidbody != body || sail.currentUnroll < ShipReader.Set) continue;
                float gain = sail.GetRealSailPower() * ShipReader.Gain(sail);
                hoist += gain * sail.currentUnroll;
                ahead += (float)Ahead.GetValue(sail) * gain;
                aside += (float)Aside.GetValue(sail) * gain * SailPlanBuilder.SideAmplification;
            }
            if (body != _body)
            {
                _body = body;
                _seen.Forget();
                _model = null;
            }
            if (hoist <= 0f) return;
            // Read again when sails were set or struck, and now and then for a new sail or rig.
            bool changed = Mathf.Abs(hoist - _hoist) > 0.02f * _hoist;
            _hoist = hoist;
            if (changed) _changed = Time.time;
            // While sails are going up or down, what they push says little.
            if (Time.time - _changed < Settling) { _model = null; return; }
            if (_model == null || Time.time > _nextRead)
            {
                _model = ShipReader.Read(context, out _);
                _nextRead = Time.time + ReadEvery;
            }
            if (_model == null) return;
            var wind = body.transform.InverseTransformDirection(Wind.currentWind - body.velocity);
            wind.y = 0f;
            if (wind.magnitude < LeastWind) return;
            _seen.See(_model.Sails, Mathf.Atan2(-wind.x, -wind.z) * Mathf.Rad2Deg, wind.magnitude, ahead, aside);
        }

        /// <summary>Brings a model of this vessel in line with what was seen.</summary>
        internal void Correct(Rigidbody body, ShipModel model)
        {
            if (body != _body) return;
            _seen.Apply(model.Sails);
            if (model.AsSheeted != null) _seen.Apply(model.AsSheeted);
        }
    }
}
