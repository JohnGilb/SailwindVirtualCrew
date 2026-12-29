using System;

namespace SailwindVirtualCrew.Core
{
    public enum TackPhase
    {
        None,
        /// <summary>Pre-Tack orders are being carried out; the helm isn't over yet.</summary>
        Preparing,
        /// <summary>The helm is over; the sails are left as they are.</summary>
        ComingAbout,
        /// <summary>Through the wind: Post-Tack orders, until she is past close-hauled.</summary>
        Settling,
        /// <summary>Stuck head to wind: In Irons orders (backed sails) drive her astern until she has paid off.</summary>
        InIrons,
    }

    /// <summary>What a reading of the <see cref="TackSequence"/> calls for now.</summary>
    public enum TackStep
    {
        None,
        /// <summary>The sails are ready (or were waited for long enough): put the helm over.</summary>
        HelmOver,
        /// <summary>Through the wind: issue the Post-Tack orders.</summary>
        ThroughTheWind,
        /// <summary>She is round: back to the standing orders for the wind.</summary>
        Completed,
        /// <summary>She didn't come round: the same, for the side she is on, and no new try for a while.</summary>
        Failed,
        /// <summary>She is stuck head to wind: issue the In Irons orders.</summary>
        InIrons,
    }

    /// <summary>
    /// The phases of a tack with Pre-Tack, In Irons and Post-Tack standing orders (docs/TackStandingOrders.md), from readings of the
    /// apparent wind. Sides are +1 for wind on the starboard side, -1 for port; times are game seconds.
    /// </summary>
    public sealed class TackSequence
    {
        public const double PrepareSeconds = 60;
        public const double ComeAboutSeconds = 60;
        public const double SettleSeconds = 30;
        /// <summary>An angle counts once it has held this long, so a yaw or a gust doesn't end a phase.</summary>
        public const double AngleHoldSeconds = 1;
        /// <summary>After a failed tack no new sequence starts for this long, unless the Captain gives a new helm order.</summary>
        public const double RetrySeconds = 120;
        public const float ThroughDegrees = 5f;
        /// <summary>In irons, she has this long to back out of it.</summary>
        public const double IronsSeconds = 120;
        /// <summary>
        /// Slow and near head to wind, she is in irons once this long passes with no gain: neither
        /// <see cref="StallGainDegrees"/> toward the new side nor <see cref="StallGainSpeed"/> of headway.
        /// </summary>
        public const double StallSeconds = 5;
        public const float StallGainDegrees = 3f;
        public const float StallGainSpeed = 0.15f;
        /// <summary>
        /// Close-hauled counts as reached this far short of it: beating, the pilot steers just that angle and might never
        /// get past it.
        /// </summary>
        public const float CloseHauledMargin = 3f;
        /// <summary>A course this near head to wind is on neither tack.</summary>
        public const float AheadDegrees = 10f;

        private double _phaseSince;
        private double _notBefore = double.NegativeInfinity;
        private HeldLatch _angle = new HeldLatch(AngleHoldSeconds);
        private bool _stalling, _ironsTried;
        private double _stallSince;
        private float _stallAngle, _stallSpeed;

        public TackPhase Phase { get; private set; }
        /// <summary>The side the wind is bound for (+1 starboard, -1 port); 0 when not tacking.</summary>
        public int NewSide { get; private set; }
        public bool Active => Phase != TackPhase.None;
        /// <summary>The helm goes over once the sails are ready; else the caller says when (<see cref="HelmOver"/>).</summary>
        public bool HelmWaits { get; private set; }

        /// <summary>
        /// Whether turning the short way from one angle off the wind to another takes the bow through it, both at least
        /// <paramref name="clear"/> degrees off.
        /// </summary>
        public static bool IsTack(float fromAngle, float toAngle, float clear = AheadDegrees) =>
            fromAngle * toAngle < 0f
            && Math.Abs(fromAngle) >= clear && Math.Abs(toAngle) >= clear
            && Math.Abs(fromAngle) + Math.Abs(toAngle) < 180f;

        public static StandingOrderWindState PreTack(int side) =>
            side > 0 ? StandingOrderWindState.StbdPreTack : StandingOrderWindState.PortPreTack;

        public static StandingOrderWindState PostTack(int side) =>
            side > 0 ? StandingOrderWindState.StbdPostTack : StandingOrderWindState.PortPostTack;

        /// <summary>The In Irons orders of a tack that starts with the wind on <paramref name="oldSide"/>.</summary>
        public static StandingOrderWindState Irons(int oldSide) =>
            oldSide > 0 ? StandingOrderWindState.StbdInIrons : StandingOrderWindState.PortInIrons;

        /// <summary>The wind state whose orders she takes when the sequence ends; dead ahead, close-hauled on <paramref name="side"/>.</summary>
        public static StandingOrderWindState ClosingState(float? windAngle, int side)
        {
            var state = windAngle.HasValue ? StandingOrderStates.Classify(windAngle.Value) : StandingOrderWindState.None;
            return state != StandingOrderWindState.None ? state
                : side > 0 ? StandingOrderWindState.StbdClose : StandingOrderWindState.PortClose;
        }

