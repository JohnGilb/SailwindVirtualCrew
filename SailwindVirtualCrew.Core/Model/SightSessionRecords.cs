using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew
{
    // Sight sessions (docs/CrewApi.md, "Sessions: what makes a fix"): the position readings that make one fix. JSON only.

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
        /// <summary>How finely a mod's instrument read it (degrees); 0 for ours.</summary>
        [System.Runtime.Serialization.OptionalField] public double precision;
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
