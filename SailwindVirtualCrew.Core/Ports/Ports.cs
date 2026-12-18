using System;

namespace SailwindVirtualCrew.Core
{
    // Ports: what the core needs from the game, implemented by adapters in the plugin and by fakes in tests.
    // More arrive as services move into the core (boat world, winch driver, crew movement, save store).

    public interface IGameClock
    {
        /// <summary>The game's clock in hours: days * 24 + Sun.globalTime, so it keeps increasing across days.</summary>
        double GameHours { get; }
        /// <summary>Real seconds since the game started (unaffected by time scale or pause).</summary>
        double RealSeconds { get; }
        /// <summary>World time in seconds (Unity's scaled time): stops when paused, sped up by sleep's time warp.</summary>
        double WorldSeconds { get; }
        /// <summary>Play time in seconds: real time that stops while the game is paused (the plugin's PlayClock).</summary>
        double PlaySeconds { get; }
    }

    public interface IRandom
    {
        /// <summary>Uniform in [0, 1).</summary>
        double NextDouble();
        /// <summary>Uniform in [minInclusive, maxExclusive).</summary>
        int Next(int minInclusive, int maxExclusive);
    }

    /// <summary>System.Random behind <see cref="IRandom"/>; seed it for reproducible tests and replays.</summary>
    public sealed class SystemRandom : IRandom
    {
        private readonly Random _random;
        public SystemRandom(int? seed = null) { _random = seed.HasValue ? new Random(seed.Value) : new Random(); }
        public double NextDouble() => _random.NextDouble();
        public int Next(int minInclusive, int maxExclusive) => _random.Next(minInclusive, maxExclusive);
    }

    /// <summary>A clock set by hand, for tests and replays.</summary>
    public sealed class ManualClock : IGameClock
    {
        public double GameHours { get; set; }
        public double RealSeconds { get; set; }
        public double WorldSeconds { get; set; }
        public double PlaySeconds { get; set; }
    }
}
