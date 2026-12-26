using System;
using SailwindVirtualCrew.Core;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SailwindVirtualCrew.UI
{
    /// <summary>What a window's ship preview shows. Asked every refresh, so the answers follow the window's selection.</summary>
    internal sealed class ShipPreviewSource
    {
        /// <summary>What the picture is of ("Port Beam", "Sails Now").</summary>
        internal Func<string> Caption;
        /// <summary>What to draw a sail as; null when the orders leave it alone.</summary>
        internal Func<ICommonSailActions, RigSailState> State;
        /// <summary>Whether a sail is in the window's selection.</summary>
        internal Func<ICommonSailActions, bool> Marked;
        internal Action<ICommonSailActions> Clicked;
        /// <summary>
        /// Where the wind comes from, in degrees off the bow, positive from starboard; null draws no arrow. Unless a
        /// window says otherwise, the wind as it is now.
        /// </summary>
        internal Func<float?> WindFrom = WindNow;

        // The apparent wind, as the Piloting window shows it: only while there is a pilot at the helm to tell it.
        private static float? WindNow() =>
            VirtualCrewManager.Instance.ActivePilotTask != null && WindAngleUtils.TryGetApparentWindAngle(out float angle) ? angle : (float?)null;
    }

    /// <summary>
    /// The whole-boat picture (<see cref="KitRigPicture"/>) docked outside a window's right edge, where the window's
    /// scrolling doesn't move it; on the left when the screen has no room at the right. Only the front window shows
    /// its own. The boat in the title bar opens and closes it, for every window alike.
    /// </summary>
    internal sealed class KitShipPreview
    {
        private const float Width = 280f, Height = 500f, LeastWidth = 190f, LeastHeight = 240f;
        private const float Gap = 2f, HeaderHeight = 24f, Padding = 6f;

        private readonly ShipPreviewSource _source;
        private readonly RectTransform _box;
        private readonly Image _back, _header;
        private readonly Text _caption;
        private readonly KitRigPicture _picture;
        private readonly ShipPreviewToggle _toggle;

        internal KitShipPreview(ShipPreviewSource source, RectTransform panel, Transform windowHeader)
        {
            _source = source;

            // A child of the window's panel, so it moves with the window (and drags it), but placed outside it.
            _box = KitElement.NewRect("ShipPreview", panel);
            _box.anchorMin = _box.anchorMax = _box.pivot = new Vector2(0f, 1f);
            _back = _box.gameObject.AddComponent<Image>();
            var header = KitElement.NewRect("Header", _box);
            header.anchorMin = new Vector2(0f, 1f);
            header.anchorMax = Vector2.one;
            header.offsetMin = new Vector2(0f, -HeaderHeight);
            header.offsetMax = Vector2.zero;
            _header = header.gameObject.AddComponent<Image>();
            _caption = KitElement.NewText(header, 16, TextAnchor.MiddleCenter, labelFont: true);
            KitElement.Stretch((RectTransform)_caption.transform, 4f, 0f, 4f, 0f);
            _caption.resizeTextForBestFit = true;
            _caption.resizeTextMinSize = 10;
            _caption.resizeTextMaxSize = 16;
            _caption.verticalOverflow = VerticalWrapMode.Truncate;
            _picture = new KitRigPicture(_box, source);
            KitElement.Stretch((RectTransform)_picture.Go.transform, Padding, Padding, Padding, HeaderHeight + Padding);
            _box.gameObject.SetActive(false);

            var toggle = KitElement.NewRect("ShipPreviewToggle", windowHeader);
            toggle.anchorMin = new Vector2(1f, 0f);
            toggle.anchorMax = Vector2.one;
            toggle.pivot = new Vector2(1f, 0.5f);
            toggle.sizeDelta = new Vector2(HeaderHeight, 0f);
            toggle.anchoredPosition = new Vector2(-HeaderHeight, 0f); // beside the close box
            _toggle = toggle.gameObject.AddComponent<ShipPreviewToggle>();
        }

        /// <summary>Shows, hides and places the preview.</summary>
        /// <param name="window">The window's place on the screen, from the top left.</param>
        internal void Tick(bool front, Rect window)
        {
            bool show = front && ShipPreviewToggle.Open && VirtualCrewManager.Instance.AllSails.Count > 0;
            if (_box.gameObject.activeSelf != show)
                _box.gameObject.SetActive(show);
            if (!show)
                return;

            string caption = _source.Caption();
            if (_caption.text != caption)
                _caption.text = caption;

            float right = Screen.width - window.xMax - Gap, left = window.x - Gap;
            bool onRight = right >= LeastWidth || right >= left;
            float width = Mathf.Clamp(onRight ? right : left, LeastWidth, Width);
            float height = Mathf.Clamp(Screen.height, LeastHeight, Height);
            // Level with the window's top, but all of it on the screen.
            float top = Mathf.Clamp(window.y, 0f, Mathf.Max(0f, Screen.height - height));
            var at = new Vector2(onRight ? window.width + Gap : -Gap - width, window.y - top);
            var size = new Vector2(width, height);
            if (_box.anchoredPosition != at) _box.anchoredPosition = at;
            if (_box.sizeDelta != size) _box.sizeDelta = size;
        }

        internal void ApplyTheme()
        {
            _back.color = KitTheme.Window;
            _header.color = KitTheme.Header;
            _caption.font = KitTheme.LabelFont;
            _caption.color = KitTheme.Text;
            _picture.ApplyTheme();
            _toggle.SetVerticesDirty();
        }
    }

    /// <summary>The boat in a window's title bar that opens and closes the ship preview; lit while it is open.</summary>
    internal sealed class ShipPreviewToggle : MaskableGraphic, IPointerDownHandler, IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler
    {
        // Stored in the BepInEx config, so it survives restarting the game.
        internal static bool Open => Plugin.ShipPreviewOpen == null || Plugin.ShipPreviewOpen.Value;

        private bool _drawnOpen;

        private void Update()
        {
            if (_drawnOpen != Open)
                SetVerticesDirty();
        }

        // Taken here, or the title bar would take the press and the click would never come.
        public void OnPointerDown(PointerEventData e) { }

        public void OnPointerClick(PointerEventData e)
        {
            if (Plugin.ShipPreviewOpen != null)
                Plugin.ShipPreviewOpen.Value = !Open;
            KitTooltip.Show(this, Hint);
        }

        public void OnPointerEnter(PointerEventData e) => KitTooltip.Show(this, Hint);
        public void OnPointerExit(PointerEventData e) => KitTooltip.Hide(this);

        private static string Hint => Open ? "Hide the ship preview" : "Show the ship preview";

        protected override void OnDisable()
        {
            base.OnDisable();
            KitTooltip.Hide(this);
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            _drawnOpen = Open;
            var r = rectTransform.rect;
            // The whole square takes the pointer; it is lit while the preview is open.
            SailDrawing.Block(vh, r.xMin + 2f, r.yMin + 2f, r.xMax - 2f, r.yMax - 2f, Open ? KitTheme.ButtonSelected : KitTheme.Button);
            var c = r.center;
            var ink = SailPictureGraphic.Ink;
            SailDrawing.Fill(vh, new[] { c + new Vector2(-7f, -3f), c + new Vector2(7f, -3f), c + new Vector2(4f, -7f), c + new Vector2(-5f, -7f) }, ink);
            SailDrawing.Fill(vh, new[] { c + new Vector2(-1f, 7f), c + new Vector2(-1f, -1.5f), c + new Vector2(-6f, -1.5f) }, ink);
            SailDrawing.Fill(vh, new[] { c + new Vector2(1f, 6f), c + new Vector2(1f, -1.5f), c + new Vector2(6f, -1.5f) }, ink);
        }
    }
}
