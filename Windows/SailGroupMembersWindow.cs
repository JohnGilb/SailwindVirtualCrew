using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The selected group's sails: a check box for every sail on the ship, and the members that are no longer on her (sold,
    /// or replaced by a shipyard or another mod), to take out.
    /// </summary>
    public sealed class SailGroupMembersWindow : KitWindow
    {
        public override string WindowKey => "SailGroupMembersWindow";
        protected override string Title => "Group Members";
        protected override Rect DefaultRect => new Rect(860, 20, 320, 400);
        protected override float RefreshSeconds => 0.5f;

        private KitLabel _header;
        private SailGroup _builtGroup;
        private readonly List<KeyValuePair<ICommonSailActions, KitToggle>> _toggles = new List<KeyValuePair<ICommonSailActions, KitToggle>>();

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        // Rebuilt when the selected group, its member count or the vessel's sails (or their names) change.
        protected override int StructureVersion
        {
            get
            {
                var manager = Manager;
                var group = manager.SelectedGroup;
                if (group == null)
                    return -1;
                if (group.IsAllSails)
                    return -2;
                int hash = RuntimeHelpers.GetHashCode(group) * 31 + group.MemberIdentifiers.Count;
                var sails = manager.AllSails;
                for (int i = 0; i < sails.Count; i++)
                    hash = (hash * 31 + RuntimeHelpers.GetHashCode(sails[i])) * 31 + (sails[i].FriendlyName?.GetHashCode() ?? 0);
                return hash;
            }
        }

        protected override void Build(KitPanel body)
        {
            _toggles.Clear();
            _header = null;
            var manager = Manager;
            var group = manager.SelectedGroup;
            _builtGroup = group;
            body.Space(4);

            if (group == null)
            {
                body.Label("No group selected.");
                return;
            }

            _header = body.Label("Members: " + group.Name);

            if (group.IsAllSails)
            {
                body.Label("All sails — managed automatically.");
                return;
            }

            foreach (var sail in manager.AllSails)
            {
                var s = sail;
                _toggles.Add(new KeyValuePair<ICommonSailActions, KitToggle>(s, body.Toggle(s.getSailName(), group.Contains(s), on =>
                {
                    if (on) Manager.AddSailToGroup(group, s);
                    else Manager.RemoveSailFromGroup(group, s);
                })));
            }

            var missing = group.MissingMembers(manager.AllSails).ToList();
            if (missing.Count == 0)
                return;
            body.Space(4);
            body.Label("No longer on this ship:");
            foreach (string identifier in missing)
            {
                string id = identifier;
                var row = body.Row();
                row.Go.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
                row.Label(manager.Vessels.TryGetSailName(id, out string name) ? name : id, KitTextStyle.Body, TextAnchor.MiddleLeft)
                    .Size(flexibleWidth: 1f);
                row.Button("−", () => Manager.RemoveSailFromGroup(group, id), 28f);
            }
        }

        protected override void Refresh()
        {
            if (_builtGroup == null || _header == null)
                return;
            _header.Set("Members: " + _builtGroup.Name);
            foreach (var toggle in _toggles)
                toggle.Value.Value = _builtGroup.Contains(toggle.Key);
        }
    }
}
