using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew
{
    // Navigator maps (docs/NavigatorMaps.md): the saved records of the map items the navigator drew, and the voyage
    // track and last port they read. JSON only (the save has been JSON since step 8), so no binary forwarding.

    /// <summary>Which charted islands get a name on a map.</summary>
    public enum NavigatorMapNames
    {
        /// <summary>The regional capitals (hub ports), or the configured list.</summary>
        MajorPorts,
        /// <summary>Every island with a port trader.</summary>
        AllPorts,
        /// <summary>Every charted island, with its name where one is known.</summary>
        AllLand,
    }

    /// <summary>How much of the voyage track a map shows.</summary>
    public enum NavigatorMapHistory
    {
        SinceLastPort,
        TenDays,
        ThirtyDays,
        AllTime,
    }

    public enum NavigatorMapGrid
    {
        None,
        OneDegree,
        QuarterDegree,
    }

    /// <summary>How much paper a map is drawn on (docs/NavigatorMaps.md 2.2): the game's map item, or one scaled up or down.</summary>
    public enum NavigatorMapPaper
    {
        /// <summary>The game's own map sheet.</summary>
        Typical,
        /// <summary>Half as wide and tall again.</summary>
        Larger,
        /// <summary>Twice as wide and tall.</summary>
        Huge,
        /// <summary>Three quarters as wide and tall. (Saved as numbers: new sizes go at the end.)</summary>
        Small,
        /// <summary>Half as wide and tall.</summary>
        Tiny,
    }

    /// <summary>What kind of chart (docs/NavigatorMaps.md 12): a navigation chart, or the depths round one island.</summary>
    public enum NavigatorMapKind
    {
        /// <summary>The navigation chart: islands, track, reckoning, framed by the Captain. Every map from before kinds.</summary>
        Navigation,
        /// <summary>A Single Island Depth Chart, drawn from the island's survey for one vessel, tide and wind.</summary>
        IslandDepth,
        /// <summary>A docking chart: the way in or out the First Officer has ordered, drawn by them (docs/DockingChart.md).</summary>
        Docking,
    }

    /// <summary>The tide a depth chart is drawn at (Simple Tides; without it the chart is at mean sea level).</summary>
    public enum DepthChartTide
    {
        Low,
        Mid,
        High,
    }

    /// <summary>The wind a depth chart allows for: how deep the wave troughs reach below the tide.</summary>
    public enum DepthChartWind
    {
        Light,
        Moderate,
        Strong,
        Storm,
    }

    /// <summary>What the player asked for when commissioning the map.</summary>
    [Serializable]
    public class NavigatorMapSettings
    {
        /// <summary>The sheet's size; Typical for maps from before it.</summary>
        public NavigatorMapPaper paper = NavigatorMapPaper.Typical;
        /// <summary>Navigation for maps from before depth charts.</summary>
        public NavigatorMapKind kind = NavigatorMapKind.Navigation;
        /// <summary>Depth charts: the tide drawn at (Low when Simple Tides is installed; ignored without it).</summary>
        public DepthChartTide tide = DepthChartTide.Low;
        /// <summary>Depth charts: the wind allowed for in the grounding hazard.</summary>
        public DepthChartWind wind = DepthChartWind.Moderate;
        public bool islands = true;
        public bool coastlines = true;
        public NavigatorMapNames names = NavigatorMapNames.AllPorts;
        public bool track = true;
        public NavigatorMapHistory history = NavigatorMapHistory.TenDays;
        public bool keepCurrent = true;
        public NavigatorMapGrid grid = NavigatorMapGrid.OneDegree;
        /// <summary>Pencil in the islands known only from trader boards (Scrambled Seas; docs/ScrambledSeasCharting.md 7).</summary>
        public bool speculative = true;
        /// <summary>
        /// How much dead reckoning to draw (docs/DeadReckoning.md 4). None for maps from before it; the commission
        /// dialog offers three days first.
        /// </summary>
        public NavigatorMapReckoning reckoning = NavigatorMapReckoning.None;

        public NavigatorMapSettings Clone() => (NavigatorMapSettings)MemberwiseClone();
    }

    /// <summary>An island as it was drawn on a map: where, and under what label (null: unlabelled).</summary>
    [Serializable]
    public class NavigatorMapDrawnIsland
    {
        public string key;
        public string label;
        public float latitude;
        public float longitude;
        /// <summary>The game's island index, for its coastline; -1 when unknown.</summary>
        public int islandIndex = -1;
        /// <summary>Drawn with its coastline (else a mark).</summary>
        public bool outline;
    }

    /// <summary>What a drawn fix is.</summary>
    public enum NavigatorMapFixKind
    {
        Position,
        /// <summary>A latitude alone: a short line east and west.</summary>
        Latitude,
        /// <summary>A longitude alone: a short line north and south.</summary>
        Longitude,
        /// <summary>Lines that make no position: each a short piece, near where the reckoning was moved to.</summary>
        Lines,
    }

    /// <summary>A session's fix as it was drawn on a map (a day's, on maps from before sessions).</summary>
    [Serializable]
    public class NavigatorMapDrawnFix
    {
        public int localDay;
        /// <summary>The session's name; null on a day's fix from before sessions, which is lettered "D125".</summary>
        [System.Runtime.Serialization.OptionalField] public string name;
        [System.Runtime.Serialization.OptionalField] public NavigatorMapFixKind kind;
        /// <summary>A lone latitude or longitude with no idea of the other: marked at the sheet's edge.</summary>
        [System.Runtime.Serialization.OptionalField] public bool atEdge;
        /// <summary>Game hours of the day's last reading (NavigationRules.FixHours); 0 on fixes drawn before it was kept.</summary>
        [System.Runtime.Serialization.OptionalField] public double hours;
        public float latitude;
        public float longitude;
        /// <summary>Its lines, drawn under the dot; null when it has none but a latitude and a longitude.</summary>
        [System.Runtime.Serialization.OptionalField] public List<SightMarkSaveData> marks;
        /// <summary>Api.SightShape: what they make.</summary>
        [System.Runtime.Serialization.OptionalField] public int shape;
    }

    /// <summary>
    /// One navigator map: the item (by its <c>SaveablePrefab.instanceId</c>), what it was commissioned to show and
    /// where it is framed, and what has been drawn on it, so its face is rebuilt as drawn rather than as now known.
    /// </summary>
    [Serializable]
    public class NavigatorMapSaveData
    {
        public int instanceId;
        /// <summary>The name the Captain gave it; null when they gave none, and on maps from before names.</summary>
        public string name;
        public NavigatorMapSettings settings = new NavigatorMapSettings();
        public float centerLatitude;
        public float centerLongitude;
        /// <summary>Degrees of latitude from the bottom edge to the top (across: <c>NavigatorMapRules.LongitudeSpan</c>).</summary>
        public float spanDegrees = 4f;
        public List<NavigatorMapDrawnIsland> islands = new List<NavigatorMapDrawnIsland>();
        public List<NavigatorMapDrawnFix> fixes = new List<NavigatorMapDrawnFix>();
        /// <summary>Dead-reckoning chains as drawn (docs/DeadReckoning.md 4.2); null in maps from before it.</summary>
        public List<NavigatorMapDrawnReckoning> reckoning = new List<NavigatorMapDrawnReckoning>();
        /// <summary>Voyage-track days up to this one have been considered (drawn, or outside the frame).</summary>
        public int trackHandledThroughDay = int.MinValue;
        /// <summary>The same for sessions, by the game hours of their newest reading: one reworked since is drawn again.</summary>
        [System.Runtime.Serialization.OptionalField] public double trackHandledThroughHours;
        /// <summary>Game hours of the last full drawing (commission or redraw).</summary>
        public double drawnHours;
        /// <summary>Who drew it last, for the cartouche.</summary>
        public string drawnBy;
        /// <summary>Set when the map holds track days from before its history window (only a redraw clears them).</summary>
        public bool crowdedMentioned;
        /// <summary>
        /// The island a pencilled sketch (boards only, no fix) is centred on: chosen at the first full drawing and kept
        /// by redraws, so the sketch doesn't move with the boat. Null on older maps until their next full drawing.
        /// </summary>
        public string sketchReference;
        /// <summary>A depth chart's island and the vessel it was drawn for; null on navigation charts.</summary>
        public NavigatorDepthChartSaveData depth;
        /// <summary>What is drawn on a docking chart; null while it is blank, and on other charts.</summary>
        [System.Runtime.Serialization.OptionalField] public SailwindVirtualCrew.Core.Docking.DockingSketch docking;
    }

    /// <summary>
    /// A Single Island Depth Chart's subject (docs/NavigatorMaps.md 12): the island (its survey is kept by island key
    /// in <c>VirtualCrewSaveData.islandSurveys</c>) and the vessel it was drawn for, as it was at commissioning.
    /// </summary>
    [Serializable]
    public class NavigatorDepthChartSaveData
    {
        /// <summary>The island's key, as the navigator's log keys islands ("scene:12").</summary>
        public string islandKey;
        /// <summary>The name the island went by when drawn, for the cartouche.</summary>
        public string islandName;
        /// <summary>The vessel the chart was drawn for.</summary>
        public string vesselName;
        /// <summary>The vessel's draft (sea level to keel), metres.</summary>
        public float draft;
        /// <summary>How high she stands over the sea (to the masthead), metres: the headroom she needs in a cavern. 0 on older charts.</summary>
        public float mastHeight;
        /// <summary>The hull's convex outline in boat-local metres, x (starboard) then z (bow) per point.</summary>
        public float[] hullOutline;
        /// <summary>
        /// The frame the Captain chose, in island-relative metres: its centre (x east, z north) and the metres it shows
        /// top to bottom. A height of 0 (charts from before framing) shows the whole survey.
        /// </summary>
        public float frameX, frameZ, frameHeight;
    }

    /// <summary>A navigator's scroll case (docs/NavigatorMaps.md 13): its item, and the navigator maps in it, by instance id.</summary>
    [Serializable]
    public class ScrollCaseSaveData
    {
        public int instanceId;
        public List<int> charts = new List<int>();
        /// <summary>What the Captain calls it, or null.</summary>
        [System.Runtime.Serialization.OptionalField] public string name;
    }

    /// <summary>Where the crew were last in port, for "since last port".</summary>
    [Serializable]
    public class NavigatorLastPortSaveData
    {
        public string portName;
        public double gameHours;
    }

    /// <summary>
    /// An island's baked coastline (docs/NavigatorMaps.md 5.4), kept in the save it was baked in: another game may
    /// place, turn or scale the island differently.
    /// </summary>
    [Serializable]
    public class CoastlineSaveData
    {
        public int index;
        /// <summary>The island's real position when baked, to 50 m ("x,z"): a moved island is baked again.</summary>
        public string positionKey;
        public float[] anchorOffset; // anchor minus island centre, metres (x, z)
        public List<float[]> polygons = new List<float[]>(); // x0, y0, x1, y1, ... degrees from the anchor
        public int groundRule; // the ground rule it was baked under (0: before the rule existed)
    }
}
