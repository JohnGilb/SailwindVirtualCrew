using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Whose colors Economy Overhaul's traders fly (optional mod; docs/LookoutShipReport.md). Nothing is drawn: it is what
    /// the lookout says they see. The mod knows a trader's home by the game's region, which takes in places that are waters
    /// of their own, and that Scrambled Seas puts oceans apart: so the colors go by the home port instead
    /// (<see cref="ShipColors"/>). Its independents have no home, and fly none: they are told by that.
    /// </summary>
    internal static class TraderColors
    {
        private const string Phase = "TraderColors";
        private const string PluginGuid = "DogEggz.EconomyOverhaul";

        /// <summary>The home region the mod gives its independents.</summary>
        private const int Independent = -1;

        private static bool _looked;
        private static PropertyInfo _shown;
        private static FieldInfo _boat, _copy, _ship, _home, _homePorts, _lagoon, _scope;
        private static MethodInfo _definitionFor, _hub, _lagoonPort;

        // By the mod's own record of the trader: the object she is drawn with becomes another ship later.
        private static readonly Dictionary<object, string> _byBoat = new Dictionary<object, string>();

        internal static void Reset() => _byBoat.Clear();

        private static bool Ready()
        {
            if (_looked)
                return _shown != null;
            _looked = true;
            if (!Chainloader.PluginInfos.ContainsKey(PluginGuid))
                return false;

            Type Find(string name) => AccessTools.TypeByName("EconomyOverhaul." + name);
            Type traders = Find("VisibleTraders"), visual = traders?.GetNestedType("Visual", AccessTools.all), copy = Find("TraderCopy"),
                boat = Find("BoatState"), definition = Find("FleetDefinition"), definitions = Find("FleetDefinitions"), rules = Find("Rules");
            if (new[] { visual, copy, boat, definition, definitions, rules }.Any(t => t == null))
            {
                CrewDebugLog.Warn(Phase, "Economy Overhaul's traders have changed: their colors aren't known.");
                return false;
            }
            _boat = AccessTools.Field(visual, "Boat");
            _copy = AccessTools.Field(visual, "Copy");
            _ship = AccessTools.Field(copy, "Go");
            _home = AccessTools.Field(definition, "Home");
            _homePorts = AccessTools.Field(definition, "Own");
            _lagoon = AccessTools.Field(definition, "Ffl");
            _scope = AccessTools.Field(definition, "Scope");
            _definitionFor = AccessTools.Method(definitions, "For", new[] { boat });
            _hub = AccessTools.Method(rules, "Hub", new Type[0]);
            _lagoonPort = AccessTools.Method(rules, "LagoonPort", new[] { typeof(int) });
            var members = new MemberInfo[] { _boat, _copy, _ship, _home, _homePorts, _lagoon, _scope, _definitionFor, _hub, _lagoonPort };
            if (members.Any(m => m == null))
            {
                CrewDebugLog.Warn(Phase, "Economy Overhaul's traders have changed: their colors aren't known.");
                return false;
            }
            _shown = AccessTools.Property(traders, "Shown");
            CrewDebugLog.Info(Phase, _shown != null ? "Economy Overhaul found: the lookout knows its traders by their colors."
                : "Economy Overhaul's traders have changed: their colors aren't known.");
            return _shown != null;
        }

        /// <summary>The colors of each trader drawn now, by her object's instance id: empty for an independent. Those not known are left out.</summary>
        internal static Dictionary<int, string> Now()
        {
            var colors = new Dictionary<int, string>();
            if (!Ready())
                return colors;
            try
            {
                foreach (object visual in (IEnumerable)_shown.GetValue(null, null))
                {
                    object boat = _boat.GetValue(visual), copy = _copy.GetValue(visual);
                    var ship = copy != null ? _ship.GetValue(copy) as GameObject : null;
                    if (boat == null || !ship)
                        continue;
                    if (!_byBoat.TryGetValue(boat, out string flown))
                        _byBoat[boat] = flown = Of(boat);
                    if (flown != null)
                        colors[ship.transform.GetInstanceID()] = flown;
                }
            }
            catch (Exception ex)
            {
                _shown = null;
                CrewDebugLog.Warn(Phase, "Reading Economy Overhaul's traders failed; their colors aren't reported: " + ex);
            }
            return colors;
        }

        private static string Of(object boat)
        {
            object definition;
            try
            {
                definition = _definitionFor.Invoke(null, new[] { boat });
            }
            catch (TargetInvocationException)
            {
                return null; // a trader of a fleet that is no longer there
            }

            var home = HomePort(definition);
            if (home)
                return ShipColors.Of(home.localMap.ToString(), home.region.ToString(), home.GetPortName());
            int region = (int)_home.GetValue(definition);
            return region == Independent ? "" : ShipColors.OfRegion(region);
        }

        // Where she belongs, when that is nearer than a whole region. The hub's (Chronos) traders are listed under the port
        // at the other end of their run.
        private static Port HomePort(object definition)
        {
            if (_scope.GetValue(definition).ToString() == "Hub")
                return PortAt((int)_hub.Invoke(null, null));
            if ((bool)_lagoon.GetValue(definition))
                return Port.ports.FirstOrDefault(p => p && (bool)_lagoonPort.Invoke(null, new object[] { p.portIndex }));
            var own = (int[])_homePorts.GetValue(definition);
            return own.Length > 0 ? PortAt(own[0]) : null;
        }

        private static Port PortAt(int index) => Port.ports.FirstOrDefault(p => p && p.portIndex == index);
    }
}
