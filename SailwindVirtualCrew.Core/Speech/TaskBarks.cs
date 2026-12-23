using System.Collections.Generic;
using System.Text;

namespace SailwindVirtualCrew.Core
{
    /// <summary>The line sections another mod's task may have for the crewman starting it, in the order they're tried.</summary>
    public static class TaskBarks
    {
        /// <summary>The fallback for a task with no lines of its own.</summary>
        public const string General = "bark.task";

        /// <summary>"Serve gun" done by a ServeGunTask: bark.task.serve_gun, then bark.task.serveguntask, then bark.task.</summary>
        public static IEnumerable<string> Sections(string label, string typeName)
        {
            string slug = Slug(label);
            if (slug.Length > 0) yield return General + "." + slug;
            if (!string.IsNullOrEmpty(typeName)) yield return General + "." + typeName.ToLowerInvariant();
            yield return General;
        }

        /// <summary>
        /// The section for a crewman starting a mod's downtime activity: "shanty.sing" is bark.downtime.shanty.sing.
        /// Anything a section name can't hold becomes an underscore ("my-mod.sing": bark.downtime.my_mod.sing).
        /// </summary>
        public static string Downtime(string activityId)
        {
            var sb = new StringBuilder("bark.downtime.");
            foreach (char c in activityId ?? "")
                sb.Append(char.IsLetterOrDigit(c) || c == '.' ? char.ToLowerInvariant(c) : '_');
            return sb.ToString();
        }

        /// <summary>Lower case, with each run of anything but letters and digits as one underscore.</summary>
        public static string Slug(string label)
        {
            var sb = new StringBuilder();
            foreach (char c in label ?? "")
            {
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
                else if (sb.Length > 0 && sb[sb.Length - 1] != '_') sb.Append('_');
            }
            return sb.ToString().TrimEnd('_');
        }
    }
}
