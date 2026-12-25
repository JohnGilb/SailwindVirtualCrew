using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew
{
    // Dead reckoning (docs/DeadReckoning.md): the navigator's chains of chip-log legs, and how a map drew them. JSON only.

    /// <summary>How much of the dead reckoning a map shows.</summary>
    public enum NavigatorMapReckoning
    {
        None,
        ThreeDays,
        TenDays,
        ThirtyDays,
    }

    /// <summary>One chip log reading's worth of reckoning: a speed held on a compass point for a stretch of time.</summary>
    [Serializable]
    public class DeadReckoningLegSaveData
    {
        /// <summary>Game hours (day * 24 + global hour) the leg runs from and to.</summary>
        public double startHours;
        public double endHours;
        /// <summary>The ship's head, 0..31 (0 north, clockwise, 11.25° a point).</summary>
        public int point;
        /// <summary>Knots as read off the chip log (with the navigator's error).</summary>
        public float knots;
        /// <summary>Who heaved the log.</summary>
        public string navigator;
    }

    /// <summary>
    /// A run of legs from one anchor (a fix, or an island the ship left) to the next. Its positions are the anchor
    /// plus the legs: absolute when the anchor has a latitude and longitude, else known only relative to the island.
    /// </summary>
    [Serializable]
    public class DeadReckoningChainSaveData
    {
        public int id;
        /// <summary>The vessel it was reckoned on (VirtualCrewManager.CurrentVesselKey).</summary>
        public string vessel;
        /// <summary>When the chain starts: the fix's time, or when the ship cast off from the island.</summary>
        public double startHours;
        /// <summary>The island it started from (its island key), or null for a fix.</summary>
        public string anchorIsland;
        /// <summary>The anchor's latitude and longitude are known (a fix, or a charted island).</summary>
        public bool anchorAbsolute;
        public float anchorLatitude;
        public float anchorLongitude;
        /// <summary>
        /// <see cref="anchorErrorDegrees"/> was recorded (false on chains from before it was kept: their reckoned sights
        /// keep the old, loose trust).
        /// </summary>
        [System.Runtime.Serialization.OptionalField] public bool anchorErrorKnown;
        /// <summary>How far (degrees, either axis) the anchor's position may be off: the fix's or the charted island's trust.</summary>
        [System.Runtime.Serialization.OptionalField] public float anchorErrorDegrees;
        /// <summary>
        /// Its anchor is the reckoning before it, put right by a latitude, longitude or line alone: a position newer than
        /// the last fix, before any leg.
        /// </summary>
        [System.Runtime.Serialization.OptionalField] public bool corrected;
        /// <summary>A newer anchor (or a change of vessel) has ended it.</summary>
        public bool closed;
        public List<DeadReckoningLegSaveData> legs = new List<DeadReckoningLegSaveData>();
    }

    /// <summary>The dead reckoning the navigators keep as one team: it follows the Captain across vessels.</summary>
    [Serializable]
    public class DeadReckoningSaveData
    {
        public List<DeadReckoningChainSaveData> chains = new List<DeadReckoningChainSaveData>();
        public int nextId = 1;
        /// <summary>Moored or anchored at this island (key): the next chain starts here when the ship casts off.</summary>
        public string pendingIsland;
        /// <summary>
        /// The first chip reading since the open chain's last leg that had no compass to go with it (game hours), 0
        /// when none: the reckoning has been blind since.
        /// </summary>
        public double noCompassSince;
    }

    /// <summary>
    /// A chain as it was drawn on a map: where it starts on that map and its segments (runs of legs on one point), so
    /// the map shows it as drawn rather than as now known.
    /// </summary>
    [Serializable]
    public class NavigatorMapDrawnReckoning
    {
        public int chainId;
        /// <summary>Drawn from the sketch's reference island at the chart's centre, not from a latitude and longitude.</summary>
        public bool sketch;
        /// <summary>Where it starts (not a sketch).</summary>
        public float latitude;
        public float longitude;
        /// <summary>Each segment's end as degrees east, then north, of the start: [e0, n0, e1, n1, ...].</summary>
        public float[] points = new float[0];
        /// <summary>
        /// The legs' ends inside the segments, marked across the line so every chip reading shows: [e0, n0, ...] as
        /// <see cref="points"/>, in order. Empty on chains drawn before the marks were kept.
        /// </summary>
        public float[] ticks = new float[0];
        /// <summary>How many of <see cref="ticks"/> fall in each segment (one entry per segment).</summary>
        public int[] tickCounts = new int[0];
        /// <summary>
        /// Game hours each drawn point (segment end or leg mark) was reckoned to, in any order: how many readings fall
        /// between two track days. Empty on chains drawn before it was kept.
        /// </summary>
        [System.Runtime.Serialization.OptionalField] public double[] pointHours = new double[0];
        /// <summary>The chain's legs up to this time are drawn.</summary>
        public double throughHours;
    }
}
