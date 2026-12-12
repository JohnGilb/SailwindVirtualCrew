using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What a drowsy pilot says (see <see cref="PilotDrowsiness"/>): a warning before most microsleeps
    /// (bark.helm.drowsy), a mumble as they nod off (bark.helm.doze), a start when they jerk awake by themselves
    /// (bark.helm.jolt), and, when the Captain right-clicks them, a promise to stay awake (bark.helm.poked) in place of
    /// the usual helm report.
    /// </summary>
    internal static class HelmDrowsiness
    {
        private const string Phase = "Chatter";

        internal static void On(Crewman pilot, DrowseEvent ev)
        {
            if (pilot == null || !CrewSpeech.Enabled)
                return;
            string key;
            switch (ev)
            {
                case DrowseEvent.Warn: key = "bark.helm.drowsy"; break;
                case DrowseEvent.FellAsleep: key = "bark.helm.doze"; break;
                case DrowseEvent.Jolted: key = "bark.helm.jolt"; break;
                default: return;
            }
            // Forced past the speaker gap: these are the Captain's cue that the helm is unattended (the warning
            // already comes on only some microsleeps, PilotDrowsiness.WarnChance).
            string said = ChatterSystem.TrySay(pilot, key, new LineContext().Set("time", CrewChats.TimeOfDay()), 1, null, 0, force: true);
            CrewDebugLog.Debug(Phase, key + " " + pilot.Name + ": " + said);
        }

        /// <summary>Whether a right-click on <paramref name="c"/> pokes them rather than hailing them.</summary>
        internal static bool Pokes(Crewman c)
        {
            var ap = Autopilot.Instance;
            return c != null && ap != null && ap.DrowsyPilot == c;
        }

        /// <summary>Whether <paramref name="c"/> is the pilot, asleep at the wheel: they don't answer a look.</summary>
        internal static bool AsleepAtHelm(Crewman c) => Pokes(c) && Autopilot.Instance.drowsiness.Asleep;

        /// <summary>The Captain pokes the drowsy pilot awake. Returns what was said, or why nothing happened.</summary>
        internal static string Poke(Crewman pilot)
        {
            var ap = Autopilot.Instance;
            if (!Pokes(pilot))
                return "not a drowsy pilot";
            var was = ap.PokePilot();
            PilotReports.Reset();
            if (!CrewSpeech.Enabled)
                return "poked (" + was + "), chatter off";
            string state = was == PilotDrowsiness.Phase.Asleep ? "asleep" : was == PilotDrowsiness.Phase.Groggy ? "groggy" : "alert";
            string said = ChatterSystem.TrySay(pilot, "bark.helm.poked", new LineContext().Set("was", state).Set("time", CrewChats.TimeOfDay()),
                1, null, 0, force: true);
            CrewDebugLog.Debug(Phase, "bark.helm.poked " + pilot.Name + " (" + state + "): " + said);
            return "poked (" + state + "): " + said;
        }

        /// <summary>Harness: poke whoever is the drowsy pilot.</summary>
        internal static string PokeForHarness() => Poke(Autopilot.Instance?.DrowsyPilot);

        /// <summary>Harness: the drowsy pilot nods off now (they must be exhausted and steering).</summary>
        internal static string ForceMicrosleepForHarness()
        {
            var ap = Autopilot.Instance;
            var pilot = ap?.DrowsyPilot;
            if (pilot == null)
                return "no drowsy pilot";
            ap.drowsiness.ForceSleep(ap.controller.Output);
            On(pilot, DrowseEvent.FellAsleep);
            return "asleep for " + ap.drowsiness.PhaseLeft.ToString("0.0") + " s, wheel sagging to " + ap.drowsiness.Slump.ToString("0.00");
        }
    }
}
