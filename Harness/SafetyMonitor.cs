using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Since game 1.0.3 some rigidbodies carry a RigidbodySafetyMonitor, which takes a jump of more than 5 m in one physics
    /// step for a glitch and puts the body back. Anything that moves one on purpose says so here, straight after the move.
    /// Found by name, as older game builds haven't got it.
    /// </summary>
    internal static class SafetyMonitor
    {
        private const string TypeName = "RigidbodySafetyMonitor";

        /// <summary>Takes where the body is now as right.</summary>
        public static void Moved(Component body)
        {
            var monitor = body ? body.GetComponent(TypeName) : null;
            if (monitor) monitor.GetType().GetMethod("ResetSafeState").Invoke(monitor, null);
        }

        /// <summary>The names of the loaded objects that carry one.</summary>
        public static string Carriers()
        {
            var names = Object.FindObjectsOfType<Rigidbody>().Where(b => b.GetComponent(TypeName)).Select(b => b.name).Distinct().ToArray();
            return names.Length == 0 ? "none" : string.Join(", ", names);
        }
    }
}
