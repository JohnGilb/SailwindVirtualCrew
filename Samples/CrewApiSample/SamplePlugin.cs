using System;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using UnityEngine;

namespace CrewApiSample
{
    /// <summary>
    /// A small mod about signal flags. It works alone; with Virtual Crew installed, the crew do the work.
    ///
    /// The rule that makes the dependency soft: no Virtual Crew type is named in this class, nor in anything it uses
    /// other than <see cref="Crew.CrewBridge"/>. .NET loads a type when a method naming it is first compiled, so such
    /// a name here would stop this plugin loading for players without Virtual Crew.
    /// </summary>
    [BepInPlugin(Guid, "Crew API Sample", "1.0.0")]
    [BepInDependency(VirtualCrewGuid, BepInDependency.DependencyFlags.SoftDependency)]
    public class SamplePlugin : BaseUnityPlugin
    {
        public const string Guid = "sailwindvirtualcrew.sample";
        private const string VirtualCrewGuid = "com.zorkinian.virtualcrew";

        internal static SamplePlugin Instance { get; private set; }
        internal BepInEx.Logging.ManualLogSource Log => Logger;

        /// <summary>
        /// Set by the bridge: gives the work to the crew, false when they can't take it. Plain types only, so this
        /// class needn't know who is behind it.
        /// </summary>
        internal static Func<string, bool> CrewHoist;

        private ConfigEntry<KeyboardShortcut> _hoist, _buoy, _flare;

        private void Awake()
        {
            Instance = this;
            _hoist = Config.Bind("Keys", "HoistSignal", KeyboardShortcut.Empty, "Hoist a signal flag.");
            _buoy = Config.Bind("Keys", "DropBuoy", KeyboardShortcut.Empty, "Drop a marker buoy ahead of the camera.");
            _flare = Config.Bind("Keys", "FireFlare", KeyboardShortcut.Empty, "Fire a distress flare on the horizon.");

            if (!Chainloader.PluginInfos.ContainsKey(VirtualCrewGuid))
            {
                Logger.LogInfo("Virtual Crew isn't installed: signals are hoisted at once, by nobody.");
                return;
            }
            try
            {
                StartCrew();
            }
            catch (Exception e)   // a Virtual Crew too old to have the API, for one
            {
                Logger.LogWarning("The crew won't handle signals: " + e.Message);
            }
        }

        // Its own method, never inlined: Virtual Crew's types are looked for when this is compiled, so not before here.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StartCrew() => Crew.CrewBridge.Start();

        private void Update()
        {
            if (_hoist.Value.IsDown()) HoistSignal("blue ensign");
            if (_buoy.Value.IsDown() && Camera.main) SignalWorld.DropBuoy(Camera.main.transform.position + Camera.main.transform.forward * 60f);
            if (_flare.Value.IsDown() && Camera.main) SignalWorld.FireFlare(Camera.main.transform.position + Camera.main.transform.forward * 3000f);
        }

        /// <summary>The crew hoist it if they can; otherwise it goes up at once, as it does without Virtual Crew.</summary>
        internal static void HoistSignal(string signal)
        {
            if (CrewHoist != null && CrewHoist(signal))
                return;
            if (GameState.currentBoat && GameState.currentBoat.parent)
                SignalWorld.Hoist(GameState.currentBoat.parent, signal);
        }
    }
}
