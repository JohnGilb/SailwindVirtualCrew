using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the crew say for operations (docs/CrewApi.md, First officer: operations): op.&lt;id&gt;.&lt;suffix&gt; when the
    /// operation's mod gave those lines, else the general op.&lt;suffix&gt;; said by the first officer, else a hand.
    /// </summary>
    internal static class OperationLines
    {
        internal const string Phase = "Operations";

        internal static string Section(string id, string suffix)
        {
            string own = "op." + id + "." + suffix;
            if (CrewSpeech.Lines?.Section(own) != null) return own;
            string general = "op." + suffix;
            return CrewSpeech.Lines?.Section(general) != null ? general : null;
        }

        internal static string Say(CrewOperation op, string suffix, IDictionary<string, string> tokens)
        {
            string section = Section(op.Id, suffix);
            if (section == null)
                return null;
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null)
                return null;
            Crewman speaker = mgr.FirstOfficer
                ?? mgr.Crew.FirstOrDefault(c => mgr.IsDeckhandCapable(c) && !(c.CurrentTask?.IsRest ?? false));
            if (speaker == null)
                return null;
            string said = ChatterSystem.TrySay(speaker, section, Context(tokens), 1, null, 0, force: true);
            CrewDebugLog.Debug(Phase, op.Id + " [" + section + "]: " + (said ?? "(nothing said)"));
            return said;
        }

        /// <summary>A mod's line for one crewman (the API's Crew.Say): whether it was said.</summary>
        internal static bool SayFor(Crewman speaker, string section, IDictionary<string, string> tokens) =>
            CrewSpeech.Enabled && CrewSpeech.Lines != null
            && ChatterSystem.TrySay(speaker, section, Context(tokens), 1, null, 0, force: true).StartsWith("said");

        private static LineContext Context(IDictionary<string, string> tokens)
        {
            var ctx = new LineContext();
            if (tokens != null)
                foreach (var kv in tokens)
                    if (!string.IsNullOrEmpty(kv.Key)) ctx.Set(kv.Key, kv.Value);
            return ctx;
        }
    }
}
