using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SailwindVirtualCrew.UI
{
    /// <summary>A kit widget: one GameObject that knows how to recolour itself when the theme changes.</summary>
    public abstract class KitElement
    {
        public GameObject Go { get; protected set; }
        public RectTransform Rect => (RectTransform)Go.transform;

        public bool Visible
        {
            get => Go && Go.activeSelf;
            set { if (Go && Go.activeSelf != value) Go.SetActive(value); }
        }

        internal abstract void ApplyTheme();

        /// <summary>
        /// Keeps a control from staying selected once clicked. A selected one also answers the keyboard, so the game's
        /// jump key (Space, Unity's Submit) would click it again and the movement keys would move a slider.
        /// </summary>
        internal static void MouseOnly(Selectable control) =>
            control.navigation = new Navigation { mode = Navigation.Mode.None };

        /// <summary>Fixes the height (and optionally the width) the layout gives this widget.</summary>
        public KitElement Size(float height = -1f, float width = -1f, float flexibleWidth = -1f)
        {
            var layout = Go.GetComponent<LayoutElement>() ?? Go.AddComponent<LayoutElement>();
            if (height >= 0f) { layout.preferredHeight = height; layout.minHeight = height; }
            if (width >= 0f) { layout.preferredWidth = width; layout.minWidth = width; layout.flexibleWidth = 0f; }
            if (flexibleWidth >= 0f) layout.flexibleWidth = flexibleWidth;
            return this;
        }

        internal static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go.AddComponent<RectTransform>();
        }

        internal static void Stretch(RectTransform rect, float left = 0f, float bottom = 0f, float right = 0f, float top = 0f)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }

        internal static Text NewText(Transform parent, int size, TextAnchor anchor, bool labelFont = false)
        {
            var rect = NewRect("Text", parent);
            Stretch(rect);
            var text = rect.gameObject.AddComponent<Text>();
            text.font = labelFont ? KitTheme.LabelFont : KitTheme.ButtonFont;
            text.fontSize = size;
            text.alignment = anchor;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            return text;
        }
    }

    public enum KitTextStyle
    {
        /// <summary>A label on a coloured band, as the windows' labels have always looked.</summary>
        Body,
        /// <summary>A section heading: a band in the label font.</summary>
        Heading,
        /// <summary>Plain text straight on the window.</summary>
        Plain,
        /// <summary>Smaller plain text.</summary>
        Small,
    }

    public sealed class KitLabel : KitElement
    {
        private readonly Image _band;
        private readonly KitTextStyle _style;
        private string _value;

        public Text Text { get; }

        private Color? _color;

        /// <summary>A colour for the text instead of the theme's (null for the theme's).</summary>
        public Color? Color { set { _color = value; ApplyTheme(); } }

        internal KitLabel(Transform parent, string value, KitTextStyle style, TextAnchor anchor)
        {
            _style = style;
            var rect = NewRect(style == KitTextStyle.Heading ? "Heading" : "Label", parent);
            Go = rect.gameObject;
            bool banded = style == KitTextStyle.Body || style == KitTextStyle.Heading;
            if (banded)
                _band = Go.AddComponent<Image>();
            // The text sits in a layout group, so the row grows with its wrapped lines.
            var group = Go.AddComponent<VerticalLayoutGroup>();
            group.childControlWidth = group.childControlHeight = true;
            group.childForceExpandWidth = true;
            group.childForceExpandHeight = false;
            group.padding = banded ? new RectOffset(6, 6, 1, 1) : new RectOffset(2, 2, 0, 0);
            var textRect = NewRect("Text", Go.transform);
            Text = textRect.gameObject.AddComponent<Text>();
            Text.font = style == KitTextStyle.Heading ? KitTheme.LabelFont : KitTheme.ButtonFont;
            Text.fontSize = style == KitTextStyle.Heading ? 18 : style == KitTextStyle.Small ? 12 : 15;
            Text.alignment = anchor;
            Text.horizontalOverflow = HorizontalWrapMode.Wrap;
            Text.verticalOverflow = VerticalWrapMode.Overflow;
            Text.raycastTarget = false;
            var layout = Go.AddComponent<LayoutElement>();
            layout.minHeight = style == KitTextStyle.Small ? 15f : 22f;
            // Share a row's width and wrap, rather than claim the text's full width.
            layout.preferredWidth = 1f;
            layout.flexibleWidth = 1f;
            Set(value);
            ApplyTheme();
        }

        /// <summary>Sets the text; a no-op when unchanged.</summary>
        public KitLabel Set(string value)
        {
            value = value ?? "";
            if (value == _value)
                return this;
            _value = value;
            Text.text = value;
            return this;
        }

        internal override void ApplyTheme()
        {
            if (_band) _band.color = KitTheme.LabelBand;
            Text.font = _style == KitTextStyle.Heading ? KitTheme.LabelFont : KitTheme.ButtonFont;
            Text.color = _color ?? (_band ? KitTheme.Text : KitTheme.BodyText);
        }
    }

    public sealed class KitButton : KitElement
    {
        private readonly Image _image;
        private readonly Hover _hover;
        private readonly LayoutElement _layout;
        private bool _selected;
        private string _value;
        // Shorter captions (longest first) shown when the full one does not fit on one line; null for none.
        private string[] _short;
        private bool _fitQueued;

        private static readonly List<KitButton> PendingFits = new List<KitButton>();

        public Button Button { get; }
        public Text Text { get; }

        internal KitButton(Transform parent, string text, Action onClick, Action afterClick)
        {
            var rect = NewRect("Button", parent);
            Go = rect.gameObject;
            _image = Go.AddComponent<Image>();
            Button = Go.AddComponent<Button>();
            Button.targetGraphic = _image;
            Button.transition = Selectable.Transition.None;
            MouseOnly(Button);
            _hover = Go.AddComponent<Hover>();
            _hover.Changed = OnHoverChanged;
            Go.AddComponent<SizeWatch>().Owner = this;
            Button.onClick.AddListener(() =>
            {
                onClick?.Invoke();
                afterClick?.Invoke();
            });
            // The caption sits in a layout group so a button grows taller when its text wraps.
            var group = Go.AddComponent<VerticalLayoutGroup>();
            group.childControlWidth = group.childControlHeight = true;
            // Not force-expanding the height: that would make the button report itself stretchable, and spare height
            // in a column would go to it.
            group.childForceExpandWidth = true;
            group.childForceExpandHeight = false;
            group.childAlignment = TextAnchor.MiddleCenter;
            group.padding = new RectOffset(3, 3, 2, 2);
            Text = NewText(Go.transform, 14, TextAnchor.MiddleCenter);
            _layout = Go.AddComponent<LayoutElement>();
            _layout.minHeight = 26f;
            // Buttons in a row share its width equally (as IMGUI's did), whatever their captions' lengths.
            _layout.preferredWidth = 1f;
            _layout.flexibleWidth = 1f;
            Set(text);
            ApplyTheme();
        }

        /// <summary>
        /// Sets the caption. A different caption drops the short forms given by <see cref="Short"/>; pass them again
        /// here for a caption that changes (a countdown).
        /// </summary>
        public KitButton Set(string text)
        {
            text = text ?? "";
            if (text != _value)
            {
                _value = text;
                _short = null;
                Text.text = text;
                if (_hover.Hovered) KitTooltip.Hide(this);
            }
            return this;
        }

        /// <summary>Sets the caption and its short forms (longest first).</summary>
        public KitButton Set(string text, params string[] shortCaptions)
        {
            text = text ?? "";
            if (text == _value && SameShort(shortCaptions))
                return this;
            _value = text;
            Text.text = text;
            return Short(shortCaptions);
        }

        /// <summary>The full caption (what the button says when it has room).</summary>
        public string Caption => _value;

        /// <summary>
        /// Shorter captions, longest first, for when the button is too narrow for its full one on one line: it shows
        /// the longest that fits (or the shortest), and the full caption as a tooltip. The shortest also sets how
        /// narrow the button can get, so a window cannot be made too narrow for it.
        /// </summary>
        public KitButton Short(params string[] captions)
        {
            _short = captions != null && captions.Length > 0 ? captions : null;
            // A button given a fixed width keeps it; a flexible one gets no narrower than its shortest caption.
            if (_layout.flexibleWidth > 0f)
                _layout.minWidth = _short != null ? Mathf.Ceil(Measure(_short[_short.Length - 1]) + 8f) : -1f;
            if (_short == null)
                Text.text = _value;
            QueueFit();
            return this;
        }

        private bool SameShort(string[] captions)
        {
            if (_short == null || captions == null || captions.Length == 0)
                return _short == null && (captions == null || captions.Length == 0);
            if (captions.Length != _short.Length)
                return false;
            for (int i = 0; i < captions.Length; i++)
                if (captions[i] != _short[i])
                    return false;
            return true;
        }

        /// <summary>
        /// Keeps the button at <paramref name="width"/> while its row has room, letting it narrow to its shortest
        /// caption when not (unlike a fixed width). Call after <see cref="Short"/>.
        /// </summary>
        public KitButton Prefer(float width)
        {
            _layout.preferredWidth = width;
            _layout.flexibleWidth = 0f;
            return this;
        }

        /// <summary>True while the button shows a short caption.</summary>
        public bool Abbreviated => Text.text != _value;

        /// <summary>The height of a button that shows a sail picture.</summary>
        public const float PictureHeight = 44f;

        private string _tip;

        /// <summary>The sail picture shown instead of the caption, or null.</summary>
        public SailPictureGraphic Picture { get; private set; }

        /// <summary>
        /// Shows a sail picture instead of the caption (which stays the button's name). <see cref="Tip"/> says in
        /// words what it shows.
        /// </summary>
        internal SailPictureGraphic ShowPicture()
        {
            if (Picture)
                return Picture;
            Text.gameObject.SetActive(false);
            // The picture shrinks to fit, so the caption no longer sets how narrow the button gets.
            _short = null;
            Text.text = _value;
            _layout.minWidth = -1f;
            _layout.minHeight = PictureHeight;
            var rect = NewRect("Picture", Go.transform);
            rect.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            Stretch(rect);
            Picture = rect.gameObject.AddComponent<SailPictureGraphic>();
            Picture.raycastTarget = false;
            return Picture;
        }

        /// <summary>What a picture button's tooltip says.</summary>
        internal string Tip
        {
            set
            {
                if (value == _tip) return;
                _tip = value;
                if (_hover.Hovered && Picture) KitTooltip.Show(this, _tip);
            }
        }

        private float Measure(string caption)
        {
            var settings = Text.GetGenerationSettings(Vector2.zero);
            return Text.cachedTextGeneratorForLayout.GetPreferredWidth(caption, settings) / Text.pixelsPerUnit;
        }

        private void QueueFit()
        {
            if (_fitQueued || _short == null)
                return;
            _fitQueued = true;
            PendingFits.Add(this);
        }

        /// <summary>
        /// Picks captions for buttons whose size changed. Run from the windows' Update rather than from the layout
        /// pass that reports the size, since changing a caption there would dirty the layout mid-rebuild.
        /// </summary>
        internal static void FitPending()
        {
            if (PendingFits.Count == 0)
                return;
            for (int i = 0; i < PendingFits.Count; i++)
            {
                var button = PendingFits[i];
                button._fitQueued = false;
                if (button.Go)
                    button.Fit();
            }
            PendingFits.Clear();
        }

        private void Fit()
        {
            if (_short == null)
            {
                if (Text.text != _value) Text.text = _value;
                return;
            }
            float room = Rect.rect.width - 7f; // the caption's padding, and a pixel to spare
            if (room <= 0f)
                return;
            string pick = _value;
            if (Measure(_value) > room)
            {
                pick = _short[_short.Length - 1];
                foreach (var caption in _short)
                    if (Measure(caption) <= room) { pick = caption; break; }
            }
            if (Text.text != pick)
                Text.text = pick;
        }

        private void OnHoverChanged()
        {
            ApplyTheme();
            if (_hover.Hovered && Picture) KitTooltip.Show(this, _tip ?? _value);
            else if (_hover.Hovered && Abbreviated) KitTooltip.Show(this, _value);
            else KitTooltip.Hide(this);
        }

        public bool Interactable
        {
            get => Button.interactable;
            set { if (Button.interactable != value) { Button.interactable = value; ApplyTheme(); } }
        }

        public bool Selected
        {
            get => _selected;
            set { if (_selected != value) { _selected = value; ApplyTheme(); } }
        }

        private Color? _textColor;

        /// <summary>A colour for the caption instead of the theme's (null for the theme's).</summary>
        public Color? TextColor { set { _textColor = value; ApplyTheme(); } }

        internal override void ApplyTheme()
        {
            _image.color = !Button.interactable ? KitTheme.ButtonDisabled
                : _selected ? KitTheme.ButtonSelected
                : _hover.Hovered ? KitTheme.ButtonHover
                : KitTheme.Button;
            Text.font = KitTheme.ButtonFont;
            Text.color = _textColor ?? KitTheme.Text;
            if (Picture) Picture.SetVerticesDirty();
        }

        private sealed class Hover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
        {
            internal bool Hovered;
            internal Action Changed;
            public void OnPointerEnter(PointerEventData e) { Hovered = true; Changed?.Invoke(); }
            public void OnPointerExit(PointerEventData e) { Hovered = false; Changed?.Invoke(); }
            private void OnDisable() { Hovered = false; KitTooltip.HideAll(); }
        }

        private sealed class SizeWatch : MonoBehaviour
        {
            internal KitButton Owner;
            private float _width = -1f;

            private void OnRectTransformDimensionsChange()
            {
                if (Owner == null)
                    return;
                float width = ((RectTransform)transform).rect.width;
                if (Mathf.Approximately(width, _width))
                    return;
                _width = width;
                Owner.QueueFit();
            }
        }
    }

    /// <summary>A check box with a label; clicking flips it and reports the new value.</summary>
    public sealed class KitToggle : KitElement
    {
        private readonly Image _box;
        private readonly Image _check;
        private readonly Text _text;
        private readonly Button _button;
        private bool _value;

        internal KitToggle(Transform parent, string label, bool value, Action<bool> changed, Action afterClick)
        {
            var rect = NewRect("Toggle", parent);
            Go = rect.gameObject;
            var hit = Go.AddComponent<Image>();
            hit.color = new Color(0f, 0f, 0f, 0f);
            _button = Go.AddComponent<Button>();
            _button.transition = Selectable.Transition.None;
            MouseOnly(_button);
            _button.targetGraphic = hit;

            // The label sits in a layout group (the box is placed by hand), so a wrapped label makes the row taller.
            var group = Go.AddComponent<VerticalLayoutGroup>();
            group.childControlWidth = group.childControlHeight = true;
            group.childForceExpandWidth = true;
            group.childForceExpandHeight = false;
            group.childAlignment = TextAnchor.MiddleLeft;
            group.padding = new RectOffset(24, 2, 2, 2);
            var box = NewRect("Box", Go.transform);
            box.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            box.anchorMin = box.anchorMax = new Vector2(0f, 1f);
            box.pivot = new Vector2(0f, 1f);
            box.sizeDelta = new Vector2(16f, 16f);
            box.anchoredPosition = new Vector2(2f, -3f);
            _box = box.gameObject.AddComponent<Image>();
            var check = NewRect("Check", box);
            Stretch(check, 3f, 3f, 3f, 3f);
            _check = check.gameObject.AddComponent<Image>();

            _text = NewText(Go.transform, 14, TextAnchor.MiddleLeft);
            _text.text = label;
            var layout = Go.AddComponent<LayoutElement>();
            layout.minHeight = 22f;
            layout.preferredWidth = 1f;
            layout.flexibleWidth = 1f;

            _button.onClick.AddListener(() =>
            {
                Value = !_value;
                changed?.Invoke(_value);
                afterClick?.Invoke();
            });
            Value = value;
            ApplyTheme();
        }

        /// <summary>Sets what the box shows, without reporting a change.</summary>
        public bool Value
        {
            get => _value;
            set { _value = value; _check.enabled = value; }
        }

        public string Label { set { if (_text.text != value) _text.text = value; } }

        public bool Interactable
        {
            get => _button.interactable;
            set { if (_button.interactable != value) { _button.interactable = value; ApplyTheme(); } }
        }

        internal override void ApplyTheme()
        {
            _box.color = _button.interactable ? KitTheme.Field : KitTheme.ButtonDisabled;
            _check.color = KitTheme.ButtonSelected;
            _text.font = KitTheme.ButtonFont;
            var c = KitTheme.BodyText;
            _text.color = _button.interactable ? c : new Color(c.r, c.g, c.b, 0.5f);
        }
    }

    /// <summary>A labelled slider: "Label: value" above the bar.</summary>
    public sealed class KitSlider : KitElement
    {
        private readonly Slider _slider;
        private readonly Text _text;
        private readonly Image _back;
        private readonly Image _fill;
        private readonly Image _knob;
        private readonly string _label;
        private readonly Func<float, string> _format;
        private bool _setting;

        internal KitSlider(Transform parent, string label, float min, float max, float value, Func<float, string> format,
                           Action<float> changed, bool wholeNumbers)
        {
            _label = label;
            _format = format ?? (v => v.ToString("0"));
            var rect = NewRect("Slider", parent);
            Go = rect.gameObject;
            var layout = Go.AddComponent<LayoutElement>();
            layout.preferredHeight = 40f;
            layout.minHeight = 40f;
            layout.flexibleWidth = 1f;

            var textRect = NewRect("Label", Go.transform);
            textRect.anchorMin = new Vector2(0f, 1f);
            textRect.anchorMax = new Vector2(1f, 1f);
            textRect.pivot = new Vector2(0.5f, 1f);
            textRect.sizeDelta = new Vector2(0f, 20f);
            _text = NewText(textRect, 14, TextAnchor.MiddleLeft);
            ((RectTransform)_text.transform).offsetMin = new Vector2(2f, 0f);

            var bar = NewRect("Bar", Go.transform);
            bar.anchorMin = new Vector2(0f, 0f);
            bar.anchorMax = new Vector2(1f, 0f);
            bar.pivot = new Vector2(0.5f, 0f);
            bar.sizeDelta = new Vector2(-16f, 10f);
            bar.anchoredPosition = new Vector2(0f, 5f);
            _back = bar.gameObject.AddComponent<Image>();

            var fillArea = NewRect("Fill Area", bar);
            Stretch(fillArea);
            var fill = NewRect("Fill", fillArea);
            Stretch(fill);
            _fill = fill.gameObject.AddComponent<Image>();

            var handleArea = NewRect("Handle Area", bar);
            Stretch(handleArea);
            var handle = NewRect("Handle", handleArea);
            handle.sizeDelta = new Vector2(12f, 16f);
            _knob = handle.gameObject.AddComponent<Image>();

            _slider = bar.gameObject.AddComponent<Slider>();
            _slider.fillRect = fill;
            _slider.handleRect = handle;
            _slider.targetGraphic = _knob;
            _slider.transition = Selectable.Transition.None;
            MouseOnly(_slider);
            _slider.minValue = min;
            _slider.maxValue = max;
            _slider.wholeNumbers = wholeNumbers;
            _slider.value = value;
            _slider.onValueChanged.AddListener(v =>
            {
                ShowValue(v);
                if (!_setting)
                    changed?.Invoke(v);
            });
            ShowValue(value);
            ApplyTheme();
        }

        /// <summary>Sets the slider without reporting a change (not while the player drags it).</summary>
        public float Value
        {
            get => _slider.value;
            set
            {
                if (Mathf.Approximately(_slider.value, value))
                    return;
                _setting = true;
                _slider.value = value;
                _setting = false;
            }
        }

        /// <summary>The lowest value the slider goes to; raising it past the value moves the knob without reporting a change.</summary>
        public float Min
        {
            get => _slider.minValue;
            set
            {
                if (Mathf.Approximately(_slider.minValue, value))
                    return;
                _setting = true;
                _slider.minValue = value;
                _setting = false;
            }
        }

        public bool Interactable
        {
            get => _slider.interactable;
            set { if (_slider.interactable != value) { _slider.interactable = value; ApplyTheme(); } }
        }

        private void ShowValue(float v)
        {
            string s = string.IsNullOrEmpty(_label) ? _format(v) : _label + ": " + _format(v);
            if (_text.text != s) _text.text = s;
        }

        internal override void ApplyTheme()
        {
            _back.color = KitTheme.BarBack;
            _fill.color = _slider.interactable ? KitTheme.Button : KitTheme.ButtonDisabled;
            _knob.color = _slider.interactable ? KitTheme.ButtonHover : KitTheme.ButtonDisabled;
            _text.font = KitTheme.ButtonFont;
            _text.color = KitTheme.BodyText;
        }
    }

    public sealed class KitField : KitElement
    {
        private readonly Image _image;
        private readonly Text _placeholder;

        public InputField Input { get; }

        internal KitField(Transform parent, string text, Action<string> changed, string placeholder)
        {
            var rect = NewRect("Input", parent);
            Go = rect.gameObject;
            _image = Go.AddComponent<Image>();
            Input = Go.AddComponent<InputField>();
            var textComponent = NewText(Go.transform, 14, TextAnchor.MiddleLeft);
            Stretch((RectTransform)textComponent.transform, 6f, 2f, 6f, 2f);
            textComponent.supportRichText = false;
            Input.textComponent = textComponent;
            if (!string.IsNullOrEmpty(placeholder))
            {
                _placeholder = NewText(Go.transform, 14, TextAnchor.MiddleLeft);
                Stretch((RectTransform)_placeholder.transform, 6f, 2f, 6f, 2f);
                _placeholder.text = placeholder;
                _placeholder.fontStyle = FontStyle.Italic;
                Input.placeholder = _placeholder;
            }
            Input.text = text ?? "";
            if (changed != null)
                Input.onValueChanged.AddListener(v => changed(v));
            var layout = Go.AddComponent<LayoutElement>();
            layout.preferredHeight = 26f;
            layout.minHeight = 26f;
            layout.flexibleWidth = 1f;
            ApplyTheme();
        }

        public string Text
        {
            get => Input.text;
            set { if (Input.text != value && !Input.isFocused) Input.text = value ?? ""; }
        }

        public bool IsFocused => Input && Input.isFocused;

        internal override void ApplyTheme()
        {
            _image.color = KitTheme.Field;
            Input.textComponent.font = KitTheme.ButtonFont;
            Input.textComponent.color = KitTheme.Text;
            if (_placeholder)
            {
                _placeholder.font = KitTheme.ButtonFont;
                var c = KitTheme.Text;
                _placeholder.color = new Color(c.r, c.g, c.b, 0.5f);
            }
        }
    }

    /// <summary>A progress bar with optional text over it.</summary>
    public sealed class KitBar : KitElement
    {
        private readonly Image _back;
        private readonly Image _fill;
        private readonly RectTransform _fillRect;
        private readonly Text _text;
        private float _value = -1f;
        private Color? _color;

        internal KitBar(Transform parent, float height)
        {
            var rect = NewRect("Bar", parent);
            Go = rect.gameObject;
            _back = Go.AddComponent<Image>();
            _fillRect = NewRect("Fill", Go.transform);
            _fillRect.anchorMin = Vector2.zero;
            _fillRect.anchorMax = new Vector2(0f, 1f);
            _fillRect.offsetMin = Vector2.zero;
            _fillRect.offsetMax = Vector2.zero;
            _fill = _fillRect.gameObject.AddComponent<Image>();
            _text = NewText(Go.transform, 12, TextAnchor.MiddleCenter);
            var layout = Go.AddComponent<LayoutElement>();
            layout.preferredHeight = height;
            layout.minHeight = height;
            layout.flexibleWidth = 1f;
            ApplyTheme();
        }

        /// <summary>0 to 1.</summary>
        public float Value
        {
            set
            {
                value = Mathf.Clamp01(value);
                if (Mathf.Abs(value - _value) < 0.001f)
                    return;
                _value = value;
                _fillRect.anchorMax = new Vector2(value, 1f);
            }
        }

        public string Label { set { value = value ?? ""; if (_text.text != value) _text.text = value; } }

        public Color? Color { set { _color = value; ApplyTheme(); } }

        internal override void ApplyTheme()
        {
            _back.color = KitTheme.BarBack;
            _fill.color = _color ?? KitTheme.BarFill;
            _text.font = KitTheme.ButtonFont;
            _text.color = UnityEngine.Color.white;
        }
    }

    /// <summary>A picture: a texture (a render texture for a preview, an icon) drawn with a RawImage.</summary>
    public sealed class KitImage : KitElement
    {
        public RawImage Raw { get; }

        internal KitImage(Transform parent, Texture texture, float height)
        {
            var rect = NewRect("Image", parent);
            Go = rect.gameObject;
            Raw = Go.AddComponent<RawImage>();
            Raw.texture = texture;
            Raw.raycastTarget = false;
            var layout = Go.AddComponent<LayoutElement>();
            layout.preferredHeight = layout.minHeight = height;
            layout.flexibleWidth = 1f;
        }

        public Texture Texture { set { if (Raw.texture != value) Raw.texture = value; } }

        internal override void ApplyTheme() { }
    }

    /// <summary>
    /// Wraps a GameObject a view built by hand (a chart, a custom graphic) so the panel can hold it; the theme
    /// callback, if any, recolours it.
    /// </summary>
    public sealed class KitCustom : KitElement
    {
        private readonly Action _applyTheme;

        public KitCustom(GameObject go, Action applyTheme = null)
        {
            Go = go;
            _applyTheme = applyTheme;
        }

        internal override void ApplyTheme() => _applyTheme?.Invoke();
    }

    /// <summary>
    /// A container that lays out its children in a column or a row and makes widgets in it. Views build their
    /// widgets once (or when the structure they show changes) and keep the returned handles to update.
    /// </summary>
    /// <summary>
    /// A drop-down: a label and a button with the current choice; the button opens the choices beneath it, and one
    /// picked closes them again. Built from the kit's own rows and buttons, so it takes the theme as they do.
    /// </summary>
    public sealed class KitDropdown : KitElement
    {
        private readonly KitPanel _outer, _list;
        private readonly KitButton _current;
        private readonly List<KitButton> _choices = new List<KitButton>();
        private readonly IList<string> _options;
        private readonly Action<int> _changed;
        private int _selected;
        private bool _interactable = true;

        internal KitDropdown(KitWindow window, Transform parent, string label, IList<string> options, int selected, Action<int> changed)
        {
            _options = options;
            _changed = changed;
            _outer = new KitPanel(window, parent, horizontal: false, spacing: 2f);
            Go = _outer.Go;
            var row = _outer.Row();
            if (!string.IsNullOrEmpty(label))
                row.Label(label, KitTextStyle.Plain);
            _current = row.Button("", () => Open = !Open);
            _list = _outer.Column(2f);
            for (int i = 0; i < options.Count; i++)
            {
                int choice = i;
                _choices.Add(_list.Button(options[i], () => Pick(choice)));
            }
            _list.Visible = false;
            Selected = selected;
        }

        /// <summary>The choices are showing.</summary>
        public bool Open
        {
            get => _list.Visible;
            set
            {
                _list.Visible = value && _interactable;
                Caption();
            }
        }

        /// <summary>The current choice; setting it doesn't call the changed action.</summary>
        public int Selected
        {
            get => _selected;
            set
            {
                _selected = Math.Max(0, Math.Min(_options.Count - 1, value));
                for (int i = 0; i < _choices.Count; i++)
                    _choices[i].Selected = i == _selected;
                Caption();
            }
        }

        public bool Interactable
        {
            get => _interactable;
            set
            {
                _interactable = value;
                _current.Interactable = value;
                if (!value) Open = false;
            }
        }

        private void Caption() => _current.Set((_options.Count > 0 ? _options[_selected] : "") + (Open ? "" : " ..."));

        private void Pick(int choice)
        {
            bool changed = choice != _selected;
            Selected = choice;
            Open = false;
            if (changed)
                _changed?.Invoke(choice);
        }

        internal override void ApplyTheme() => _outer.ApplyTheme();
    }

    public sealed class KitPanel : KitElement
    {
        private readonly KitWindow _window;
        private readonly List<KitElement> _children = new List<KitElement>();

        internal KitPanel(KitWindow window, Transform parent, bool horizontal, float spacing = 4f)
        {
            _window = window;
            var rect = NewRect(horizontal ? "Row" : "Column", parent);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.sizeDelta = Vector2.zero;
            Go = rect.gameObject;
            HorizontalOrVerticalLayoutGroup group = horizontal
                ? (HorizontalOrVerticalLayoutGroup)Go.AddComponent<HorizontalLayoutGroup>()
                : Go.AddComponent<VerticalLayoutGroup>();
            group.spacing = spacing;
            group.childControlWidth = true;
            group.childControlHeight = true;
            // Rows share their width among flexible children (buttons, fields, labels); a widget given a fixed width
            // keeps it.
            group.childForceExpandWidth = false;
            group.childForceExpandHeight = false;
            var element = Go.AddComponent<LayoutElement>();
            element.flexibleWidth = 1f;
            group.childAlignment = horizontal ? TextAnchor.MiddleLeft : TextAnchor.UpperLeft;
        }

        // A wrapping row (see KitFlowLayout).
        private KitPanel(KitWindow window, Transform parent, float itemMinWidth, float spacing)
        {
            _window = window;
            var rect = NewRect("Flow", parent);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.sizeDelta = Vector2.zero;
            Go = rect.gameObject;
            var flow = Go.AddComponent<KitFlowLayout>();
            flow.ItemMinWidth = itemMinWidth;
            flow.Spacing = spacing;
            var element = Go.AddComponent<LayoutElement>();
            element.flexibleWidth = 1f;
        }

        // A row of pictures from port to starboard (see KitFanLayout).
        private KitPanel(KitWindow window, Transform parent)
        {
            _window = window;
            var rect = NewRect("Fan", parent);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.sizeDelta = Vector2.zero;
            Go = rect.gameObject;
            Go.AddComponent<KitFanLayout>();
            Go.AddComponent<LayoutElement>().flexibleWidth = 1f;
        }

        internal Transform Content => Go.transform;

        public T Add<T>(T element) where T : KitElement
        {
            _children.Add(element);
            return element;
        }

        public KitLabel Label(string text, KitTextStyle style = KitTextStyle.Body, TextAnchor? anchor = null) =>
            Add(new KitLabel(Content, text, style, anchor ?? (style == KitTextStyle.Body || style == KitTextStyle.Heading ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft)));

        public KitLabel Heading(string text) => Label(text, KitTextStyle.Heading);

        public KitButton Button(string text, Action onClick, float width = -1f)
        {
            var b = Add(new KitButton(Content, text, onClick, _window.AfterInput));
            if (width > 0f) b.Size(width: width);
            return b;
        }

        public KitToggle Toggle(string label, bool value, Action<bool> changed) =>
            Add(new KitToggle(Content, label, value, changed, _window.AfterInput));

        /// <summary>A choice of one from a few, shown as its current value; clicked, the others open below it.</summary>
        public KitDropdown Dropdown(string label, IList<string> options, int selected, Action<int> changed) =>
            Add(new KitDropdown(_window, Content, label, options, selected, changed));

        public KitSlider Slider(string label, float min, float max, float value, Action<float> changed,
                                Func<float, string> format = null, bool wholeNumbers = false) =>
            Add(new KitSlider(Content, label, min, max, value, format, changed, wholeNumbers));

        public KitField Field(string text, Action<string> changed = null, string placeholder = null) =>
            Add(new KitField(Content, text, changed, placeholder));

        public KitBar Bar(float height = 14f) => Add(new KitBar(Content, height));

        /// <summary>Adds a widget a view made itself (its GameObject is moved into this panel).</summary>
        public T Add<T>(Func<Transform, T> make) where T : KitElement => Add(make(Content));

        /// <summary>A picture (a render texture, an icon) of a fixed height, stretched to the width.</summary>
        public KitImage Image(Texture texture, float height) => Add(new KitImage(Content, texture, height));

        public KitPanel Row(float spacing = 4f) => Add(new KitPanel(_window, Content, horizontal: true, spacing: spacing));

        public KitPanel Column(float spacing = 4f) => Add(new KitPanel(_window, Content, horizontal: false, spacing: spacing));

        /// <summary>
        /// A row that wraps onto more lines when the window is too narrow to give each child
        /// <paramref name="itemMinWidth"/> (for rows of independent actions, not ladders).
        /// </summary>
        public KitPanel Flow(float itemMinWidth, float spacing = 4f) => Add(new KitPanel(_window, Content, itemMinWidth, spacing));

        /// <summary>
        /// A row of sail pictures running from port to starboard: one line while they fit, otherwise port, the middle
        /// one centred (with an odd number), and starboard, mirrored to match port, on lines of their own.
        /// </summary>
        public KitPanel Fan() => Add(new KitPanel(_window, Content));

        /// <summary>
        /// Two columns side by side, top-aligned, sharing the width by weight (a wide window's list and detail).
        /// </summary>
        public void Split(out KitPanel left, out KitPanel right, float leftWeight = 1f, float rightWeight = 1f, float spacing = 8f)
        {
            var row = Row(spacing);
            var group = row.Go.GetComponent<HorizontalLayoutGroup>();
            group.childAlignment = TextAnchor.UpperLeft;
            left = row.Column();
            right = row.Column();
            Weight(left, leftWeight);
            Weight(right, rightWeight);
        }

        // Columns share a row by flexible weight alone: a preferred width of 0 keeps their content from skewing it.
        private static void Weight(KitPanel column, float weight)
        {
            var element = column.Go.GetComponent<LayoutElement>();
            element.flexibleWidth = weight;
            element.preferredWidth = 0f;
        }

        public void Space(float height)
        {
            var rect = NewRect("Space", Content);
            var layout = rect.gameObject.AddComponent<LayoutElement>();
            layout.preferredHeight = height;
            layout.minHeight = height;
        }

        /// <summary>Removes every child (for a rebuild).</summary>
        public void Clear()
        {
            _children.Clear();
            for (int i = Content.childCount - 1; i >= 0; i--)
            {
                var child = Content.GetChild(i).gameObject;
                child.SetActive(false);
                UnityEngine.Object.Destroy(child);
            }
        }

        internal override void ApplyTheme()
        {
            foreach (var child in _children)
                child.ApplyTheme();
        }
    }
}
