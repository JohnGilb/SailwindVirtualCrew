using System.Collections.Generic;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The winches the crews of remote vessels are working (docs/Flotilla.md). Kept apart from the manager's
    /// <c>crewWinchInstructions</c>, which belong to the flagship and go whenever the manager resets. The winch patch reads
    /// the flagship's first.
    /// </summary>
    internal static class RemoteWinches
    {
        private static readonly Dictionary<GPButtonRopeWinch, WinchTarget> Targets = new Dictionary<GPButtonRopeWinch, WinchTarget>();

        internal static void Work(WinchTarget target)
        {
            if (target?.Winch)
                Targets[target.Winch] = target;
        }

        internal static void Release(GPButtonRopeWinch winch)
        {
            if (!ReferenceEquals(winch, null))
                Targets.Remove(winch);
        }

        internal static bool TryGet(GPButtonRopeWinch winch, out WinchTarget target)
        {
            target = null;
            return Targets.Count > 0 && Targets.TryGetValue(winch, out target);
        }

        internal static void Clear() => Targets.Clear();
    }
}
