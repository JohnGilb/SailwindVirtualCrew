using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core.Json
{
    /// <summary>
    /// The save's sections, one per service (architecture steps 6 and 8): a layout names each section and the save
    /// members it holds. <see cref="Split"/> groups a flat save (as a parsed tree) into sections; <see cref="Merge"/>
    /// flattens them again. Members no section names go in <see cref="OtherSection"/>, so nothing is lost; sections
    /// this build does not know (a newer version's, another mod's) are handed back so they can be written again.
    /// </summary>
    public static class SaveSections
    {
        public const string OtherSection = "other";

        public static Dictionary<string, object> Split(Dictionary<string, object> flat,
                                                       IReadOnlyDictionary<string, string[]> layout,
                                                       IDictionary<string, object> keepSections = null)
        {
            if (flat == null) throw new ArgumentNullException(nameof(flat));
            if (layout == null) throw new ArgumentNullException(nameof(layout));
            var owner = new Dictionary<string, string>();
            foreach (var section in layout)
                foreach (string member in section.Value)
                    owner[member] = section.Key;

            var sections = new Dictionary<string, object>();
            if (keepSections != null)
                foreach (var kept in keepSections)
                    if (!layout.ContainsKey(kept.Key) && kept.Key != OtherSection)
                        sections[kept.Key] = kept.Value;

            foreach (var member in flat)
            {
                string key = owner.TryGetValue(member.Key, out string s) ? s : OtherSection;
                if (!sections.TryGetValue(key, out object node) || !(node is Dictionary<string, object> section))
                    sections[key] = section = new Dictionary<string, object>();
                section[member.Key] = member.Value;
            }
            return sections;
        }

        /// <summary>Flattens sections; <paramref name="unknownSections"/> gets those the layout does not name.</summary>
        public static Dictionary<string, object> Merge(Dictionary<string, object> sections,
                                                       IReadOnlyDictionary<string, string[]> layout,
                                                       out Dictionary<string, object> unknownSections)
        {
            if (sections == null) throw new ArgumentNullException(nameof(sections));
            if (layout == null) throw new ArgumentNullException(nameof(layout));
            var flat = new Dictionary<string, object>();
            unknownSections = new Dictionary<string, object>();
            foreach (var section in sections.OrderBy(s => s.Key, StringComparer.Ordinal))
            {
                if (!layout.ContainsKey(section.Key) && section.Key != OtherSection)
                {
                    unknownSections[section.Key] = section.Value;
                    continue;
                }
                if (section.Value is Dictionary<string, object> members)
                    foreach (var member in members)
                        flat[member.Key] = member.Value;
            }
            return flat;
        }

        /// <summary>An object as a parsed tree (its JSON, read back).</summary>
        public static Dictionary<string, object> ToTree(object value) =>
            JsonData.Parse(JsonData.Serialize(value)) as Dictionary<string, object>;
    }
}
