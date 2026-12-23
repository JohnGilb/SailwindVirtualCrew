using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SailwindVirtualCrew.UI
{
    /// <summary>Which edges of a window the player can drag to resize it.</summary>
    [System.Flags]
    public enum KitResize
    {
        None = 0,
        Horizontal = 1,
        Vertical = 2,
        Both = Horizontal | Vertical,
    }

    /// <summary>
    /// A retained-mode uGUI window (architecture step 10). The frame (title bar, drag, resize, screen clamp,
    /// position lock and persistence, bring-to-front, scrolling, hotkey suppression while typing) is here; a view
    /// only builds its widgets and updates them:
    /// <list type="bullet">
    /// <item><see cref="Build"/> makes the widgets, once and again whenever <see cref="StructureVersion"/> changes,
    /// the view calls <see cref="RequestRebuild"/> (a list gained a row, a mode changed), or the window is resized
    /// across one of its <see cref="WidthBreakpoints"/>.</item>
    /// <item><see cref="Refresh"/> updates the widgets' values (text, enabled, selected) from the snapshot it shows,
    /// at most every <see cref="RefreshSeconds"/> and right after the player uses a widget.</item>
    /// </list>
    /// Resizing: the right edge, the bottom edge and the corner grip are drag handles that sit over the window's
    /// padding, so they take no room from the content. Double-clicking the corner or bottom edge fits the height to
    /// the content; double-clicking the right edge restores the default width. The window never gets narrower than
    /// its content's fixed-width widgets need (<see cref="LayoutUtility.GetMinWidth"/>), so nothing is clipped.
    /// Hidden, a window costs one check a frame; shown and unchanging, it does nothing between refreshes.
    /// </summary>
    public abstract class KitWindow : MonoBehaviour, IWindowPosition
    {
        private const float HeaderHeight = 24f;
        private const float Padding = 6f;
        private const float BottomInset = Padding + 2f;
        private const float EdgeHit = 6f;
        private const float GripSize = 14f;
        private const float BreakpointHysteresis = 12f;
        // Left and right padding, the scroll area's right inset and the body's right padding.
        private const float HorizontalChrome = Padding * 2f + 2f + 2f;
        private const int BaseSortingOrder = 900;
        private static int _frontOrder = BaseSortingOrder;
        private static readonly List<KitWindow> _all = new List<KitWindow>();
        private static readonly List<RaycastResult> _hits = new List<RaycastResult>();
        private static int _pointerFrame = -1;
        private static Texture2D _gripTexture;

        // Named as before (the harness and the window launcher find windows by this field and SetVisible).
        protected bool showWindow;

        private Rect _rect;
        private float _userHeight;
        private float _userWidth;
        private float _contentMinWidth;
        private int _measureFrame = -1;
        private int _widthTier;
        private GameObject _root;
        private Canvas _canvas;
        private RectTransform _panel;
        private Image _panelImage, _headerImage;
        private RawImage _grip;
        private readonly List<FrameInput> _edges = new List<FrameInput>();
        private Text _titleText;
        private ScrollRect _scroll;
        private KitPanel _body;
        private KitPanel _pinned;
        private KitPanel _footer;
        private KitShipPreview _preview;
        private float _fitHeight;
        private int _builtStructure = int.MinValue;
        private int _builtTheme = -1;
        private bool _rebuild = true;
        private float _nextRefresh;
        private readonly List<KitField> _fields = new List<KitField>();
        // A text box recreated by a rebuild while it was being typed in: its caret goes back once it has focus.
        private KitField _caretRestoreField;
        private int _caretRestore;
        private float _caretRestoreUntil;
        private string _measureName;

        // ------------------------------------------------------------------ what a view supplies

        public abstract string WindowKey { get; }
        protected abstract string Title { get; }
        /// <summary>Where the window first opens (x, y from the top left) and its size.</summary>
        protected abstract Rect DefaultRect { get; }
        protected abstract void Build(KitPanel body);
        protected virtual void Refresh() { }
        /// <summary>Changes when what the view shows changes shape; a change rebuilds the widgets.</summary>
        protected virtual int StructureVersion => 0;
        protected virtual float RefreshSeconds => 0.25f;
        /// <summary>False for a window only the window layer hides (the launcher): no close button.</summary>
        protected virtual bool Closable => true;
        /// <summary>The title as it should read now (for titles that show a count or a name).</summary>
        protected virtual string CurrentTitle => Title;
        /// <summary>
        /// Height of a strip under the title that stays put while the body scrolls (column headings); 0 for none.
        /// Built by <see cref="BuildPinned"/> whenever the body is.
        /// </summary>
        protected virtual float PinnedHeight => 0f;
        protected virtual void BuildPinned(KitPanel pinned) { }

        /// <summary>Which ways the player may resize the window. An axis that is not resizable uses DefaultRect's size.</summary>
        protected virtual KitResize Resizable => KitResize.Both;
        /// <summary>
        /// The narrowest the player may make the window. The window is also never narrower than its content's
        /// fixed-width widgets need, whatever this says.
        /// </summary>
        protected virtual float MinWidth => 180f;
        protected virtual float MaxWidth => float.MaxValue;
        protected virtual float MinHeight => 80f;
        /// <summary>
        /// Window widths (ascending) at which the view lays itself out differently; crossing one rebuilds it with
        /// <see cref="WidthTier"/> set to how many of them the width has reached. Null for one layout at every width.
        /// </summary>
        protected virtual float[] WidthBreakpoints => null;
        /// <summary>Called after the window's size changes (a drag, a load, a rebuild that resized it).</summary>
        protected virtual void OnResized() { }

        /// <summary>False for a window the window layer (B) does not hide: a conversation, shown while it lasts.</summary>
        protected virtual bool OnWindowLayer => true;
        /// <summary>What the close box does; by default it hides the window.</summary>
        protected virtual void OnCloseClicked() => SetVisible(false);
        /// <summary>How far the mouse wheel scrolls the body (0: the wheel is the view's, as in a conversation).</summary>
        protected virtual float ScrollSensitivity => 40f;
        /// <summary>
        /// True for a window whose height follows its content (up to <see cref="MaxHeight"/> and the screen, then the
        /// body scrolls) instead of DefaultRect's height or the player's.
        /// </summary>
        protected virtual bool FitHeightToContent => false;
        protected virtual float MaxHeight => float.MaxValue;
        /// <summary>
        /// Where a window of this size sits (x, y from the top left), for a window placed by the view rather than the
        /// player (it cannot be dragged); null for one the player places.
        /// </summary>
        protected virtual Vector2? FixedPosition(Vector2 size) => null;
        /// <summary>
        /// Height of a strip under the body that stays put while the body scrolls (a help line); 0 for none. Built by
        /// <see cref="BuildFooter"/> whenever the body is.
        /// </summary>
        protected virtual float FooterHeight => 0f;
        protected virtual void BuildFooter(KitPanel footer) { }
        /// <summary>
        /// The ship picture docked beside the window while it is the front one, with a switch in the title bar; null for
        /// none. Asked for once, when the window is made.
        /// </summary>
        internal virtual ShipPreviewSource ShipPreview => null;

        // ------------------------------------------------------------------ visibility

        public bool IsVisible => showWindow;

        public void SetVisible(bool visible)
        {
            showWindow = visible;
            if (visible)
            {
                _nextRefresh = 0f;
                BringToFront();
            }
            UpdateVisibility();
        }

        public void ToggleWindow() => SetVisible(!showWindow);

        // ------------------------------------------------------------------ position (saved with the game)

        public float[] GetPosition() => new[] { _rect.x, _rect.y, _userHeight, _userWidth };
        public float[] GetDefaultPosition() => new[] { DefaultRect.x, DefaultRect.y, 0f, 0f };
        public void SetPosition(float x, float y, float userHeight, float userWidth = 0f)
        {
            _rect.x = x;
            _rect.y = y;
            _userHeight = userHeight;
            _userWidth = userWidth;
            ApplyRect();
        }

        // ------------------------------------------------------------------ for views

        protected void RequestRebuild() => _rebuild = true;

        /// <summary>How many of <see cref="WidthBreakpoints"/> the window's width has reached (0 below the first).</summary>
        protected int WidthTier => _widthTier;

        /// <summary>The window's current size.</summary>
        protected Vector2 WindowSize => new Vector2(_rect.width, _rect.height);

        /// <summary>The width the body's widgets have to lay out in.</summary>
        protected float BodyWidth => _rect.width - HorizontalChrome;

        /// <summary>The height of the scrolling body's viewport.</summary>
        protected float BodyHeight => _rect.height - HeaderHeight - Padding - Mathf.Max(0f, PinnedHeight) - BottomChrome;

        // Under the body: the bottom padding, and the footer with a gap above it.
        private float BottomChrome => BottomInset + (FooterHeight > 0f ? FooterHeight + Padding : 0f);

        /// <summary>Scrolls the body so <paramref name="target"/> (one of its widgets) is in view.</summary>
        protected void ScrollIntoView(RectTransform target)
        {
            if (!target || _scroll == null || !_scroll.viewport)
                return;
            var content = _scroll.content;
            float viewport = _scroll.viewport.rect.height;
            float overflow = content.rect.height - viewport;
            if (overflow <= 0f)
                return;
            // The target's top and bottom, measured down from the content's top.
            var corners = new Vector3[4];
            target.GetWorldCorners(corners);
            Vector3 top = content.InverseTransformPoint(corners[1]);
            Vector3 bottom = content.InverseTransformPoint(corners[0]);
            float contentTop = content.rect.yMax;
            float from = contentTop - top.y, to = contentTop - bottom.y;
            float shown = content.anchoredPosition.y; // how far the content is scrolled up
            if (from < shown)
                shown = from;
            else if (to > shown + viewport)
                shown = to - viewport;
            shown = Mathf.Clamp(shown, 0f, overflow);
            if (!Mathf.Approximately(shown, content.anchoredPosition.y))
                content.anchoredPosition = new Vector2(content.anchoredPosition.x, shown);
        }

        /// <summary>After a widget is used: refresh on this frame's update.</summary>
        internal void AfterInput() => _nextRefresh = 0f;

        /// <summary>A text field; while it has focus the mod's hotkeys stay quiet.</summary>
        protected KitField Field(KitPanel panel, string text, System.Action<string> changed = null, string placeholder = null)
        {
            var field = panel.Field(text, changed, placeholder);
            _fields.Add(field);
            return field;
        }

        /// <summary>
        /// A column on its own canvas, for values that change every refresh (a heading, a stamina bar), so updating
        /// them does not rebuild the rest of the window's geometry.
        /// </summary>
        protected KitPanel LivePanel(KitPanel parent)
        {
            var panel = parent.Column();
            panel.Go.AddComponent<Canvas>();
            panel.Go.AddComponent<GraphicRaycaster>();
            return panel;
        }

        // ------------------------------------------------------------------ Unity

        protected virtual void Awake()
        {
            _measureName = "UI." + GetType().Name;
            _all.Add(this);
            _rect = DefaultRect;
            _widthTier = TierFor(_rect.width, 0);
            EnsureUi();
            UpdateVisibility();
        }

        private void RestoreFocus(KitField field, int caret)
        {
            var input = field.Input;
            if (!input || EventSystem.current == null)
                return;
            EventSystem.current.SetSelectedGameObject(field.Go);
            input.ActivateInputField();
            // Activation (a later update) selects the whole text, so the next key would replace it: put the caret
            // back where it was once the field has focus again.
            _caretRestoreField = field;
            _caretRestore = caret;
            _caretRestoreUntil = Time.unscaledTime + 1f;
        }

        private void TickCaretRestore()
        {
            var field = _caretRestoreField;
            if (field == null)
                return;
            if (!field.Input || Time.unscaledTime > _caretRestoreUntil)
            {
                _caretRestoreField = null;
                return;
            }
            if (!field.IsFocused)
                return;
            field.Input.caretPosition = Mathf.Clamp(_caretRestore, 0, field.Input.text.Length);
            _caretRestoreField = null;
        }

        protected virtual void OnDestroy()
        {
            _all.Remove(this);
            TextInputHotkeySuppressor.SetTyping(WindowKey, false);
            KitTooltip.HideAll();
            if (_root)
                Destroy(_root);
        }

        protected virtual void Update()
        {
            EnsureUi();
            UpdateVisibility();
            bool active = _root.activeSelf;
            bool typing = false;
            if (active)
                for (int i = 0; i < _fields.Count; i++)
                    if (_fields[i].IsFocused) { typing = true; break; }
            // Still waiting for a recreated text box to take its focus back: the player is typing all the same.
            TextInputHotkeySuppressor.SetTyping(WindowKey, typing || (active && _caretRestoreField != null));
            TickCaretRestore();
            if (!active)
                return;

            RaiseUsedWindow();
            _preview?.Tick(IsFront, _rect);

            KitButton.FitPending();
            // The layout of a rebuild runs at the end of its frame; its minimum width can be read on the next.
            if (_measureFrame >= 0 && Time.frameCount > _measureFrame)
                MeasureContent();
            if (FitHeightToContent)
                FitHeight();

            KitTheme.Poll();
            int structure = StructureVersion;
            bool rebuild = _rebuild || structure != _builtStructure;
            bool refresh = rebuild || Time.unscaledTime >= _nextRefresh;
            bool theme = KitTheme.Version != _builtTheme;
            if (!rebuild && !refresh && !theme)
                return;

            using (PerformanceInstrumentation.MeasureUGui(_measureName))
            {
                if (rebuild)
                {
                    _rebuild = false;
                    _builtStructure = structure;
                    // A rebuild recreates the text boxes; one being typed in keeps its focus and caret, or the
                    // player's next keystrokes would land on the game and the mod's hotkeys (P is Panic).
                    int focusedField = -1, caret = 0;
                    for (int i = 0; i < _fields.Count; i++)
                        if (_fields[i].IsFocused) { focusedField = i; caret = _fields[i].Input.caretPosition; break; }
                    _fields.Clear();
                    _body.Clear();
                    if (_pinned != null)
                    {
                        _pinned.Clear();
                        BuildPinned(_pinned);
                    }
                    if (_footer != null)
                    {
                        _footer.Clear();
                        BuildFooter(_footer);
                    }
                    Build(_body);
                    if (focusedField >= 0 && focusedField < _fields.Count)
                        RestoreFocus(_fields[focusedField], caret);
                    ApplyRect(); // a view may size itself to what it shows (DefaultRect's width)
                    _measureFrame = Time.frameCount;
                    theme = true;
                }
                if (refresh)
                {
                    _nextRefresh = Time.unscaledTime + RefreshSeconds;
                    Refresh();
                    string title = CurrentTitle;
                    if (_titleText.text != title) _titleText.text = title;
                }
                if (theme)
                {
                    ApplyTheme();
                    _measureFrame = Time.frameCount;
                }
                if (rebuild && FitHeightToContent)
                {
                    // Sized to the new content on this frame, not a frame or two later.
                    LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)_body.Go.transform);
                    FitHeight();
                    Refresh(); // places what depends on the layout (a choice scrolled into view)
                }
                else if (rebuild)
                    LayoutRebuilder.MarkLayoutForRebuild((RectTransform)_body.Go.transform);
            }
        }

        // ------------------------------------------------------------------ frame

        private void EnsureUi()
        {
            if (_root)
                return;
            EnsureEventSystem();

            _root = new GameObject("VC_" + WindowKey + "_uGUI");
            _root.transform.SetParent(transform, false);
            _canvas = _root.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = ++_frontOrder;
            _root.AddComponent<GraphicRaycaster>();

            _panel = KitElement.NewRect("Panel", _root.transform);
            _panel.anchorMin = _panel.anchorMax = new Vector2(0f, 1f);
            _panel.pivot = new Vector2(0f, 1f);
            _panelImage = _panel.gameObject.AddComponent<Image>();
            _panel.gameObject.AddComponent<FrameInput>().Init(this, FrameInput.Kind.Move);

            var header = KitElement.NewRect("Header", _panel);
            header.anchorMin = new Vector2(0f, 1f);
            header.anchorMax = new Vector2(1f, 1f);
            header.pivot = new Vector2(0.5f, 1f);
            header.offsetMin = new Vector2(0f, -HeaderHeight);
            header.offsetMax = Vector2.zero;
            _headerImage = header.gameObject.AddComponent<Image>();
            header.gameObject.AddComponent<FrameInput>().Init(this, FrameInput.Kind.Move);
            _titleText = KitElement.NewText(header, 16, TextAnchor.MiddleCenter, labelFont: true);
            // Clear of the close box, and shrinking rather than wrapping out of the bar when the window is narrow.
            KitElement.Stretch((RectTransform)_titleText.transform, HeaderHeight, 0f, HeaderHeight, 0f);
            _titleText.resizeTextForBestFit = true;
            _titleText.resizeTextMinSize = 10;
            _titleText.resizeTextMaxSize = 16;
            _titleText.verticalOverflow = VerticalWrapMode.Truncate;
            _titleText.text = Title;

            var close = KitElement.NewRect("Close", header);
            close.anchorMin = new Vector2(1f, 0f);
            close.anchorMax = new Vector2(1f, 1f);
            close.pivot = new Vector2(1f, 0.5f);
            close.sizeDelta = new Vector2(HeaderHeight, 0f);
            var closeHit = close.gameObject.AddComponent<Image>();
            closeHit.color = new Color(0f, 0f, 0f, 0f);
            var closeButton = close.gameObject.AddComponent<Button>();
            closeButton.transition = Selectable.Transition.None;
            KitElement.MouseOnly(closeButton);
            closeButton.onClick.AddListener(OnCloseClicked);
            var closeText = KitElement.NewText(close, 16, TextAnchor.MiddleCenter);
            closeText.text = "x";
            close.gameObject.SetActive(Closable);

            var preview = ShipPreview;
            if (preview != null)
            {
                _preview = new KitShipPreview(preview, _panel, header);
                KitElement.Stretch((RectTransform)_titleText.transform, HeaderHeight * 2f, 0f, HeaderHeight * 2f, 0f);
            }

            float pinnedHeight = Mathf.Max(0f, PinnedHeight);
            if (pinnedHeight > 0f)
            {
                var pinned = KitElement.NewRect("Pinned", _panel);
                pinned.anchorMin = new Vector2(0f, 1f);
                pinned.anchorMax = new Vector2(1f, 1f);
                pinned.pivot = new Vector2(0.5f, 1f);
                pinned.offsetMin = new Vector2(Padding, -(HeaderHeight + Padding + pinnedHeight));
                pinned.offsetMax = new Vector2(-Padding - 2f, -(HeaderHeight + Padding));
                _pinned = new KitPanel(this, pinned, horizontal: false);
                KitElement.Stretch((RectTransform)_pinned.Go.transform);
            }

            float footerHeight = Mathf.Max(0f, FooterHeight);
            if (footerHeight > 0f)
            {
                var footer = KitElement.NewRect("Footer", _panel);
                footer.anchorMin = Vector2.zero;
                footer.anchorMax = new Vector2(1f, 0f);
                footer.pivot = new Vector2(0.5f, 0f);
                footer.offsetMin = new Vector2(Padding, BottomInset);
                footer.offsetMax = new Vector2(-Padding - 2f, BottomInset + footerHeight);
                _footer = new KitPanel(this, footer, horizontal: false);
                KitElement.Stretch((RectTransform)_footer.Go.transform);
            }

            var scroll = KitElement.NewRect("Scroll", _panel);
            KitElement.Stretch(scroll, Padding, BottomChrome, Padding, HeaderHeight + Padding + pinnedHeight);
            _scroll = scroll.gameObject.AddComponent<ScrollRect>();
            _scroll.horizontal = false;
            _scroll.scrollSensitivity = ScrollSensitivity;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            var viewport = KitElement.NewRect("Viewport", scroll);
            KitElement.Stretch(viewport);
            viewport.gameObject.AddComponent<RectMask2D>();
            var hit = viewport.gameObject.AddComponent<Image>();
            hit.color = new Color(0f, 0f, 0f, 0f);
            viewport.gameObject.AddComponent<Raise>().Owner = this;

            _body = new KitPanel(this, viewport, horizontal: false);
            var fitter = _body.Go.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var bodyRect = (RectTransform)_body.Go.transform;
            _body.Go.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(0, 2, 0, 4);
            _scroll.viewport = viewport;
            _scroll.content = bodyRect;

            // The resize handles come last so they sit over the content's edges (they cover only the padding).
            var resizable = Resizable;
            if ((resizable & KitResize.Horizontal) != 0)
            {
                var right = KitElement.NewRect("ResizeRight", _panel);
                right.anchorMin = new Vector2(1f, 0f);
                right.anchorMax = new Vector2(1f, 1f);
                right.pivot = new Vector2(1f, 0.5f);
                right.offsetMin = new Vector2(-EdgeHit, GripSize);
                right.offsetMax = new Vector2(0f, -HeaderHeight);
                _edges.Add(Edge(right, FrameInput.Kind.ResizeRight));
            }
            if ((resizable & KitResize.Vertical) != 0)
            {
                var bottom = KitElement.NewRect("ResizeBottom", _panel);
                bottom.anchorMin = Vector2.zero;
                bottom.anchorMax = new Vector2(1f, 0f);
                bottom.pivot = new Vector2(0.5f, 0f);
                bottom.offsetMin = Vector2.zero;
                bottom.offsetMax = new Vector2(-GripSize, EdgeHit);
                _edges.Add(Edge(bottom, FrameInput.Kind.ResizeBottom));
            }
            if (resizable != KitResize.None)
            {
                var grip = KitElement.NewRect("ResizeGrip", _panel);
                grip.anchorMin = grip.anchorMax = new Vector2(1f, 0f);
                grip.pivot = new Vector2(1f, 0f);
                grip.sizeDelta = new Vector2(GripSize, GripSize);
                grip.anchoredPosition = Vector2.zero;
                _grip = grip.gameObject.AddComponent<RawImage>();
                _grip.texture = GripTexture;
                var kind = resizable == KitResize.Both ? FrameInput.Kind.ResizeCorner
                    : resizable == KitResize.Horizontal ? FrameInput.Kind.ResizeRight
                    : FrameInput.Kind.ResizeBottom;
                grip.gameObject.AddComponent<FrameInput>().Init(this, kind);
            }

            ApplyRect();
        }

        private FrameInput Edge(RectTransform rect, FrameInput.Kind kind)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.color = new Color(0f, 0f, 0f, 0f);
            var input = rect.gameObject.AddComponent<FrameInput>();
            input.Init(this, kind, image);
            return input;
        }

        // Three diagonal rows of dots in the bottom right corner, white so the theme colour tints them.
        private static Texture2D GripTexture
        {
            get
            {
                if (_gripTexture)
                    return _gripTexture;
                const int size = 14;
                var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
                var pixels = new Color32[size * size];
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        // y = 0 is the bottom row; d is the distance from the bottom right corner along the diagonal.
                        int d = (size - 1 - x) + y;
                        bool dot = (d == 3 || d == 7 || d == 11) && x % 2 == 1 && x > 1 && y < size - 2;
                        pixels[y * size + x] = dot ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 0);
                    }
                texture.SetPixels32(pixels);
                texture.Apply();
                _gripTexture = texture;
                return texture;
            }
        }

        private void ApplyTheme()
        {
            _builtTheme = KitTheme.Version;
            _panelImage.color = KitTheme.Window;
            _headerImage.color = KitTheme.Header;
            if (_grip) _grip.color = KitTheme.ResizeHandle;
            foreach (var edge in _edges)
                edge.ApplyTheme();
            _titleText.font = KitTheme.LabelFont;
            _titleText.color = KitTheme.Text;
            foreach (var text in _headerImage.GetComponentsInChildren<Text>(true))
            {
                if (text == _titleText) continue;
                text.font = KitTheme.ButtonFont;
                text.color = KitTheme.Text;
            }
            _body.ApplyTheme();
            _pinned?.ApplyTheme();
            _footer?.ApplyTheme();
            _preview?.ApplyTheme();
        }

        private void UpdateVisibility()
        {
            bool visible = showWindow && (!OnWindowLayer || WindowLayoutUtility.ModLayerVisible);
            if (_root && _root.activeSelf != visible)
            {
                _root.SetActive(visible);
                if (!visible)
                    KitTooltip.HideAll();
            }
        }

        // The narrowest the window may be: the view's minimum, or what its fixed-width widgets need.
        private float EffectiveMinWidth => Mathf.Max(MinWidth, _contentMinWidth);

        private void MeasureContent()
        {
            _measureFrame = -1;
            float min = LayoutUtility.GetMinWidth((RectTransform)_body.Go.transform);
            if (_pinned != null)
                min = Mathf.Max(min, LayoutUtility.GetMinWidth((RectTransform)_pinned.Go.transform));
            min = Mathf.Ceil(min + HorizontalChrome);
            if (Mathf.Approximately(min, _contentMinWidth))
                return;
            _contentMinWidth = min;
            ApplyRect();
        }

        private void ApplyRect()
        {
            if (!_panel)
                return;
            var d = DefaultRect;
            var resizable = Resizable;
            float oldWidth = _rect.width, oldHeight = _rect.height;

            float minWidth = EffectiveMinWidth;
            float maxWidth = Mathf.Max(minWidth, Mathf.Min(MaxWidth, Screen.width));
            float width = (resizable & KitResize.Horizontal) != 0 && _userWidth > 0f ? _userWidth : d.width;
            _rect.width = Mathf.Clamp(width, minWidth, maxWidth);
            // The layout tier follows the width asked for, not the content's floor: a wide layout may need more room
            // than its breakpoint, and the narrower layout it falls back to needs less.
            float asked = Mathf.Clamp(width, MinWidth, Mathf.Max(MinWidth, Mathf.Min(MaxWidth, Screen.width)));

            float minHeight = Mathf.Min(MinHeight, Screen.height);
            float height = FitHeightToContent && _fitHeight > 0f ? _fitHeight
                : (resizable & KitResize.Vertical) != 0 && _userHeight > 0f ? _userHeight : d.height;
            float maxHeight = Mathf.Max(minHeight, FitHeightToContent ? Mathf.Min(MaxHeight, Screen.height) : Screen.height);
            _rect.height = Mathf.Clamp(height, minHeight, maxHeight);

            var placed = FixedPosition(new Vector2(_rect.width, _rect.height));
            if (placed.HasValue)
            {
                _rect.x = placed.Value.x;
                _rect.y = placed.Value.y;
            }
            WindowLayoutUtility.ClampToScreen(ref _rect);
            _panel.anchoredPosition = new Vector2(_rect.x, -_rect.y);
            _panel.sizeDelta = new Vector2(_rect.width, _rect.height);

            int tier = TierFor(asked, _widthTier);
            if (tier != _widthTier)
            {
                _widthTier = tier;
                _rebuild = true;
            }
            if (!Mathf.Approximately(oldWidth, _rect.width) || !Mathf.Approximately(oldHeight, _rect.height))
                OnResized();
        }

        // Which breakpoint tier a width is in; near a breakpoint the current tier holds, so a drag across it does
        // not flip the layout back and forth.
        private int TierFor(float width, int current)
        {
            var breakpoints = WidthBreakpoints;
            if (breakpoints == null || breakpoints.Length == 0)
                return 0;
            int tier = 0;
            for (int i = 0; i < breakpoints.Length; i++)
            {
                float edge = breakpoints[i] + (i < current ? -BreakpointHysteresis : BreakpointHysteresis);
                if (width >= edge)
                    tier = i + 1;
            }
            return tier;
        }

        private void BringToFront()
        {
            if (_canvas && _canvas.sortingOrder != _frontOrder)
                _canvas.sortingOrder = ++_frontOrder;
        }

        /// <summary>Whether this is the window the player last opened or used, of those showing. Conversations don't count.</summary>
        private bool IsFront
        {
            get
            {
                foreach (var other in _all)
                    if (other != this && other.OnWindowLayer && other._root && other._root.activeSelf
                        && other._canvas.sortingOrder > _canvas.sortingOrder)
                        return false;
                return true;
            }
        }

        // Pressing or scrolling anywhere in a window raises it. The frame's own handlers (FrameInput, Raise) don't see a
        // press that a button or text box takes.
        private static void RaiseUsedWindow()
        {
            if (_pointerFrame == Time.frameCount)
                return;
            _pointerFrame = Time.frameCount;
            if (Cursor.lockState == CursorLockMode.Locked || EventSystem.current == null
                || !Input.GetMouseButtonDown(0) && !Input.GetMouseButtonDown(1) && Input.mouseScrollDelta.y == 0f)
                return;
            RaiseAt(Input.mousePosition);
        }

        private static void RaiseAt(Vector2 screen)
        {
            _hits.Clear();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = screen }, _hits);
            if (_hits.Count == 0)
                return;
            var hit = _hits[0].gameObject.transform;
            _hits.Clear();
            foreach (var window in _all)
                if (window._root && hit.IsChildOf(window._root.transform))
                {
                    window.BringToFront();
                    return;
                }
        }

        // A window that fits its content: its height follows the body's (read a frame after the layout changes).
        private void FitHeight()
        {
            float content = LayoutUtility.GetPreferredHeight((RectTransform)_body.Go.transform);
            float want = Mathf.Ceil(content + HeaderHeight + Padding + Mathf.Max(0f, PinnedHeight) + BottomChrome);
            if (Mathf.Abs(want - _fitHeight) < 0.5f)
                return;
            _fitHeight = want;
            ApplyRect();
        }

        private void Move(Vector2 delta)
        {
            if (WindowLayoutUtility.WindowPositionsLocked || FixedPosition(WindowSize).HasValue)
                return;
            _rect.x += delta.x;
            _rect.y -= delta.y;
            ApplyRect();
        }

        // Resizing is allowed while positions are locked (the lock only pins where windows sit).
        private void Resize(FrameInput.Kind kind, Vector2 startSize, Vector2 dragged)
        {
            if (kind == FrameInput.Kind.ResizeRight || kind == FrameInput.Kind.ResizeCorner)
                _userWidth = startSize.x + dragged.x;
            if (kind == FrameInput.Kind.ResizeBottom || kind == FrameInput.Kind.ResizeCorner)
                _userHeight = startSize.y - dragged.y;
            ApplyRect();
        }

        private void EndResize(FrameInput.Kind kind)
        {
            // Keep the width asked for within the view's own limits (not the content's floor, which a narrower
            // layout tier may lower once it is built), and the height on screen.
            if (kind != FrameInput.Kind.ResizeBottom && _userWidth > 0f)
                _userWidth = Mathf.Clamp(_userWidth, MinWidth, Mathf.Max(MinWidth, Mathf.Min(MaxWidth, Screen.width)));
            if (kind != FrameInput.Kind.ResizeRight && _userHeight > 0f)
                _userHeight = _rect.height;
        }

        private void DoubleClickEdge(FrameInput.Kind kind)
        {
            if (kind == FrameInput.Kind.ResizeRight)
            {
                _userWidth = 0f; // back to the default width
            }
            else
            {
                // Fit the height to the content (as far as the screen allows).
                float content = LayoutUtility.GetPreferredHeight((RectTransform)_body.Go.transform);
                _userHeight = Mathf.Ceil(content + HeaderHeight + Padding + Mathf.Max(0f, PinnedHeight) + BottomChrome);
            }
            ApplyRect();
        }

        private static void EnsureEventSystem()
        {
            if (FindObjectOfType<EventSystem>() != null)
                return;
            var obj = new GameObject("VC_EventSystem");
            obj.AddComponent<EventSystem>();
            obj.AddComponent<StandaloneInputModule>();
        }

        private sealed class Raise : MonoBehaviour, IPointerDownHandler
        {
            internal KitWindow Owner;
            public void OnPointerDown(PointerEventData e) => Owner.BringToFront();
        }

        /// <summary>Drags the window or one of its edges, and raises it on a click.</summary>
        private sealed class FrameInput : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler, IPointerDownHandler,
                                          IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler
        {
            internal enum Kind { Move, ResizeRight, ResizeBottom, ResizeCorner }
            private KitWindow _owner;
            private Kind _kind;
            private Image _highlight;
            private Vector2 _last;
            private Vector2 _start;
            private Vector2 _startSize;
            private bool _hovered, _dragging;

            internal void Init(KitWindow owner, Kind kind, Image highlight = null)
            {
                _owner = owner;
                _kind = kind;
                _highlight = highlight;
            }

            // An edge shows itself while the pointer is on it or dragging it, so the player can find it.
            internal void ApplyTheme()
            {
                if (!_highlight)
                    return;
                var c = KitTheme.ResizeHandle;
                _highlight.color = _hovered || _dragging ? new Color(c.r, c.g, c.b, 0.9f) : new Color(c.r, c.g, c.b, 0f);
            }

            public void OnPointerDown(PointerEventData e) => _owner.BringToFront();

            public void OnBeginDrag(PointerEventData e)
            {
                _last = _start = e.position;
                _startSize = _owner.WindowSize;
                _dragging = true;
                ApplyTheme();
            }

            public void OnDrag(PointerEventData e)
            {
                if (_kind == Kind.Move)
                {
                    Vector2 delta = e.position - _last;
                    _last = e.position;
                    _owner.Move(delta);
                }
                else
                {
                    _owner.Resize(_kind, _startSize, e.position - _start);
                }
            }

            public void OnEndDrag(PointerEventData e)
            {
                _dragging = false;
                ApplyTheme();
                if (_kind != Kind.Move)
                    _owner.EndResize(_kind);
            }

            public void OnPointerClick(PointerEventData e)
            {
                if (_kind != Kind.Move && e.clickCount == 2)
                    _owner.DoubleClickEdge(_kind);
            }

            public void OnPointerEnter(PointerEventData e) { _hovered = true; ApplyTheme(); }
            public void OnPointerExit(PointerEventData e) { _hovered = false; ApplyTheme(); }
            private void OnDisable() { _hovered = _dragging = false; }
        }
    }
}
