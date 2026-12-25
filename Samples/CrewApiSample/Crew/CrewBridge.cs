using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;

namespace CrewApiSample.Crew
{
    /// <summary>Where this mod meets Virtual Crew. Only this folder names its types; see <see cref="SamplePlugin"/>.</summary>
    internal static class CrewBridge
    {
        /// <summary>Starts every id this mod gives: roles, stations, sightings, triggers, operations, alerts.</summary>
        internal const string ModId = "sample";
        internal const string Signaller = "sample.signaller";
        internal const string SignalSighted = "sample.signal_sighted";
        internal const string DressShip = "sample.dress_ship";
        internal const string Distress = "sample.distress";

        private const int BuiltForMajor = 1;
        private static readonly HashSet<string> InSight = new HashSet<string>();
        private static bool _registered;

        internal static void Start()
        {
            // A major version may have changed anything: stay off, and the mod plays as if Virtual Crew were absent.
            if (VirtualCrewApi.ApiVersion.Major != BuiltForMajor)
            {
                SamplePlugin.Instance.Log.LogWarning("Built for Crew API " + BuiltForMajor + ", found " + VirtualCrewApi.ApiVersion + ": the crew won't handle signals.");
                return;
            }
            VirtualCrewApi.Ready += Register;   // at once if it's ready already
        }

        // In Ready, so before the first save loads: a saved Signaller finds their role.
        private static void Register()
        {
            if (_registered) return;
            _registered = true;

            VirtualCrewApi.Roles.Register(new RoleDefinition
            {
                Id = Signaller,
                DisplayName = "Signaller",
                PrimaryStats = new[] { "W", "D" },
                ProfitSharePercent = 1,
                HireWeight = 2,
                HubHireWeight = 4,
                HireFilter = port => port.IsHub,   // offered only at large ports
                OwnerModId = SamplePlugin.Guid,
            });

            CrewStations.Register(new FlagLockerStations());
            CrewLookout.Register(new BuoySightings());
            CrewLookout.Register(new FlareSightings());

            VirtualCrewApi.FirstOfficer.RegisterTrigger(new TriggerDefinition
            {
                Id = SignalSighted,
                DisplayName = "Signal sighted",
                Group = "Signals",
            });
            VirtualCrewApi.FirstOfficer.RegisterOperation(new OperationDefinition
            {
                Id = DressShip,
                DisplayName = "Dress ship",
                CanStart = c => !SignalWorldHasLocker() ? "there's no flag locker aboard"
                    : c.HasCrew(HoistSignalTask.CanHoist) ? null : "there's nobody to hoist the flags",
                Create = () => new DressShipOperation(),
            });

            if (VirtualCrewApi.ApiVersion >= new Version(1, 2))
                RegisterInstrument();

            VirtualCrewApi.Events.Subscribe<CrewSightingChanged>(OnSighting);
            SamplePlugin.CrewHoist = TryHoist;
            SamplePlugin.Instance.Log.LogInfo("The crew handle signals (Crew API " + VirtualCrewApi.ApiVersion + ").");
        }

        // Its own method, as in SamplePlugin: before API 1.2 there is no NavigationInstrument to find.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RegisterInstrument() => CrewNavigator.Register(new MarkBearings());

        private static bool SignalWorldHasLocker() => CrewStations.CrewBoat && SignalWorld.Locker(CrewStations.CrewBoat);

        private static bool TryHoist(string signal)
        {
            if (!SignalWorldHasLocker() || !VirtualCrewApi.Crew.CanDo(HoistSignalTask.CanHoist))
                return false;
            VirtualCrewApi.Tasks.Submit(new HoistSignalTask(signal), ModId);
            return true;
        }

        // The lookout says what they see by themselves. This feeds it to the first officer, and a flare is an alert.
        private static void OnSighting(CrewSightingChanged e)
        {
            if (!e.Kind.StartsWith(ModId + ".", StringComparison.Ordinal))
                return;
            if (e.How == "lost") InSight.Remove(e.Key);
            else InSight.Add(e.Key);
            VirtualCrewApi.FirstOfficer.SetCondition(SignalSighted, InSight.Count > 0);

            if (e.Kind != FlareSightings.KindId)
                return;
            if (e.How == "lost")
                VirtualCrewApi.Alerts.Clear(Distress);
            else   // a time-out of play time, should the flare's end ever be missed
                VirtualCrewApi.Alerts.Raise(Distress, AlertLevel.Watch, "A distress flare", ModId, RealSeconds.FromMinutes(2));
        }
    }
}
