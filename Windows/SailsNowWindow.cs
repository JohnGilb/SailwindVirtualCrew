using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The whole ship's sails as they are now, as big as the player makes the window. The sail selected in Deck Orders and the group
    /// selected in Sail Groups are marked while those windows are open; clicking a sail selects it there.
    /// </summary>
    public sealed class SailsNowWindow : KitWindow
    {
        public override string WindowKey => "SailsNowWindow";
        protected override string Title => "Sails Now";
        protected override Rect DefaultRect => new Rect(860, 60, 300, 540);
        protected override float MinHeight => 220f;

        private KitCustom _picture;
        private float _height = -1f;
        private CrewWindow _deckOrders;
        private SailGroupsWindow _groups;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;
        private static bool HasSails => Manager.AllSails.Count > 0;

        protected override int StructureVersion => HasSails ? 1 : 0;

        protected override void Awake()
        {
            base.Awake();
            _deckOrders = GetComponent<CrewWindow>();
            _groups = GetComponent<SailGroupsWindow>();
        }

        protected override void Build(KitPanel body)
        {
            _picture = null;
            _height = -1f;
            if (!HasSails)
            {
                body.Label("No sails to show.");
                return;
            }
            var source = new ShipPreviewSource { State = KitRigPicture.Now, Marked = IsMarked, Clicked = Select };
            _picture = body.Add(parent =>
            {
                var rig = new KitRigPicture(parent, source);
                return new KitCustom(rig.Go, rig.ApplyTheme);
            });
            FillHeight();
        }

        private bool IsMarked(ICommonSailActions sail) =>
            _deckOrders && _deckOrders.IsVisible && _deckOrders.SelectedSail == sail
            || _groups && _groups.IsVisible && Manager.SelectedGroup != null && Manager.SelectedGroup.Contains(sail);

        // In whichever is open; with neither, Deck Orders opens for it.
        private void Select(ICommonSailActions sail)
        {
            if (_groups && _groups.IsVisible)
                _groups.SelectNextGroupOf(sail);
            if (!_deckOrders || _groups && _groups.IsVisible && !_deckOrders.IsVisible)
                return;
            if (!_deckOrders.IsVisible)
                _deckOrders.SetVisible(true);
            _deckOrders.SelectOrDeselect(sail);
        }

        protected override void OnResized() => FillHeight();

        private void FillHeight()
        {
            if (_picture == null) return;
            float height = Mathf.Floor(Mathf.Max(120f, BodyHeight - 4f));
            if (Mathf.Approximately(height, _height)) return;
            _height = height;
            _picture.Size(height: height, flexibleWidth: 1f);
        }
    }
}
