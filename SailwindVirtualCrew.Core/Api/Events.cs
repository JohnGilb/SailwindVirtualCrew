using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// What the crew do, as it happens. The events are the API's own read-only types, translated from VC's internal
    /// ones, so VC can change its internals without breaking subscribers. Handlers run synchronously on the main
    /// thread; one that throws is logged and the others still run.
    /// </summary>
    public interface ICrewEvents
    {
        /// <summary>Calls <paramref name="handler"/> for every event of this type until the result is disposed.</summary>
        /// <remarks>Handlers run at once, inside Virtual Crew's tick, so the crew wait on them: keep them short, and put
        /// slow work off to your own Update.</remarks>
        IDisposable Subscribe<T>(Action<T> handler) where T : CrewApiEvent;
    }

    /// <summary>The base of every event the API publishes.</summary>
    public abstract class CrewApiEvent
    {
    }

    /// <summary>A task was put on the board.</summary>
    public sealed class CrewTaskCreated : CrewApiEvent
    {
        public long TaskId { get; }
        public string Label { get; }
        public string Issuer { get; }
        public int Priority { get; }
        public CrewTaskCreated(long taskId, string label, string issuer, int priority)
        {
            TaskId = taskId; Label = label; Issuer = issuer; Priority = priority;
        }
    }

    /// <summary>Crew were given a task.</summary>
    public sealed class CrewTaskAssigned : CrewApiEvent
    {
        public long TaskId { get; }
        public string Label { get; }
        public IReadOnlyList<string> CrewIds { get; }
        public CrewTaskAssigned(long taskId, string label, IReadOnlyList<string> crewIds)
        {
            TaskId = taskId; Label = label; CrewIds = crewIds ?? Array.Empty<string>();
        }
    }

    /// <summary>A task moved from one status to another (Open, Positioning, Working, Finished).</summary>
    public sealed class CrewTaskStatusChanged : CrewApiEvent
    {
        public long TaskId { get; }
        public string Label { get; }
        public CrewTaskStatus From { get; }
        public CrewTaskStatus To { get; }
        public CrewTaskStatusChanged(long taskId, string label, CrewTaskStatus from, CrewTaskStatus to)
        {
            TaskId = taskId; Label = label; From = from; To = to;
        }
    }

    /// <summary>A task ended, with how and why.</summary>
    public sealed class CrewTaskFinished : CrewApiEvent
    {
        public long TaskId { get; }
        public string Label { get; }
        public string Issuer { get; }
        public CrewTaskOutcome Outcome { get; }
        public string Reason { get; }
        public CrewTaskFinished(long taskId, string label, string issuer, CrewTaskOutcome outcome, string reason)
        {
            TaskId = taskId; Label = label; Issuer = issuer; Outcome = outcome; Reason = reason;
        }
    }

    /// <summary>A crewman joined the crew.</summary>
    public sealed class CrewMemberHired : CrewApiEvent
    {
        public string CrewId { get; }
        public string Name { get; }
        public string RoleId { get; }
        public CrewMemberHired(string crewId, string name, string roleId) { CrewId = crewId; Name = name; RoleId = roleId; }
    }

    /// <summary>A crewman left the crew.</summary>
    public sealed class CrewMemberFired : CrewApiEvent
    {
        public string CrewId { get; }
        public string Name { get; }
        public string RoleId { get; }
        public CrewMemberFired(string crewId, string name, string roleId) { CrewId = crewId; Name = name; RoleId = roleId; }
    }

    /// <summary>How a crewman's figure changed (<see cref="CrewFigureChanged"/>).</summary>
    public enum FigureChange
    {
        /// <summary>He came aboard, or back from ashore: a new figure.</summary>
        Built,
        /// <summary>His figure was rebuilt in place (a still figure became a posed one once Player Model was ready).</summary>
        Remade,
        /// <summary>Same figure, new clothes: the parts were swapped.</summary>
        Redressed,
        /// <summary>He left the boat, was fired, or the game was reloaded.</summary>
        Removed,
    }

    /// <summary>
    /// A crewman's figure was built, remade, re-dressed or removed. Look the figure up again with CrewFigures; anything
    /// hung on the old one has gone with it (attachments made with CrewFigures.Attach are put back by Virtual Crew).
    /// </summary>
    public sealed class CrewFigureChanged : CrewApiEvent
    {
        public string CrewId { get; }
        public FigureChange How { get; }
        public CrewFigureChanged(string crewId, FigureChange how) { CrewId = crewId; How = how; }
    }

    /// <summary>How a crewman's downtime changed (<see cref="CrewDowntimeChanged"/>).</summary>
    [BetaApi("downtime")]
    public enum DowntimeChange
    {
        Began,
        Ended,
    }

    /// <summary>
    /// Beta (CrewDowntime.BetaVersion). A crewman began or ended a downtime activity (CrewDowntime): rolled one, joined someone, got up from a place,
    /// or was called away. Furniture may react: open a cabinet door while someone rummages, light a lamp at the desk.
    /// </summary>
    [BetaApi("downtime")]
    public sealed class CrewDowntimeChanged : CrewApiEvent
    {
        public string CrewId { get; }
        public string ActivityId { get; }
        /// <summary>The place taken when it began (null on the deck, and when it ended).</summary>
        public string PlaceKey { get; }
        public DowntimeChange How { get; }
        /// <summary>"rolled", "forced", "finished", "called", "placelost", "held", "failed".</summary>
        public string Why { get; }
        public CrewDowntimeChanged(string crewId, string activityId, string placeKey, DowntimeChange how, string why)
        {
            CrewId = crewId; ActivityId = activityId; PlaceKey = placeKey; How = how; Why = why;
        }
    }

    /// <summary>A crewman was knocked down (CrewFigures.KnockDown), or got up again once his time was up.</summary>
    public sealed class CrewKnockDownChanged : CrewApiEvent
    {
        public string CrewId { get; }
        /// <summary>True when he went down; false when he is up again.</summary>
        public bool Down { get; }
        /// <summary>The reason given to KnockDown.</summary>
        public string Reason { get; }
        public CrewKnockDownChanged(string crewId, bool down, string reason) { CrewId = crewId; Down = down; Reason = reason; }
    }

    /// <summary>A standing post (the pilot at the helm, the lookout on watch) was taken or left.</summary>
    public sealed class CrewPostChanged : CrewApiEvent
    {
        /// <summary>"pilot" or "lookout".</summary>
        public string Post { get; }
        /// <summary>Who holds it now; null when it was left empty.</summary>
        public string CrewId { get; }
        public string Name { get; }
        public CrewPostChanged(string post, string crewId, string name) { Post = post; CrewId = crewId; Name = name; }
    }

    /// <summary>
    /// The navigator's instruments, as <see cref="CrewNavigatorReading"/> names them. Of ours, all but the chip log fix a
    /// position: latitude, longitude or both (the reading's HasLatitude and HasLongitude say which).
    /// </summary>
    public enum NavigatorInstrument
    {
        Quadrant = 0,
        SunCompass = 1,
        Chronometer = 2,
        Chronocompass = 3,
        /// <summary>The ship's speed, any hour: dead reckoning's legs.</summary>
        ChipLog = 4,
        /// <summary>An instrument of another mod's: <see cref="CrewNavigatorReading.InstrumentId"/> says which. New in API 1.2.</summary>
        Other = 5,
    }

    /// <summary>
    /// The ids of Virtual Crew's own instruments, as <see cref="CrewNavigatorReading.InstrumentId"/> has them. New in API 1.2.
    /// </summary>
    public static class NavigatorInstrumentIds
    {
        public const string Quadrant = "vc.quadrant";
        public const string SunCompass = "vc.sun_compass";
        public const string Chronometer = "vc.chronometer";
        public const string Chronocompass = "vc.chronocompass";
        public const string ChipLog = "vc.chip_log";
    }

    /// <summary>
    /// The navigator took a reading, or couldn't. Positions and speeds are as the navigator read them, errors and all:
    /// never the ship's true position. Latitude is degrees north, longitude degrees east, as the game's instruments give
    /// them. A fix taken moored at an island also charts it: <see cref="IslandKey"/>, and a
    /// <see cref="CrewNavigatorRecordsChanged"/> came just before this.
    /// </summary>
    public sealed class CrewNavigatorReading : CrewApiEvent
    {
        public string CrewId { get; }
        public NavigatorInstrument Instrument { get; }
        /// <summary>When it was taken.</summary>
        public GameHours At { get; }
        /// <summary>No reading: see <see cref="Reason"/>.</summary>
        public bool Failed { get; }
        /// <summary>Why it failed: "rain", "storm", "weather" (the sky was hidden), "time" (it missed its window) or "nothing" (another mod's instrument found nothing to measure). Else null.</summary>
        public string Reason { get; }
        public bool HasLatitude { get; }
        public double Latitude { get; }
        public bool HasLongitude { get; }
        public double Longitude { get; }
        /// <summary>A chip log reading: <see cref="Knots"/> holds the speed as read.</summary>
        public bool HasSpeed { get; }
        public double Knots { get; }
        /// <summary>The island this fix charted (moored or anchored by it), else null. Its chart entry: <c>CrewNavigator.Island(key)</c>.</summary>
        public string IslandKey { get; }
        public string IslandName { get; }
        /// <summary>
        /// A fix: how far it may be off, degrees on either axis, by its taker's word (the same bound an island sight of
        /// theirs gets: their Intelligence as the crew believe it then, less any bluster a First Officer has seen through).
        /// Draw the fix as the square ± this around it. 0 for a chip log reading or a failure.
        /// </summary>
        public double ErrorDegrees { get; }
        /// <summary>The instrument's id, also one of another mod's; ours are <see cref="NavigatorInstrumentIds"/>. New in API 1.2.</summary>
        public string InstrumentId { get; }
        /// <summary>The instrument as the crew name it: "Sun Compass". New in API 1.2.</summary>
        public string InstrumentName { get; }
        /// <summary>
        /// A fix: the sight session it belongs to, "D125-Day-1" (the Label of its <c>CrewNavigator.Fixes()</c> entry). Every
        /// reading of three game hours makes one fix; null for a chip log reading or a failure. New in API 1.2.
        /// </summary>
        public string SessionLabel { get; }
        /// <summary>What the session's lines make. New in API 1.2.</summary>
        public SightShape SessionShape { get; }
        /// <summary>
        /// What the session comes to with this reading: what the navigator goes by. Neither coordinate when all it has is
        /// lines that don't make a position (<see cref="SightShape"/>). New in API 1.2.
        /// </summary>
        public bool SessionHasLatitude { get; }
        public double SessionLatitude { get; }
        public bool SessionHasLongitude { get; }
        public double SessionLongitude { get; }
        /// <summary>As <see cref="ErrorDegrees"/>, for the session's fix. New in API 1.2.</summary>
        public double SessionErrorDegrees { get; }
        /// <summary>Everything measured in the session so far, oldest first; empty without one. New in API 1.2.</summary>
        public IReadOnlyList<PositionLine> Lines { get; } = Array.Empty<PositionLine>();

        internal CrewNavigatorReading(NavigationReading e)
            : this(e.CrewId, Enum.TryParse(e.Method, out NavigatorInstrument ours) ? ours : NavigatorInstrument.Other,
                new GameHours(e.Hours), e.Failed, e.Reason, e.HasLatitude, e.Latitude, e.HasLongitude, e.Longitude, e.HasSpeed, e.Knots,
                e.IslandKey, e.Island, e.ErrorDegrees)
        {
            if (e.InstrumentId != null) InstrumentId = e.InstrumentId;
            if (e.InstrumentName != null) InstrumentName = e.InstrumentName;
            SessionLabel = e.Session;
            SessionShape = e.SessionShape;
            SessionHasLatitude = e.SessionHasLatitude; SessionLatitude = e.SessionLatitude;
            SessionHasLongitude = e.SessionHasLongitude; SessionLongitude = e.SessionLongitude;
            SessionErrorDegrees = e.SessionErrorDegrees;
            Lines = PositionLine.Of(e.SessionReadings);
        }

        public CrewNavigatorReading(string crewId, NavigatorInstrument instrument, GameHours at, bool failed, string reason,
            bool hasLatitude, double latitude, bool hasLongitude, double longitude, bool hasSpeed, double knots, string islandKey, string islandName,
            double errorDegrees)
        {
            CrewId = crewId; Instrument = instrument; At = at; Failed = failed; Reason = reason;
            HasLatitude = hasLatitude; Latitude = latitude; HasLongitude = hasLongitude; Longitude = longitude;
            HasSpeed = hasSpeed; Knots = knots; IslandKey = islandKey; IslandName = islandName; ErrorDegrees = errorDegrees;
            var ours = Instruments.All.FirstOrDefault(i => i.OldMethod.HasValue && (int)i.OldMethod.Value == (int)instrument);
            InstrumentId = ours?.Id; InstrumentName = ours?.Label;
        }
    }

    /// <summary>What changed in the navigator's records (<see cref="CrewNavigatorRecordsChanged"/>).</summary>
    public enum NavigatorRecordChange
    {
        /// <summary>A save loaded or a new game began: read everything again.</summary>
        Loaded = 0,
        /// <summary>A sight was added to an island's chart entry (by an instrument, or by reckoning on arrival).</summary>
        IslandSighted = 1,
        /// <summary>The Captain struck a sight from the Island Log, or the island was renamed.</summary>
        IslandChanged = 2,
        /// <summary>A chip log reading added a leg to the open chain.</summary>
        ReckoningLeg = 3,
        /// <summary>A chain began: from a fix, or casting off from an island (<see cref="CrewNavigatorRecordsChanged.IslandKey"/>).</summary>
        ReckoningStarted = 4,
        /// <summary>A chain ended: moored or anchored at an island (<see cref="CrewNavigatorRecordsChanged.IslandKey"/>), or a change of vessel.</summary>
        ReckoningEnded = 5,
    }

    /// <summary>
    /// The navigator's chart or dead reckoning changed. Read what you need again from <c>CrewNavigator</c>: the island by
    /// <see cref="IslandKey"/>, the chain by <see cref="ChainId"/>, or everything after <see cref="NavigatorRecordChange.Loaded"/>.
    /// </summary>
    public sealed class CrewNavigatorRecordsChanged : CrewApiEvent
    {
        public NavigatorRecordChange Change { get; }
        /// <summary>The island concerned, else null.</summary>
        public string IslandKey { get; }
        /// <summary>The reckoning chain concerned, else 0.</summary>
        public int ChainId { get; }
        public CrewNavigatorRecordsChanged(NavigatorRecordChange change, string islandKey, int chainId)
        {
            Change = change; IslandKey = islandKey; ChainId = chainId;
        }
    }

    /// <summary>What the pilot has been ordered to steer by.</summary>
    public enum PilotOrderMode
    {
        /// <summary>No order.</summary>
        None = 0,
        /// <summary>A compass heading.</summary>
        Heading = 1,
        /// <summary>An apparent wind angle off the bow.</summary>
        WindAngle = 2,
        /// <summary>An island: the pilot works out the course from the navigator's position, or the lookout's mark.</summary>
        Destination = 3,
        /// <summary>The crew are taking her out of harbour; a destination, if any, follows.</summary>
        Departure = 4,
    }

    /// <summary>
    /// The pilot's order changed: a new heading, wind angle or destination, a tack or wear begun, or the autopilot let go
    /// or took the helm again. <c>CrewPilot.Order()</c> has the rest (the course it comes to now, the destination's charted position).
    /// </summary>
    public sealed class CrewPilotOrderChanged : CrewApiEvent
    {
        public PilotOrderMode Mode { get; }
        /// <summary>The compass heading ordered (<see cref="PilotOrderMode.Heading"/>), else 0.</summary>
        public double HeadingDegrees { get; }
        /// <summary>The apparent wind angle ordered (<see cref="PilotOrderMode.WindAngle"/>), negative to port, else 0.</summary>
        public double WindAngleDegrees { get; }
        /// <summary>The island steered for (<see cref="PilotOrderMode.Destination"/>), else null.</summary>
        public string DestinationKey { get; }
        public string DestinationName { get; }
        /// <summary>A crew pilot has the helm and is steering to the order.</summary>
        public bool Engaged { get; }
        /// <summary>"tack" or "wear" while she is being brought round to the order that way, else null.</summary>
        public string Manoeuvre { get; }
        /// <summary>Why the autopilot let go, when not engaged: "player_wheel" (the Captain took the wheel), "shipyard", else null.</summary>
        public string Cause { get; }
        public CrewPilotOrderChanged(PilotOrderMode mode, double headingDegrees, double windAngleDegrees, string destinationKey,
            string destinationName, bool engaged, string manoeuvre, string cause)
        {
            Mode = mode; HeadingDegrees = headingDegrees; WindAngleDegrees = windAngleDegrees; DestinationKey = destinationKey;
            DestinationName = destinationName; Engaged = engaged; Manoeuvre = manoeuvre; Cause = cause;
        }
    }

    /// <summary>
    /// The pilot changed course by themself, 20° or more: steering for a destination (a new fix, the wind, a tack, keeping
    /// off land) or bearing away from a heading the wind came round onto. Smaller corrections raise nothing: read
    /// <c>CrewPilot.Order().CourseDegrees</c> if you draw the course line.
    /// </summary>
    public sealed class CrewPilotCourseChanged : CrewApiEvent
    {
        /// <summary>The island steered for, else null (a heading order's wind response).</summary>
        public string DestinationKey { get; }
        public string DestinationName { get; }
        /// <summary>Compass courses, degrees.</summary>
        public double FromDegrees { get; }
        public double ToDegrees { get; }
        /// <summary>"wind" (beating: the island is upwind), "tack", "wear", "course" (a new fix or sighting), "land" (keeping clear of charted land), "headed" or "freed" (the wind response).</summary>
        public string Reason { get; }
        public CrewPilotCourseChanged(string destinationKey, string destinationName, double fromDegrees, double toDegrees, string reason)
        {
            DestinationKey = destinationKey; DestinationName = destinationName; FromDegrees = fromDegrees; ToDegrees = toDegrees; Reason = reason;
        }
    }

    /// <summary>The pilot reached the destination: the order ends and she holds her last course.</summary>
    public sealed class CrewPilotArrived : CrewApiEvent
    {
        public string DestinationKey { get; }
        public string DestinationName { get; }
        /// <summary>It was the land the lookout was tracking, not a charted island.</summary>
        public bool LookoutMark { get; }
        public CrewPilotArrived(string destinationKey, string destinationName, bool lookoutMark)
        {
            DestinationKey = destinationKey; DestinationName = destinationName; LookoutMark = lookoutMark;
        }
    }

    internal sealed class CrewEventsApi : ICrewEvents, IDisposable
    {
        private readonly EventBus _bus;
        private readonly List<IDisposable> _bridges = new List<IDisposable>();
        // Handlers by the event type they asked for, each wrapped to take the base type.
        private readonly Dictionary<Type, List<Handler>> _handlers = new Dictionary<Type, List<Handler>>();
        private bool _disposed;

        private sealed class Handler
        {
            internal Action<CrewApiEvent> Call;
            internal Delegate Original;
        }

        internal CrewEventsApi(EventBus bus)
        {
            _bus = bus;
            Bridge<TaskCreated>(e => new CrewTaskCreated(e.TaskId, e.Label, e.Issuer, e.Priority));
            Bridge<TaskAssigned>(e => new CrewTaskAssigned(e.TaskId, e.Label, SplitIds(e.CrewIds)));
            Bridge<TaskStatusChanged>(e => new CrewTaskStatusChanged(e.TaskId, e.Label, ParseStatus(e.From), ParseStatus(e.To)));
            Bridge<TaskFinished>(e => new CrewTaskFinished(e.TaskId, e.Label, e.Issuer, ParseOutcome(e.Outcome), e.Reason));
            Bridge<CrewHired>(e => new CrewMemberHired(e.CrewId, e.Name, e.Role));
            Bridge<CrewFired>(e => new CrewMemberFired(e.CrewId, e.Name, e.Role));
            Bridge<PostChanged>(e => new CrewPostChanged(e.Post, e.CrewId, e.Name));
            Bridge<FigureChanged>(e => new CrewFigureChanged(e.CrewId, ParseFigureChange(e.How)));
            Bridge<KnockDownChanged>(e => new CrewKnockDownChanged(e.CrewId, e.Down, e.Reason));
            Bridge<DowntimeChanged>(e => new CrewDowntimeChanged(e.CrewId, e.ActivityId, e.PlaceKey,
                e.How == "ended" ? DowntimeChange.Ended : DowntimeChange.Began, e.Why));
            Bridge<AlertChanged>(e => new CrewAlertChanged(e.AlertId, e.RaisedBy, (AlertLevel)e.From, (AlertLevel)e.To, e.Reason, e.How));
            Bridge<SightingChanged>(e => new CrewSightingChanged(e.SightingKind, e.Key, e.Thing, e.Identified, e.Bearing, e.Distance, e.How));
            Bridge<OperationChanged>(e => new CrewOperationChanged(e.OperationId, e.Label, e.Stage, (OperationStatus)e.Status, e.Outcome, e.How));
            Bridge<ControlChanged>(e => new CrewControlChanged(
                (ControlKind)e.Kind == ControlKind.Sail ? ControlKey.Sail(e.KeyId)
                : (ControlKind)e.Kind == ControlKind.AllSails ? ControlKey.AllSails
                : (ControlKind)e.Kind == ControlKind.Anchor ? ControlKey.Anchor : ControlKey.Helm,
                e.HolderId, e.ModId, (HoldStrength)e.Strength, e.How));
            Bridge<NavigationReading>(e => new CrewNavigatorReading(e));
            Bridge<NavigatorRecordsChanged>(e => new CrewNavigatorRecordsChanged(ParseRecordChange(e.What), e.IslandKey, e.ChainId));
            Bridge<AutopilotOrderChanged>(e =>
            {
                var mode = ParsePilotMode(e.Mode);
                return new CrewPilotOrderChanged(mode, mode == PilotOrderMode.Heading ? e.Value : 0, mode == PilotOrderMode.WindAngle ? e.Value : 0,
                    e.DestinationKey, e.Destination, e.Engaged, e.Manoeuvre, e.Cause);
            });
            Bridge<AutopilotRerouted>(e => new CrewPilotCourseChanged(e.DestinationKey, e.Destination, e.From, e.To, e.Reason));
            Bridge<AutopilotArrived>(e => new CrewPilotArrived(e.DestinationKey, e.Destination, e.LookoutMark));
        }

        private static T ParseEnum<T>(string s, T fallback) where T : struct =>
            Enum.TryParse(s, out T value) ? value : fallback;

        private static NavigatorRecordChange ParseRecordChange(string what)
        {
            switch (what)
            {
                case "island_sighted": return NavigatorRecordChange.IslandSighted;
                case "island_changed": return NavigatorRecordChange.IslandChanged;
                case "reckoning_leg": return NavigatorRecordChange.ReckoningLeg;
                case "reckoning_started": return NavigatorRecordChange.ReckoningStarted;
                case "reckoning_ended": return NavigatorRecordChange.ReckoningEnded;
                default: return NavigatorRecordChange.Loaded;
            }
        }

        private static PilotOrderMode ParsePilotMode(string mode)
        {
            switch (mode)
            {
                case "heading": return PilotOrderMode.Heading;
                case "wind": return PilotOrderMode.WindAngle;
                case "destination": return PilotOrderMode.Destination;
                case "departure": return PilotOrderMode.Departure;
                default: return PilotOrderMode.None;
            }
        }

        public IDisposable Subscribe<T>(Action<T> handler) where T : CrewApiEvent
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            if (_disposed) throw new InvalidOperationException("Virtual Crew's API is not ready (wait for VirtualCrewApi.Ready)");
            if (!_handlers.TryGetValue(typeof(T), out var list))
                _handlers[typeof(T)] = list = new List<Handler>();
            var wrapped = new Handler { Call = e => handler((T)e), Original = handler };
            list.Add(wrapped);
            return new Subscription(() => list.Remove(wrapped));
        }

        public void Dispose()
        {
            _disposed = true;
            foreach (var bridge in _bridges)
                bridge.Dispose();
            _bridges.Clear();
            _handlers.Clear();
        }

        // Translated only when someone listens, so a quiet API costs one check per event.
        private void Bridge<TInternal>(Func<TInternal, CrewApiEvent> translate) where TInternal : ICrewEvent
        {
            _bridges.Add(_bus.Subscribe<TInternal>(e =>
            {
                if (!HasListeners())
                    return;
                Dispatch(translate(e));
            }));
        }

        private bool HasListeners()
        {
            foreach (var list in _handlers.Values)
                if (list.Count > 0)
                    return true;
            return false;
        }

        private void Dispatch(CrewApiEvent e)
        {
            // Copies: a handler may subscribe or unsubscribe while it runs.
            foreach (var kv in new List<KeyValuePair<Type, List<Handler>>>(_handlers))
            {
                if (!kv.Key.IsInstanceOfType(e))
                    continue;
                foreach (var handler in kv.Value.ToArray())
                {
                    try
                    {
                        handler.Call(e);
                    }
                    catch (Exception ex)
                    {
                        VirtualCrewApi.ReportFailure(handler.Original.Method.DeclaringType?.Assembly.GetName().Name, ex);
                    }
                }
            }
        }

        private static IReadOnlyList<string> SplitIds(string ids) =>
            string.IsNullOrEmpty(ids) ? (IReadOnlyList<string>)Array.Empty<string>() : ids.Split(',');

        private static CrewTaskStatus ParseStatus(string s) =>
            Enum.TryParse(s, out CrewTaskStatus status) ? status : CrewTaskStatus.Open;

        private static CrewTaskOutcome ParseOutcome(string s) =>
            Enum.TryParse(s, out CrewTaskOutcome outcome) ? outcome : CrewTaskOutcome.Completed;

        private static FigureChange ParseFigureChange(string s) =>
            Enum.TryParse(s, true, out FigureChange how) ? how : FigureChange.Remade;

        private sealed class Subscription : IDisposable
        {
            private Action _dispose;
            public Subscription(Action dispose) { _dispose = dispose; }
            public void Dispose()
            {
                _dispose?.Invoke();
                _dispose = null;
            }
        }
    }
}
