using System.Collections.Generic;
using System.Runtime.CompilerServices;
using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    public sealed class SailGroupMembersWindow : KitWindow
    {
        public override string WindowKey => "SailGroupMembersWindow";
        protected override string Title => "Group Members";
        protected override Rect DefaultRect => new Rect(860, 20, 320, 400);
        protected override float RefreshSeconds => 0.5f;

        private KitLabel _header;
        private SailGroup _builtGroup;
        private readonly List<KitLabel> _memberLabels = new List<KitLabel>();
        private readonly List<ICommonSailActions> _members = new List<ICommonSailActions>();

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        // Rebuilt when the selected group, its member count or the vessel's sails change.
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
                return RuntimeHelpers.GetHashCode(group) ^ (group.MemberIdentifiers.Count * 7919) ^ (manager.AllSails.Count * 104729);
            }
        }

        protected override void Build(KitPanel body)
        {
            _memberLabels.Clear();
            _members.Clear();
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

            foreach (var member in group.GetMembers(manager.AllSails))
            {
                var sail = member;
                var row = body.Row();
                row.Go.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
                var label = row.Label(sail.getSailName(), KitTextStyle.Body, TextAnchor.MiddleLeft);
                label.Size(flexibleWidth: 1f);
                _memberLabels.Add(label);
                _members.Add(sail);
                row.Button("−", () => Manager.RemoveSailFromGroup(group, sail), 28f);
            }
        }

        protected override void Refresh()
        {
            if (_builtGroup == null || _header == null)
                return;
            _header.Set("Members: " + _builtGroup.Name);
            for (int i = 0; i < _memberLabels.Count; i++)
                _memberLabels[i].Set(_members[i].getSailName());
        }
    }
}
