using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew
{
    // Sight sessions (docs/CrewApi.md, "Sessions: what makes a fix"): the position readings that make one fix. JSON only.

    /// <summary>
    /// A reading that is neither a latitude nor a longitude: the line it puts the ship on. A bearing or distance is kept
    /// by its target. Anything else, being a mod's function, by a point on it and how the reading changes there, worked
    /// out again with each reading while the function is at hand.
    /// </summary>
    [Serializable]
    public class SightLineSaveData
    {
        /// <summary>Api.MeasurementKind: 2 bearing, 3 distance, 4 other.</summary>
        public int kind;
        /// <summary>As the navigator read it, in its own units.</summary>
        public double read;
        public double wrapsAt;
        public double targetLatitude;
        public double targetLongitude;
        /// <summary>How far off the navigator may have the target (degrees, each axis).</summary>
        public double placeError;
        public bool hasPoint;
        public double pointLatitude;
        public double pointLongitude;
        /// <summary>How fast the reading changes to the north and the east, in its own units a degree.</summary>
        public double slopeNorth;
        public double slopeEast;
        /// <summary>The mod's function (latitude, longitude), until the game is closed.</summary>
        [NonSerialized] internal Func<double, double, double> at;
    }

    /// <summary>
    /// A line of position as the navigator draws it: those that run together merged into one, moved along with the ship
    /// to the fix. Where it passes nearest the fix, and which way it runs there; and for a bearing or a distance the
    /// place it was taken to.
    /// </summary>
    [Serializable]
    public class SightMarkSaveData
    {
        public float latitude;
        public float longitude;
        /// <summary>Which way it runs, degrees from true north, 0 to 180.</summary>
        public float direction;
        /// <summary>Api.MeasurementKind: 2, a line from the target; 3, a circle round it; else straight.</summary>
        public int kind;
        public float targetLatitude;
        public float targetLongitude;
    }

    /// <summary>One position reading in a session, as the navigator read it.</summary>
    [Serializable]
    public class SightReadingSaveData
    {
        /// <summary>Game hours (day * 24 + global hour) when it was taken.</summary>
        public double hours;
        /// <summary>The instrument, as Instrument.Label has it.</summary>
        public string method;
        public bool hasLatitude;
        public float latitude;
        public bool hasLongitude;
        public float longitude;
        /// <summary>The taker's advertised Intelligence when it was taken.</summary>
        public int claimedIntelligence;
        /// <summary>The instrument's id; null from before it was kept, when only ours were.</summary>
        [System.Runtime.Serialization.OptionalField] public string instrument;
        /// <summary>What a mod's instrument measured, as the mod names it; null for ours.</summary>
        [System.Runtime.Serialization.OptionalField] public string measured;
        /// <summary>How finely a mod's instrument read it (degrees, or the line's own units); 0 for ours.</summary>
        [System.Runtime.Serialization.OptionalField] public double precision;
        /// <summary>Neither a latitude nor a longitude; else null.</summary>
        [System.Runtime.Serialization.OptionalField] public SightLineSaveData line;
    }

    [Serializable]
    public class SightSessionSaveData
    {
        /// <summary>"D125-Day-1": given when it starts, and kept.</summary>
        public string name;
        /// <summary>The day in the name: a night belongs to the day it began on.</summary>
        public int day;
        public bool night;
        public int number;
        public double startHours;
        public string vessel;
        public bool moored;
        public string navigator;
        /// <summary>One of its readings was taken near local noon (what puts a sight taken in port on the track).</summary>
        public bool noon;
        public List<SightReadingSaveData> readings = new List<SightReadingSaveData>();
    }

    /// <summary>The open session, if any, and the last name given, so the next one's number follows it.</summary>
    [Serializable]
    public class SightSessionsSaveData
    {
        public SightSessionSaveData open;
        public int lastDay;
        public bool lastNight;
        /// <summary>0: none given yet.</summary>
        public int lastNumber;
    }
}
