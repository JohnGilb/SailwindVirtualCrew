using System;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// The entry point for other mods; PublicDocs/CrewApiGuide.md in the repository shows how to use it all. Depend on Virtual Crew softly
    /// (<c>[BepInDependency(VirtualCrewApi.PluginGuid, SoftDependency)]</c>) and touch these types only from a class
    /// of your own that runs after checking the plugin is loaded, so your mod still loads without it.
    ///
    /// Main thread only: every call and every callback is on Unity's main thread.
    ///
    /// Cost: every call is cheap enough to make whenever you need it, unless its remarks start "Cost:" and say
    /// otherwise. Callbacks Virtual Crew makes into your code say how often they come. Prefer the events to polling
    /// anything (the guide, Performance).
    /// </summary>
    public static class VirtualCrewApi
    {
        public const string PluginGuid = "com.zorkinian.virtualcrew";

        /// <summary>Major changes may break callers; minor ones only add. Check the major version you were built for.</summary>
        public static readonly Version ApiVersion = new Version(1, 2);

        private static Action _ready;

        /// <summary>True once the crew runtime exists (after the plugin's Awake, before the first save loads).</summary>
        public static bool IsReady { get; private set; }

        /// <summary>Raised once when <see cref="IsReady"/> becomes true. Subscribing after that calls the handler at once.</summary>
        public static event Action Ready
        {
            add
            {
                if (value == null)
                    return;
                _ready += value;
                if (IsReady)
                    Invoke(value);
            }
            remove { _ready -= value; }
        }

        /// <summary>Crew work: submit and cancel tasks, read the board, learn results.</summary>
        public static ICrewTasks Tasks { get; private set; }
        /// <summary>Crew roles: register your own.</summary>
        public static ICrewRoles Roles { get; private set; }
        /// <summary>The crew aboard, as snapshots.</summary>
        public static ICrewQuery Crew { get; private set; }
        /// <summary>What the crew do, as it happens.</summary>
        public static ICrewEvents Events { get; private set; }
        /// <summary>Ship-wide alerts: battle stations, all hands.</summary>
        public static ICrewAlerts Alerts { get; private set; }
        /// <summary>Holds on ship controls (helm, sails, anchor): tell the crew's automation to leave one alone.</summary>
        public static ICrewControls Controls { get; private set; }
        /// <summary>The first officer's triggers for standing orders, and routines on the game's clock.</summary>
        public static ICrewFirstOfficer FirstOfficer { get; private set; }

        /// <summary>A handler of a mod's that threw: the mod is not stopped, the failure is logged by Virtual Crew.</summary>
        internal static event Action<string, Exception> HandlerFailed;

        internal static void Attach(CrewCore core, ICrewQuery crew)
        {
            if (core == null) throw new ArgumentNullException(nameof(core));
            ApiClock.Source = core.Clock;
            Tasks = new CrewTasksApi(core);
            Roles = new CrewRolesApi(core.Roles);
            Crew = crew;
            Events = new CrewEventsApi(core.Events);
            Alerts = new CrewAlertsApi(core.Alerts);
            Controls = new CrewControlsApi(core.Controls);
            FirstOfficer = new CrewFirstOfficerApi(core.Triggers, core.Routines, core.Operations);
            IsReady = true;
            if (_ready != null)
                foreach (Action handler in _ready.GetInvocationList())
                    Invoke(handler);
        }

        internal static void Detach()
        {
            (Events as CrewEventsApi)?.Dispose();
            (Tasks as CrewTasksApi)?.Dispose();
            IsReady = false;
            Tasks = null;
            Roles = null;
            Crew = null;
            Events = null;
            Alerts = null;
            Controls = null;
            FirstOfficer = null;
            ApiClock.Source = null;
        }

        internal static void Invoke(Action handler)
        {
            try
            {
                handler();
            }
            catch (Exception ex)
            {
                ReportFailure(handler.Method.DeclaringType?.Assembly.GetName().Name, ex);
            }
        }

        internal static void ReportFailure(string who, Exception ex) => HandlerFailed?.Invoke(who ?? "a mod", ex);
    }
}

namespace SailwindVirtualCrew.Core
{
    using SailwindVirtualCrew.Api;

    /// <summary>
    /// How VC's plugin connects the API to the running core. Not for other mods: public only because the plugin
    /// is another assembly and InternalsVisibleTo doesn't survive a hot reload.
    /// </summary>
    public static class ApiHost
    {
        /// <summary>The API is live: <see cref="VirtualCrewApi.Ready"/> fires.</summary>
        public static void Attach(CrewCore core, ICrewQuery crew) => VirtualCrewApi.Attach(core, crew);

        /// <summary>The runtime is going away (teardown, hot reload): the API is not ready until the next Attach.</summary>
        public static void Detach() => VirtualCrewApi.Detach();

        /// <summary>Reports a mod's code that threw inside VC (a stage action, a callback): logged, never rethrown.</summary>
        public static void ReportFailure(string who, Exception ex) => VirtualCrewApi.ReportFailure(who, ex);

        /// <summary>A sight session's readings, as the API gives them.</summary>
        public static System.Collections.Generic.IReadOnlyList<PositionLine> LinesOf(SightSessionSaveData session) => PositionLine.Of(session?.readings);

        /// <summary>The line a measurement makes when it reads this; null for a latitude or longitude. <paramref name="at"/>: its function at the time.</summary>
        public static SightLineSaveData LineOf(Measurement measurement, double read, Func<double, double, double> at) => measurement.Line(read, at);

        /// <summary>A bearing or distance to a place the navigator may have wrong, by up to this many degrees on each axis.</summary>
        public static Measurement Charted(Measurement measurement, double placeErrorDegrees)
        {
            measurement.PlaceError = placeErrorDegrees;
            return measurement;
        }

        /// <summary>Of some measurements, those that would cross best from here (<see cref="PositionSolver.Best"/>), in their order.</summary>
        public static System.Collections.Generic.IReadOnlyList<Measurement> BestOf(System.Collections.Generic.IReadOnlyList<Measurement> candidates, int count,
            SightSessionSaveData session, double latitude, double longitude, GameHours time) => Measurement.BestOf(candidates, count, session, latitude, longitude, time);

        /// <summary>A mod's handler or filter threw. Arguments: who (the mod's assembly), the exception.</summary>
        public static event Action<string, Exception> HandlerFailed
        {
            add { VirtualCrewApi.HandlerFailed += value; }
            remove { VirtualCrewApi.HandlerFailed -= value; }
        }
    }
}
