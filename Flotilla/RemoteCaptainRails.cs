using System.Linq;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The captain of a ship that is frozen among the quays (docs/Flotilla.md, Docking on rails): the Captain sleeps or lets time
    /// run, or has gone out of range. She goes on with her docking, or her way out, carried along it by <see cref="HarbourRails"/>
    /// instead of being pushed; the stages are the same, and let go she carries on live from wherever she is in them.
    /// </summary>
    internal sealed partial class RemoteCaptain
    {
        private HarbourRails _rails;

        private float Yaw => Holds ? _reckoned.Heading : Top.eulerAngles.y;
        /// <summary>Frozen where nobody is to begin on a docking: it would be out of reach, or in the Captain's sleep.</summary>
        private bool TooFarToBegin => Holds && (GameState.sleeping || Metres > WakeRules.FreezeBeyond);

        // She is about to be frozen: whether there is anything of her docking to go on with.
        private bool GoesOnFrozen => _under != null && (_dock != DockStage.None && _dockAt || _inHarbour || _anchorHere);

        // Frozen part way. Lines ashore stay there; those in the air are taken back, and the winches are let go.
        private void FreezeDocking()
        {
            _helm.Release();
            Sails.CallOff();
            StopWeighing();
            StopDropping();
            _haul++;
            _flying.Clear();
            _rails = null;
            CrewDebugLog.Info("Flotilla", Key + " goes on frozen (" + _dock + ").");
            RemoteLog.Event(Key, "goes on frozen (" + _dock + ")");
        }

        // Let go part way: the pushes start from the way she has on.
        private void ThawDocking()
        {
            _rails = null;
            if (_dock == DockStage.None)
                return;
            _aside.Reset();
            _asidePace = 0f;
            _astraySince = -1f;
            StartPushing();
            CrewDebugLog.Info("Flotilla", Key + " goes on by herself (" + _dock + ").");
            RemoteLog.Event(Key, "goes on by herself (" + _dock + ")");
        }

        // Her hull where she is reckoned to be, for what reads it: several steps may be made in one frame.
        private void SetHull()
        {
            if (Holds && _placed && !CargoSettling)
                MoveHull(Here, Quaternion.Euler(0f, _reckoned.Heading - Top.eulerAngles.y, 0f) * Top.rotation);
        }

        // Instead of the reckoning's own step. False: she isn't on rails.
        private bool MoveOnRails(float dt, float windFrom, float wind)
        {
            // Working out a way takes real seconds, which are minutes with time let run: she waits for it, her way kept.
            if (_dock == DockStage.Planning || _dock == DockStage.Weighing || _dock != DockStage.None && _sailCheck != null)
                return true;
            if (!Docking)
                return false;
            while (dt > 1e-5f)
            {
                float step = Mathf.Min(dt, HarbourRails.LongestStep);
                dt -= step;
                var at = InHarbour;
                var was = new CreepPoint { X = at.x, Z = at.y, Heading = _reckoned.Heading };
                CreepPoint now = was;
                if (UnderSail)
                    now = SailOn(step, was, windFrom, wind);
                else if (_dock != DockStage.MakingFast)
                    now = HarbourRails.Push(step, was, NextWish(at), ref _pace.x, ref _pace.y);
                else
                    _pace = Vector2.zero;
                _reckoned.X += now.X - was.X;
                _reckoned.Z += now.Z - was.Z;
                _reckoned.Heading = now.Heading;
                _drift = _moving = new Vector3((now.X - was.X) / step, 0f, (now.Z - was.Z) / step);
                if (!UnderSail)
                    _reckoned.Speed = Vector3.Dot(_drift, Quaternion.Euler(0f, now.Heading, 0f) * Vector3.forward);
                _speed = _reckoned.Speed;
            }
            return true;
        }

        private CreepPoint SailOn(float dt, CreepPoint at, float windFrom, float wind)
        {
            float speed = Mathf.Max(0f, _reckoned.Speed);
            if (_rails == null || _rails.Helm != _passage)
            {
                _passage.Step(_passageTime, at.X, at.Z, at.Heading, speed);
                _rails = new HarbourRails(_passage, at.X, at.Z);
            }
            float wanted = Mathf.Min(_asked ?? float.PositiveInfinity, _speeds.At(RemoteCourse.Delta(at.Heading, windFrom), wind));
            var now = _rails.Step(dt, at.Heading, wanted, _dockOut ? float.PositiveInfinity : PassageRules.Fastest(_passage.Remaining), ref speed);
            _passageTime += dt;
            _passage.Step(_passageTime, now.X, now.Z, now.Heading, speed);
            _reckoned.Speed = speed;
            return now;
        }

        // Every frame while she is frozen with her sails to come in: seen by a Captain who waits, and she may be let go any moment.
        private void StrikeFrozen()
        {
            if (!Sails.Struck || GameState.sleeping)
                return;
            if (Time.time >= _nextSecond)
            {
                _nextSecond = Time.time + 1f;
                Sails.Second(0f, 0f, false, false, StandingOrderWindState.None);
            }
            if (Sails.JobsLeft == 0)
                return;
            Crew(out int hands, out float power);
            Sails.Frame(hands, power, false);
        }

        // In her berth, frozen: no line is thrown, they are fast at once.
        private void MoorFrozen()
        {
            SetHull();
            Body.position = Top.position;
            Body.rotation = Top.rotation;
            _speed = _reckoned.Speed = 0f;
            _drift = _moving = Vector3.zero;
            _pace = Vector2.zero;
            if (_ropes.ropes.Count(r => r && r.IsMoored()) < 2)
                foreach (var line in LinesFor(Top.position, Top.rotation, _dockPlan.Berth.Starboard))
                    line.Key.MoorTo(line.Value);
            var fast = _ropes.ropes.Where(r => r && r.IsMoored()).ToList();
            if (fast.Count == 0)
                TryAnew("there is no bollard her lines reach");
            else
                IsFast(fast);
        }
    }
}
