using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>One piece of sail work for a hand aboard a remote vessel (docs/Flotilla.md). Nobody is seen doing it.</summary>
    internal abstract class RemoteSailJob
    {
        /// <summary>The walk to the winch.</summary>
        private const float WalkSeconds = 3f;
        private const float TimeoutSeconds = 90f;

        private float _startAt, _startedAt;
        private bool _begun;

        internal bool UnderWay { get; private set; }
        /// <summary>The winches it works; no two jobs under way share one.</summary>
        internal abstract IEnumerable<GPButtonRopeWinch> Winches { get; }
        protected float Power { get; private set; }

        internal void Give(float power)
        {
            UnderWay = true;
            Power = power;
            _startAt = Time.time + WalkSeconds;
        }

        /// <summary>Every frame once given to a hand. True when it is over.</summary>
        internal bool Frame()
        {
            if (Time.time < _startAt)
                return false;
            if (!_begun)
            {
                _begun = true;
                _startedAt = Time.time;
                Begin();
            }
            if (!Work(Time.deltaTime) && Time.time - _startedAt < TimeoutSeconds)
                return false;
            End();
            return true;
        }

        /// <summary>Done, or called off: the winches are let go.</summary>
        internal void End()
        {
            foreach (var winch in Winches)
                RemoteWinches.Release(winch);
        }

        protected virtual void Begin() { }

        /// <summary>True when done.</summary>
        protected abstract bool Work(float dt);
    }

    /// <summary>A halyard, a sheet, or the two sheets of one sail together.</summary>
    internal sealed class RemoteRopeJob : RemoteSailJob
    {
        private readonly WinchTarget[] _targets;

        internal RemoteRopeJob(params WinchTarget[] targets) => _targets = targets;

        internal override IEnumerable<GPButtonRopeWinch> Winches => _targets.Select(t => t.Winch);

        protected override void Begin()
        {
            foreach (var target in _targets)
            {
                target.MaxPower = Power;
                target.RecordStart();
                RemoteWinches.Work(target);
            }
        }

        protected override bool Work(float dt) => _targets.Any(t => !t.Winch || !t.Winch.rope) || WinchTarget.AllSettled(_targets);
    }

    /// <summary>
    /// A lateen's yard pitch and sheet ease (Breathing Lateens). A strong hand cranks faster, as on the flagship
    /// (<see cref="LateenWorkTask"/>).
    /// </summary>
    internal class RemoteYardJob : RemoteSailJob
    {
        protected readonly LateenTrim Trim;
        protected readonly GPButtonRopeWinch Halyard;
        private readonly float? _pitch, _ease;

        internal RemoteYardJob(SimpleSail sail, LateenTrim trim, float? pitch, float? ease)
        {
            Trim = trim;
            Halyard = sail.getHalyardWinch();
            _pitch = pitch;
            _ease = ease;
        }

        internal override IEnumerable<GPButtonRopeWinch> Winches => new[] { Halyard };

        protected float Crank(float now, float target, float dt) => Mathf.MoveTowards(now, target, (0.03f + 0.012f * Power / 5f) * dt);

        protected override bool Work(float dt)
        {
            if (Trim.IsDipping)
                return false;
            if (_pitch.HasValue) Trim.YardPitch = Crank(Trim.YardPitch, _pitch.Value, dt);
            if (_ease.HasValue) Trim.SheetEase = Crank(Trim.SheetEase, _ease.Value, dt);
            return (!_pitch.HasValue || Mathf.Abs(Trim.YardPitch - _pitch.Value) < 1e-3f)
                && (!_ease.HasValue || Mathf.Abs(Trim.SheetEase - _ease.Value) < 1e-3f);
        }
    }

    /// <summary>A lateen's yard taken across the mast: half the sail in, the yard lined up with the mast, then the dip. The next plan sets the sail again.</summary>
    internal sealed class RemoteDipJob : RemoteYardJob
    {
        private readonly Sail _sail;
        private bool _reefing, _reefed, _started;

        internal RemoteDipJob(SimpleSail sail, LateenTrim trim) : base(sail, trim, null, null) => _sail = sail.getRealSail();

        protected override bool Work(float dt)
        {
            if (_started)
                return !Trim.IsDipping;
            if (!_reefed)
            {
                if (_sail.currentUnroll > 0.5f)
                {
                    if (!_reefing)
                        RemoteWinches.Work(new WinchTarget(Halyard, LateenWorkTask.DipReef) { MaxPower = Power });
                    _reefing = true;
                    return false;
                }
                RemoteWinches.Release(Halyard);
                _reefed = true;
            }
            if (Trim.CanDipNow(out _))
                _started = Trim.TryStartDip(out _);
            else
                Trim.YardPitch = Crank(Trim.YardPitch, Trim.PitchToAlignWithMast(), dt);
            return false;
        }
    }
}
