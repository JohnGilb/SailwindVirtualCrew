using System;
using System.Globalization;

namespace SailwindVirtualCrew.Api
{
    // The API's clocks (docs/CrewApi.md, "Time"). Every duration the API takes or gives names its clock in its type,
    // and there is no implicit conversion between them: their ratios change while the game runs (sleep's time warp
    // speeds world time up; the game's own clock has its own time scale).
    //
    //  - GameSeconds: world time. Stops when the game is paused, speeds up while the player sleeps. Work in the
    //    world runs on it: work stages, walking time-outs, triggers' sustain.
    //  - GameHours: the game's clock (Sun.globalTime, as days * 24 + hours). Schedules and "noon" run on it.
    //  - RealSeconds: play time. Real seconds, but only while the game runs: stops when paused, not sped up by
    //    sleep. Watchdogs and pacing for the player run on it: alert and hold time-outs, spacing between lines.

    /// <summary>World time, in seconds: paused with the game, sped up by sleep's time warp.</summary>
    public struct GameSeconds : IEquatable<GameSeconds>, IComparable<GameSeconds>
    {
        public readonly double Value;
        public GameSeconds(double value) { Value = value; }

        /// <summary>Now, on this clock (0 when Virtual Crew isn't running).</summary>
        public static GameSeconds Now => new GameSeconds(ApiClock.GameSeconds());
        public static readonly GameSeconds Zero = new GameSeconds(0);

        public static GameSeconds operator +(GameSeconds a, GameSeconds b) => new GameSeconds(a.Value + b.Value);
        public static GameSeconds operator -(GameSeconds a, GameSeconds b) => new GameSeconds(a.Value - b.Value);
        public static GameSeconds operator *(GameSeconds a, double k) => new GameSeconds(a.Value * k);
        public static bool operator <(GameSeconds a, GameSeconds b) => a.Value < b.Value;
        public static bool operator >(GameSeconds a, GameSeconds b) => a.Value > b.Value;
        public static bool operator <=(GameSeconds a, GameSeconds b) => a.Value <= b.Value;
        public static bool operator >=(GameSeconds a, GameSeconds b) => a.Value >= b.Value;
        public static bool operator ==(GameSeconds a, GameSeconds b) => a.Value == b.Value;
        public static bool operator !=(GameSeconds a, GameSeconds b) => a.Value != b.Value;

        public bool Equals(GameSeconds other) => Value == other.Value;
        public override bool Equals(object obj) => obj is GameSeconds other && Equals(other);
        public override int GetHashCode() => Value.GetHashCode();
        public int CompareTo(GameSeconds other) => Value.CompareTo(other.Value);
        public override string ToString() => Value.ToString("0.##", CultureInfo.InvariantCulture) + " game s";
    }

    /// <summary>The game's clock, in hours: days * 24 + the hour of the day.</summary>
    public struct GameHours : IEquatable<GameHours>, IComparable<GameHours>
    {
        public readonly double Value;
        public GameHours(double value) { Value = value; }

        /// <summary>Now, on this clock (0 when Virtual Crew isn't running).</summary>
        public static GameHours Now => new GameHours(ApiClock.GameHours());
        public static readonly GameHours Zero = new GameHours(0);

        /// <summary>The hour of the day, 0 to 24.</summary>
        public double HourOfDay => ((Value % 24.0) + 24.0) % 24.0;

        public static GameHours operator +(GameHours a, GameHours b) => new GameHours(a.Value + b.Value);
        public static GameHours operator -(GameHours a, GameHours b) => new GameHours(a.Value - b.Value);
        public static GameHours operator *(GameHours a, double k) => new GameHours(a.Value * k);
        public static bool operator <(GameHours a, GameHours b) => a.Value < b.Value;
        public static bool operator >(GameHours a, GameHours b) => a.Value > b.Value;
        public static bool operator <=(GameHours a, GameHours b) => a.Value <= b.Value;
        public static bool operator >=(GameHours a, GameHours b) => a.Value >= b.Value;
        public static bool operator ==(GameHours a, GameHours b) => a.Value == b.Value;
        public static bool operator !=(GameHours a, GameHours b) => a.Value != b.Value;

        public bool Equals(GameHours other) => Value == other.Value;
        public override bool Equals(object obj) => obj is GameHours other && Equals(other);
        public override int GetHashCode() => Value.GetHashCode();
        public int CompareTo(GameHours other) => Value.CompareTo(other.Value);
        public override string ToString() => Value.ToString("0.###", CultureInfo.InvariantCulture) + " game h";
    }

    /// <summary>Play time, in seconds: real time that stops while the game is paused and isn't sped up by sleep.</summary>
    public struct RealSeconds : IEquatable<RealSeconds>, IComparable<RealSeconds>
    {
        public readonly double Value;
        public RealSeconds(double value) { Value = value; }

        /// <summary>Now, on this clock (0 when Virtual Crew isn't running).</summary>
        public static RealSeconds Now => new RealSeconds(ApiClock.RealSeconds());
        public static readonly RealSeconds Zero = new RealSeconds(0);
        public static RealSeconds FromMinutes(double minutes) => new RealSeconds(minutes * 60.0);

        public static RealSeconds operator +(RealSeconds a, RealSeconds b) => new RealSeconds(a.Value + b.Value);
        public static RealSeconds operator -(RealSeconds a, RealSeconds b) => new RealSeconds(a.Value - b.Value);
        public static RealSeconds operator *(RealSeconds a, double k) => new RealSeconds(a.Value * k);
        public static bool operator <(RealSeconds a, RealSeconds b) => a.Value < b.Value;
        public static bool operator >(RealSeconds a, RealSeconds b) => a.Value > b.Value;
        public static bool operator <=(RealSeconds a, RealSeconds b) => a.Value <= b.Value;
        public static bool operator >=(RealSeconds a, RealSeconds b) => a.Value >= b.Value;
        public static bool operator ==(RealSeconds a, RealSeconds b) => a.Value == b.Value;
        public static bool operator !=(RealSeconds a, RealSeconds b) => a.Value != b.Value;

        public bool Equals(RealSeconds other) => Value == other.Value;
        public override bool Equals(object obj) => obj is RealSeconds other && Equals(other);
        public override int GetHashCode() => Value.GetHashCode();
        public int CompareTo(RealSeconds other) => Value.CompareTo(other.Value);
        public override string ToString() => Value.ToString("0.##", CultureInfo.InvariantCulture) + " play s";
    }

    /// <summary>Where the clock types read "now": the running core's clock, or zero before there is one.</summary>
    internal static class ApiClock
    {
        internal static Core.IGameClock Source;

        internal static double GameSeconds() => Source?.WorldSeconds ?? 0.0;
        internal static double GameHours() => Source?.GameHours ?? 0.0;
        internal static double RealSeconds() => Source?.PlaySeconds ?? 0.0;
    }
}
