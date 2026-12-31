using System;
using System.Linq;
using SailwindVirtualCrew.Core.Docking;

namespace SailwindVirtualCrew.Core
{
    /// <summary>How a remote vessel is moved just now (docs/Flotilla.md, Near and far).</summary>
    public enum RemoteMode
    {
        /// <summary>The game keeps her as she is: loading, sunk, or made fast.</summary>
        None,
        /// <summary>By the game's wind and water.</summary>
        Live,
        /// <summary>Frozen, and moved by reckoning: too far off, or the Captain is asleep.</summary>
        Reckoned,
        /// <summary>Still reckoned, floating on the waves, about to be let go.</summary>
        Held,
    }

    /// <summary>When she is frozen and when she is let go, without wavering at the edge.</summary>
    public static class WakeRules
    {
        public const float FreezeBeyond = 1000f, WakeWithin = 900f, HeldAtLeast = 1f;

        /// <param name="asleep">The Captain sleeps, or lets time run.</param>
        public static RemoteMode Next(RemoteMode now, double metres, bool asleep)
        {
            if (asleep || metres > FreezeBeyond) return RemoteMode.Reckoned;
            if (now == RemoteMode.Reckoned) return metres < WakeWithin ? RemoteMode.Held : RemoteMode.Reckoned;
            return now == RemoteMode.None ? RemoteMode.Held : now;
        }
    }

    /// <summary>
    /// The game marks a ship while it moves its origin, and leaves the mark on for some 24 physics steps after. One still there
    /// well after that was left behind.
    /// </summary>
    public sealed class LeftMarkWatch
    {
        /// <summary>Physics steps: fewer than there are in <see cref="WakeRules.HeldAtLeast"/>, so it is off before she is let go.</summary>
        public const int Steps = 40;
        private int _steps;

        /// <param name="busy">The game or a mod is moving her just now, or she is switched off.</param>
        /// <returns>Take it off now. Not again for as many steps.</returns>
        public bool Step(bool marked, bool busy)
        {
            if (!marked || busy)
                _steps = 0;
            else if (++_steps > Steps)
            {
                _steps = 0;
                return true;
            }
            return false;
        }
    }

    /// <summary>When a ship made fast and ordered away just drops her lines, to be reckoned from there, rather than work her way out.</summary>
    public static class CastOffRules
    {
        /// <param name="frozen">The game holds her hull still: she can't be sailed or pushed off her quay.</param>
        /// <param name="asleep">The Captain sleeps: she can't begin on a way out, and nobody sees her go.</param>
        /// <param name="goingIn">Her lines are ashore because she is coming alongside: asleep or not, she keeps them.</param>
        /// <param name="seen">In sight when the Captain last looked; it stands still while they sleep.</param>
        public static bool Slips(bool frozen, double metres, bool asleep, bool goingIn, bool seen) =>
            goingIn ? !asleep && !seen && metres >= SightRules.Lost : asleep || frozen && metres > WakeRules.FreezeBeyond;

        /// <summary>Whether she is put down outside the harbour once she has had the time to get there, rather than taken through it.</summary>
        public static bool SkipsHarbour(bool frozen, bool asleep, bool seen) => frozen && (asleep || !seen);
    }

    /// <summary>In sight or not, without wavering at the edge.</summary>
    public static class SightRules
    {
        public const float Seen = 2000f, Lost = 2300f;
        public static bool InSight(bool was, double metres) => metres <= (was ? Lost : Seen);
    }

    /// <summary>The sun clock, turned into seconds of sailing: as much for a game hour asleep as for one awake.</summary>
    public sealed class SailingClock
    {
        public const double SecondsPerHour = 125.0, MostHours = 24.0;
        /// <summary>A leap has to stand this many looks to be believed: the day and the hour don't turn over at the same instant.</summary>
        private const int Believed = 10;
        private const double Leap = 1.0;
        private double? _last;
        private int _leaps;

        public void Start(double hours)
        {
            _last = hours;
            _leaps = 0;
        }

        /// <summary>Seconds of sailing since the last look; none when the clock stands or runs back.</summary>
        public double Take(double hours)
        {
            double passed = _last.HasValue ? hours - _last.Value : 0.0;
            if ((passed < 0.0 || passed > Leap) && ++_leaps < Believed)
                return 0.0;
            Start(hours);
            return passed <= 0.0 ? 0.0 : Math.Min(passed, MostHours) * SecondsPerHour;
        }
    }

