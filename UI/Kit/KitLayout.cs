using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew.UI
{
    /// <summary>
    /// A row that wraps: its children share each line equally, and as many fit on a line as leave each at least
    /// <see cref="ItemMinWidth"/>. The lines are balanced (seven items three to a line make 3, 2, 2 rather than 3, 3, 1).
    /// For rows of independent actions; a ladder whose order means something (Reef to Full) abbreviates instead.
    /// </summary>
    public sealed class KitFlowLayout : LayoutGroup
    {
        public float Spacing = 4f;
        public float ItemMinWidth = 100f;

        private int _perLine = 1;
        private float[] _lineHeights = new float[0];

        public override void CalculateLayoutInputHorizontal()
        {
            base.CalculateLayoutInputHorizontal();
            int n = rectChildren.Count;
            float min = n == 0 ? padding.horizontal : ItemMinWidth + padding.horizontal;
            float preferred = n == 0 ? padding.horizontal : n * ItemMinWidth + (n - 1) * Spacing + padding.horizontal;
            SetLayoutInputForAxis(min, preferred, 1f, 0);
        }

        public override void CalculateLayoutInputVertical()
        {
            int n = rectChildren.Count;
            float width = rectTransform.rect.width - padding.horizontal;
            int perLine = n == 0 ? 1 : Mathf.Clamp(Mathf.FloorToInt((width + Spacing) / (ItemMinWidth + Spacing)), 1, n);
            int lines = n == 0 ? 0 : Mathf.CeilToInt(n / (float)perLine);
            _perLine = lines == 0 ? 1 : Mathf.CeilToInt(n / (float)lines);
            if (_lineHeights.Length != lines)
                _lineHeights = new float[lines];
            float total = padding.vertical;
            for (int line = 0; line < lines; line++)
            {
                float height = 0f;
                for (int i = line * _perLine; i < Mathf.Min(n, (line + 1) * _perLine); i++)
                    height = Mathf.Max(height, LayoutUtility.GetPreferredHeight(rectChildren[i]));
                _lineHeights[line] = height;
                total += height + (line > 0 ? Spacing : 0f);
            }
            SetLayoutInputForAxis(total, total, 0f, 1);
        }

        public override void SetLayoutHorizontal()
        {
            int n = rectChildren.Count;
            float width = rectTransform.rect.width - padding.horizontal;
            for (int i = 0; i < n; i++)
            {
                int line = i / _perLine;
                int inLine = Mathf.Min(_perLine, n - line * _perLine);
                float w = (width - (inLine - 1) * Spacing) / inLine;
                SetChildAlongAxis(rectChildren[i], 0, padding.left + (i % _perLine) * (w + Spacing), w);
            }
        }

        public override void SetLayoutVertical()
        {
            int n = rectChildren.Count;
            float y = padding.top;
            for (int line = 0; line < _lineHeights.Length; line++)
            {
                for (int i = line * _perLine; i < Mathf.Min(n, (line + 1) * _perLine); i++)
                    SetChildAlongAxis(rectChildren[i], 1, y, _lineHeights[line]);
                y += _lineHeights[line] + Spacing;
            }
        }
    }

    /// <summary>
    /// One tooltip for every kit window: the full caption of an abbreviated button, shown by the pointer while it
    /// hovers the button.
    /// </summary>
    internal static class KitTooltip
    {
        private static GameObject _root;
        private static RectTransform _box;
        private static Image _back;
        private static Text _text;
        private static object _owner;

        public static void Show(object owner, string text)
        {
            if (string.IsNullOrEmpty(text))
                return;
            Ensure();
            _owner = owner;
            _text.text = text;
            _text.font = KitTheme.ButtonFont;
            _text.color = KitTheme.Text;
            _back.color = KitTheme.Field;
            _root.SetActive(true);
            Follow.Place();
        }

        public static void Hide(object owner)
        {
            if (_owner == owner)
                HideAll();
        }

        public static void HideAll()
        {
            _owner = null;
            if (_root)
                _root.SetActive(false);
        }

        private static void Ensure()
        {
            if (_root)
                return;
            _root = new GameObject("VC_Tooltip_uGUI");
            Object.DontDestroyOnLoad(_root);
            var canvas = _root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32000;
            _box = KitElement.NewRect("Box", _root.transform);
            _box.anchorMin = _box.anchorMax = Vector2.zero;
            _box.pivot = new Vector2(0f, 1f);
            _back = _box.gameObject.AddComponent<Image>();
            _back.raycastTarget = false;
            var fitter = _box.gameObject.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var group = _box.gameObject.AddComponent<HorizontalLayoutGroup>();
            group.padding = new RectOffset(6, 6, 3, 3);
            group.childControlWidth = group.childControlHeight = true;
            var textRect = KitElement.NewRect("Text", _box);
            _text = textRect.gameObject.AddComponent<Text>();
            _text.fontSize = 14;
            _text.raycastTarget = false;
            _text.horizontalOverflow = HorizontalWrapMode.Overflow;
            _box.gameObject.AddComponent<Follow>();
        }

        private sealed class Follow : MonoBehaviour
        {
            private void Update() => Place();

            internal static void Place()
            {
                if (!_box)
                    return;
                Vector2 p = Input.mousePosition;
                var size = _box.rect.size;
                float x = Mathf.Clamp(p.x + 14f, 0f, Mathf.Max(0f, Screen.width - size.x));
                float y = p.y - 18f;
                if (y - size.y < 0f)
                    y = p.y + size.y + 8f;
                _box.anchoredPosition = new Vector2(x, y);
            }
        }
    }
}