        public bool CanBegin(double now) => !Active && now >= _notBefore;

        /// <summary>A tack onto <paramref name="newSide"/> is decided: the caller issues the Pre-Tack orders of the other side.</summary>
        /// <param name="helmWaits">False when the place of the tack is fixed: <see cref="HelmOver"/> ends the preparing.</param>
        public void Begin(int newSide, double now, bool helmWaits = true)
        {
            HelmWaits = helmWaits;
            NewSide = newSide > 0 ? 1 : -1;
            _ironsTried = false;
            Enter(TackPhase.Preparing, now);
        }

        /// <summary>The helm goes over now, ready or not.</summary>
        public void HelmOver(double now)
        {
            if (Phase == TackPhase.Preparing)
                Enter(TackPhase.ComingAbout, now);
        }

        /// <summary>The Captain gave a new helm order: a failed tack doesn't hold up the next.</summary>
        public void AllowRetry() => _notBefore = double.NegativeInfinity;

        /// <summary>Ends the sequence wherever it is.</summary>
        public void End()
        {
            Phase = TackPhase.None;
            NewSide = 0;
        }

        /// <param name="windAngle">The apparent wind angle, or null when it couldn't be read.</param>
        /// <param name="workFinished">The Pre-Tack work is off the board.</param>
        /// <param name="closeHauled">The pilot's close-hauled angle, in degrees.</param>
        /// <param name="forwardSpeed">Her speed along the bow in m/s, negative going astern.</param>
        /// <param name="canBack">There are In Irons orders to give and room to go astern. She tries it once a tack.</param>
        public TackStep Tick(double now, float? windAngle, bool workFinished, float closeHauled, float forwardSpeed = float.MaxValue,
            bool canBack = false)
        {
            float onNewSide = windAngle.HasValue ? windAngle.Value * NewSide : float.NegativeInfinity;
            double elapsed = now - _phaseSince;
            switch (Phase)
            {
                case TackPhase.Preparing:
                    if (!HelmWaits || !workFinished && elapsed < PrepareSeconds)
                        return TackStep.None;
                    Enter(TackPhase.ComingAbout, now);
                    return TackStep.HelmOver;

                case TackPhase.ComingAbout:
                    _angle.Update(onNewSide >= ThroughDegrees, now);
                    if (_angle.On)
                    {
                        Enter(TackPhase.Settling, now);
                        return TackStep.ThroughTheWind;
                    }
                    bool late = elapsed >= ComeAboutSeconds;
                    if (canBack && (Stuck(now, windAngle, onNewSide, forwardSpeed) || late && _stalling))
                        return BackOut(now);
                    return late ? Fail(now) : TackStep.None;

                case TackPhase.Settling:
                    _angle.Update(onNewSide >= closeHauled - CloseHauledMargin, now);
                    if (canBack && !_angle.On && Stuck(now, windAngle, onNewSide, forwardSpeed))
                        return BackOut(now);
                    if (!_angle.On && elapsed < SettleSeconds)
                        return TackStep.None;
                    // Out of time on the side she came from: she fell back.
                    if (!_angle.On && windAngle.HasValue && onNewSide < 0f)
                        return Fail(now);
                    End();
                    return TackStep.Completed;

                case TackPhase.InIrons:
                    // Not merely through the wind: the sails must fill when they are set again, or she falls back.
                    _angle.Update(onNewSide >= closeHauled - CloseHauledMargin, now);
                    if (_angle.On)
                    {
                        Enter(TackPhase.Settling, now);
                        return TackStep.ThroughTheWind;
                    }
                    bool sailingOff = windAngle.HasValue && onNewSide <= -closeHauled && forwardSpeed >= Core.Irons.SlowMetresPerSecond;
                    return sailingOff || elapsed >= IronsSeconds ? Fail(now) : TackStep.None;

                default:
                    return TackStep.None;
            }
        }

        // Slow, near head to wind, and no better off for a while.
        private bool Stuck(double now, float? windAngle, float onNewSide, float forwardSpeed)
        {
            if (_ironsTried || !windAngle.HasValue || Math.Abs(windAngle.Value) >= Core.Irons.NoGoDegrees
                || forwardSpeed >= Core.Irons.SlowMetresPerSecond)
            {
                _stalling = false;
                return false;
            }
            if (!_stalling || onNewSide >= _stallAngle + StallGainDegrees || forwardSpeed >= _stallSpeed + StallGainSpeed)
            {
                _stalling = true;
                _stallSince = now;
                _stallAngle = onNewSide;
                _stallSpeed = forwardSpeed;
            }
            return now - _stallSince >= StallSeconds;
        }

        private TackStep BackOut(double now)
        {
            _ironsTried = true;
            Enter(TackPhase.InIrons, now);
            return TackStep.InIrons;
        }

        private TackStep Fail(double now)
        {
            _notBefore = now + RetrySeconds;
            End();
            return TackStep.Failed;
        }

        private void Enter(TackPhase phase, double now)
        {
            Phase = phase;
            _phaseSince = now;
            _stalling = false;
            _angle = new HeldLatch(AngleHoldSeconds);
        }
    }
}