    /// <summary>How fast she sails: her own figures, and how near to them she was seen to come.</summary>
    public sealed class SpeedTable
    {
        /// <summary>Brigador was seen to make 1.3 times her laden figures with little cargo, and about as they say laden (2026-12-23).</summary>
        public const float LeastFactor = 0.5f, MostFactor = 1.4f, Unmeasured = 1f, Unknown = 1.5f;
        /// <summary>What saves before 2026-12-24 have for a ship that was never measured.</summary>
        private const float OnceUnmeasured = 0.85f;
        /// <summary>In more wind than this she is taken to be reefed (m/s).</summary>
        public const float ReefedFrom = 14f;
        private const float MeasureSeconds = 60f;

        private DockingShip _ship;

        public float Factor { get; private set; } = Unmeasured;
        public bool Known => _ship != null;

        /// <summary>Her steady speeds by wind and angle (<see cref="DockingShip.Speeds"/>).</summary>
        public void Set(float[][] speeds) => _ship = speeds == null ? null : new DockingShip { Speeds = speeds };

        /// <summary>Row by row, for the save; null when not known.</summary>
        public float[] Save() => _ship?.Speeds.SelectMany(r => r).ToArray();

        public void Load(float[] saved, float factor)
        {
            int rows = DockingShip.Winds.Length, columns = DockingShip.Angles.Length;
            if (saved == null || saved.Length != rows * columns)
                return;
            Set(Enumerable.Range(0, rows).Select(r => saved.Skip(r * columns).Take(columns).ToArray()).ToArray());
            if (factor > 0f && factor != OnceUnmeasured)
                Factor = Math.Max(LeastFactor, Math.Min(MostFactor, factor));
        }

        /// <summary>Never less than the quiet help gives her.</summary>
        /// <param name="boost">How much better the flagship is doing than her own figures (<see cref="FlagshipGauge"/>); only ever
        /// makes her faster, and with what she was seen to make never more than <see cref="MostFactor"/>.</param>
        public float At(float offWind, float wind, float boost = 1f)
        {
            boost = Math.Max(1f, boost);
            float v = _ship == null ? Unknown * boost : Math.Min(MostFactor, Factor * boost) * _ship.SteadySpeed(Math.Abs(offWind), Math.Min(wind, ReefedFrom));
            return Math.Max(AssistRules.Speed, v);
        }

        /// <summary>Her steady speed by her own figures and how near to them she was seen to come, with no floor; 0 when not known.</summary>
        public float Expected(float offWind, float wind) =>
            _ship == null ? 0f : Factor * _ship.SteadySpeed(Math.Abs(offWind), Math.Min(wind, ReefedFrom));

        /// <summary>She sails steadily, all sail drawing, at this speed.</summary>
        public void Measure(float speed, float offWind, float wind, float seconds)
        {
            float table = _ship == null ? 0f : _ship.SteadySpeed(Math.Abs(offWind), Math.Min(wind, ReefedFrom));
            if (table < 1f) return;
            float seen = Math.Max(LeastFactor, Math.Min(MostFactor, speed / table));
            Factor += (seen - Factor) * (1f - (float)Math.Exp(-seconds / MeasureSeconds));
        }
    }

    /// <summary>
    /// How much better the flagship sails than her own figures say: more wind than they allow for, gusts, all sail kept on, a
    /// good trim. Frozen followers are given the same, so the flagship doesn't leave them behind. It never slows them: the
    /// remote ships are cheated a little in their favour, never against them.
    /// </summary>
    public sealed class FlagshipGauge
    {
        public const float MostBoost = 1.3f;
        /// <summary>Her figures say less than this (m/s): nothing to measure by.</summary>
        public const float LeastExpected = 1f;
        private const float MeasureSeconds = 60f, ForgetSeconds = 120f;

        public float Boost { get; private set; } = 1f;

        /// <param name="speed">What the flagship makes (m/s).</param>
        /// <param name="expected">What her figures say she should, as <see cref="SpeedTable.Expected"/>; 0: not to be measured now
        /// (berthing, made fast, figures unknown), and what was seen is let go.</param>
        public void Update(float speed, float expected, float seconds)
        {
            if (seconds <= 0f)
                return;
            bool measured = expected >= LeastExpected;
            float seen = measured ? Math.Max(1f, Math.Min(MostBoost, speed / expected)) : 1f;
            Boost += (seen - Boost) * (1f - (float)Math.Exp(-seconds / (measured ? MeasureSeconds : ForgetSeconds)));
        }

        public void Reset() => Boost = 1f;
    }

    /// <summary>Where a frozen ship is, and how she goes on: she turns, gathers way and loses it, as she would sailing.</summary>
    public sealed class Reckoning
    {
        /// <summary>No step longer than this (seconds): a fast clock can't carry her over a reef.</summary>
        public const float LongestStep = 1f;
        private const float GatherSeconds = 25f, CoastSeconds = 15f;

