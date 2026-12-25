using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace SailwindVirtualCrew
{
    // The navigator's saved records (architecture step 6: model in the core). They keep the SailwindVirtualCrew
    // namespace and the plugin forwards them here, because pre-step-8 binary saves name them in the plugin assembly.

    [Serializable]
    public class NavigatorMapCoordinateAverageSaveData
    {
        public float latitudeSum;
        public int latitudeCount;
        public float longitudeSum;
        public int longitudeCount;

        public bool HasLatitude => latitudeCount > 0;
        public bool HasLongitude => longitudeCount > 0;
        public bool HasPosition => HasLatitude && HasLongitude;
        public float Latitude => HasLatitude ? latitudeSum / latitudeCount : 0f;
        public float Longitude => HasLongitude ? longitudeSum / longitudeCount : 0f;
    }

    [Serializable]
    public class NavigatorShipLogEntrySaveData : NavigatorMapCoordinateAverageSaveData
    {
        // A sight session's day (a night's is the day it began on); in entries from before sessions, the local day
        // whose readings around noon it averages.
        public int localDay;
        // The session (SightSessionLog): its name, and what the name is made of. Null, false and 0 before sessions.
        [OptionalField] public string name;
        [OptionalField] public bool night;
        [OptionalField] public int number;
        // One of the session's readings was taken near local noon (NavigationRules.NoonOfEachDay).
        [OptionalField] public bool noon;
        // A latitude or longitude alone: the other coordinate as the navigator reckoned it, if they had any idea.
        [OptionalField] public bool hasReckoned;
        [OptionalField] public float reckoned;
        // Game hours (day * 24 + global hour) of the latest reading in the day's average; 0 in entries from before
        // the field existed, which read as local noon of their day (NavigationRules.FixHours).
        [OptionalField] public double lastReadingHours;
        // The navigator gives it to the nearest this many minutes; 0: 15, as with our instruments.
        [OptionalField] public int dialMinutes;

        // The session's lines, when it has any but latitudes and longitudes: the newest last. Never changed once made.
        [OptionalField] public List<SightMarkSaveData> marks;
        // Api.SightShape: what they make.
        [OptionalField] public int shape;

        public bool HasMarks => marks != null && marks.Count > 0;

        public NavigatorShipLogEntrySaveData Clone() => (NavigatorShipLogEntrySaveData)MemberwiseClone();
    }

    [Serializable]
    public class NavigatorIslandMapEntrySaveData : NavigatorMapCoordinateAverageSaveData
    {
        public string key;
        public string name;
        // Each sight, newest first (docs/ScrambledSeasCharting.md 5.4); null in saves from before, which load the
        // sums above as one old sight. The sums are still written (as the weighted mean, count 1) for older builds.
        [OptionalField] public List<NavigatorIslandSightSaveData> sights;
    }

    [Serializable]
    public class NavigatorIslandSightSaveData
    {
        public int day;
        public double hours;
        public bool hasLatitude;
        public float latitude;
        public bool hasLongitude;
        public float longitude;
        public string navigator;
        public int claimedIntelligence;
        public string method;
        /// <summary>The session it came from; null for one from before sessions, or not from an instrument.</summary>
        [OptionalField] public string session;
        /// <summary>The sight's own error bound in degrees (a reckoned sight's, from its run); 0: from <see cref="claimedIntelligence"/>.</summary>
        [OptionalField] public float errorDegrees;
        /// <summary>Given to the nearest this many minutes; 0: 15, as with our instruments.</summary>
        [OptionalField] public int dialMinutes;
    }

    /// <summary>
    /// One trader-board entry the navigator copied (docs/ScrambledSeasCharting.md 5.1): what the board said about a
    /// destination from an origin port, exactly as Scrambled Seas showed it. Also a lookout's compass bearing on an
    /// island in sight from port (<c>source</c> "Lookout"), which names its islands by key, since either may have no port.
    /// </summary>
    [Serializable]
    public class BoardSightingSaveData
    {
        /// <summary>Port indexes; -1 for an island with no port (lookout bearings).</summary>
        public int originPort;
        public int destinationPort;
        /// <summary>The real names, even of an island the Captain has never visited (charts show those as "???").</summary>
        public string originName;
        public string destinationName;
        /// <summary>Island keys (LookoutVisibility.GetIslandKey); set by lookout bearings, null for board entries.</summary>
        public string originIsland;
        public string destinationIsland;
        public int day;
        /// <summary>"Board" (copied by the navigator), "CaptainNotes" (the Captain read it) or "Lookout" (a bearing taken from port).</summary>
        public string source;
        /// <summary>The furthest the destination can lie, in chart miles (land is out of sight beyond it); 0: no limit.</summary>
        public float maxMiles;
        /// <summary>Who called the bearing (lookout bearings).</summary>
        public string observer;
        /// <summary>Miles as displayed; -1 when hidden.</summary>
        public int miles = -1;
        /// <summary>"None", "Heading" or "Coords": the Scrambled Seas hint when copied.</summary>
        public string hint;
        public int sector;
        public int sectors;
        public float latitude;
        public float longitude;
        public int decimals;
        /// <summary>Metres per displayed mile when copied (the game's 0.514444 / initial timescale).</summary>
        public float metresPerMile;
    }

    [Serializable]
    public class NavigatorFixSaveData
    {
        public bool hasLatitude;
        public float latitude;
        public bool hasLongitude;
        public float longitude;
        // Game hours (day * 24 + global hour) each coordinate was read; 0 in saves from before they were kept.
        [OptionalField] public double latitudeHours;
        [OptionalField] public double longitudeHours;
        // How far (degrees) each coordinate may be off, by its taker's claimed Intelligence (NavigationRules.FixErrorDegrees);
        // errorsKnown is false in saves from before they were kept.
        [OptionalField] public bool errorsKnown;
        [OptionalField] public float latitudeErrorDegrees;
        [OptionalField] public float longitudeErrorDegrees;
    }
}