        /// <summary>Metres east and north of a fixed place; doubles, as each step is small and the sea is wide.</summary>
        public double X, Z;
        public float Heading, Speed;

        /// <param name="steer">The compass heading to come to.</param>
        /// <param name="wanted">m/s; infinite: all she can sail; 0: her sails are in.</param>
        /// <param name="boost">The flagship's <see cref="FlagshipGauge.Boost"/> when she follows; 1 otherwise.</param>
        public void Step(float dt, float steer, float wanted, float windFrom, float wind, SpeedTable speeds, float boost = 1f)
        {
            float most = AssistRules.TurnRate * dt;
            Heading = RemoteCourse.Compass(Heading + Math.Max(-most, Math.Min(most, RemoteCourse.Delta(Heading, steer))));
            float goal = wanted <= 0f ? 0f : Math.Min(wanted, speeds.At(RemoteCourse.Delta(Heading, windFrom), wind, boost));
            Speed += (goal - Speed) * (1f - (float)Math.Exp(-dt / (goal < Speed ? CoastSeconds : GatherSeconds)));
            X += SeaRules.Sin(Heading) * Speed * dt;
            Z += SeaRules.Cos(Heading) * Speed * dt;
        }
    }

    /// <summary>Time that is made up all at once: where another ship was, so many seconds ago.</summary>
    public static class Hindsight
    {
        public static SeaShip Of(SeaShip ship, float secondsAgo)
        {
            ship.X -= ship.VelocityX * secondsAgo;
            ship.Z -= ship.VelocityZ * secondsAgo;
            return ship;
        }

        /// <summary>The spacing that puts the station where it was then.</summary>
        public static float Spacing(float spacing, int place, float flagshipSpeed, float secondsAgo) =>
            spacing + flagshipSpeed * secondsAgo / Math.Max(1, place);
    }

    /// <summary>The flagship is out of sight: on along the track to where it was last seen, and no further.</summary>
    public sealed class LostTrail
    {
        private const float There = 60f, OffTrack = 250f, SameWater = 50f;
        private readonly FollowTrack _track;
        private float _at = -1f;

        /// <param name="track">The flagship's track up to then; kept as it is now.</param>
        public LostTrail(FollowTrack track)
        {
            _track = track.Copy();
            _track.At(_track.Sailed, 0f, out float x, out float z);
            X = x;
            Z = z;
        }

        public LostTrail(float x, float z)
        {
            _track = new FollowTrack();
            X = x;
            Z = z;
        }

        /// <summary>Where the flagship was last seen.</summary>
        public float X { get; }
        public float Z { get; }
        public float Steer { get; private set; }
        public bool Arrived { get; private set; }

        public void Update(SeaShip me)
        {
            Arrived |= SeaRules.Far(X - me.X, Z - me.Z) < There;
            float x = X, z = Z;
            if (_track.Count > 1)
            {
                float at = _track.Nearest(me.X, me.Z, _at < 0f ? 0f : _at - 20f, _at < 0f ? float.MaxValue : _at + 60f, out float off);
                // Joining it where the flagship came back over its own track, the way back is the one to take.
                _at = off >= OffTrack ? -1f : _at < 0f ? _track.Latest(me.X, me.Z, off + SameWater) : at;
                if (_at >= 0f)
                    _track.At(Math.Min(_track.Sailed, _at + Math.Max(40f, 10f * me.Speed)), 0f, out x, out z);
            }
            Steer = SeaRules.Bearing(x - me.X, z - me.Z);
        }
    }

    /// <summary>What is kept of a ship under orders beside the orders, as saved with her record. Places are the game's own, not shifted.</summary>
    [Serializable]
    public class FlotillaStateSaveData
    {
        /// <summary>m/s when last looked at.</summary>
        public float speed;
        /// <summary>Her steady speeds (<see cref="SpeedTable.Save"/>); null: not worked out.</summary>
        public float[] speeds;
        public float speedFactor;
        /// <summary>When she lost the flagship, game hours, and where it was last seen; 0: she hasn't.</summary>
        public double lostAtHours;
        public float lostX, lostZ;
        /// <summary>When and where the Captain last saw her, and under what orders; 0: never.</summary>
        public double seenAtHours;
        public float seenX, seenZ;
        public string seenOrder;
        public FlotillaOrderKind seenKind;
        public string seenPlace;
        /// <summary>What happened to her since, to tell the Captain; null: nothing.</summary>
        public string news;

        /// <summary>What is kept when the Captain boards her: how she sails, as it takes a while under way near the flagship to learn.</summary>
        public FlotillaStateSaveData Boarded() => new FlotillaStateSaveData { speeds = speeds, speedFactor = speedFactor };
    }
}
