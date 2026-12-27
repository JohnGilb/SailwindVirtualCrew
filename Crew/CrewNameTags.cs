using System.Collections.Generic;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A crewman's name floats over their head while the player is close: within the reach the game's pointer has
    /// for naming cargo (<see cref="Range"/>, GoPointer's ray length). The tag is drawn in the game's own look-text
    /// style (font, material, size copied from <see cref="LookUI"/>'s item name) with a black outline for contrast,
    /// and turned to face the camera. Recruits waiting at a trader aren't tagged: pointing at them already names them.
    /// </summary>
    internal static class CrewNameTags
    {
        /// <summary>GoPointer.DoRaycast's maxDistance: how close an item must be for its name to show.</summary>
        internal const float Range = 1.8f;
        private const float StandingHeadTop = 1.85f;
        private const float AboveEye = 0.3f;
        private const float AboveHead = 0.15f;
        // Body points the player's distance is measured to (feet up to the head), like the pointer's ray hitting them.
        private const float BodyLow = 0.2f;
        // Nobody's head is farther than this from their feet, however they sit, lie or hang.
        private const float BodyReach = 3f;
        private const int RosterEvery = 30;
        // Outline thickness, as a share of a line's height.
        private const float OutlineWidth = 0.1f;
        private const float LineHeightPerFontSize = 0.17f;
        private const string Prefix = "VC_CrewNameTag_";
        private static readonly Color OutlineColor = new Color(0f, 0f, 0f, 1f);
        private static readonly Vector2[] OutlineDirections =
        {
            new Vector2(1f, 0f), new Vector2(-1f, 0f), new Vector2(0f, 1f), new Vector2(0f, -1f),
            new Vector2(0.71f, 0.71f), new Vector2(-0.71f, 0.71f), new Vector2(0.71f, -0.71f), new Vector2(-0.71f, -0.71f),
        };

        private static readonly AccessTools.FieldRef<LookUI, TextMesh> ExtraText =
            AccessTools.FieldRefAccess<LookUI, TextMesh>("extraText");

        private sealed class Tag
        {
            internal GameObject Root;
            internal TextMesh Main;
            internal readonly List<TextMesh> Outline = new List<TextMesh>();
            internal string Text => Main ? Main.text : "";
        }

        private static readonly Dictionary<string, Tag> _tags = new Dictionary<string, Tag>();
        private static readonly HashSet<string> _shown = new HashSet<string>();
        // Everyone farther off is looked at every so many frames, which is soon enough to walk up to them.
        private const int FarEvery = 6;
        private static readonly HashSet<string> _near = new HashSet<string>();
        private static readonly List<string> _stale = new List<string>();
        private static TextMesh _style;

        /// <summary>Each frame: shows the tags of crew within reach, over where their bodies are drawn this frame.</summary>
        internal static void Tick()
        {
            _shown.Clear();
            var mgr = VirtualCrewManager.Instance;
            var nav = CrewNavigationCoordinator.Instance;
            var cam = Camera.main;
            bool canSee = mgr != null && nav != null && cam
                          && !GameState.sleeping && !GameState.inBed && !BoatCamera.on && !GameState.currentlyLoading;
            if (canSee && Style() != null)
            {
                Vector3 eye = cam.transform.position;
                int place = Time.frameCount % FarEvery;
                foreach (var c in mgr.Crew)
                {
                    bool turn = ++place % FarEvery == 0;
                    if (c == null || string.IsNullOrEmpty(c.Id) || !turn && !_near.Contains(c.Id))
                        continue;
                    if (!nav.TryGetCrewWorldPose(c, out var feet, out var rotation)
                        || (feet - eye).sqrMagnitude > (Range + BodyReach) * (Range + BodyReach))
                    {
                        _near.Remove(c.Id);
                        continue;
                    }
                    _near.Add(c.Id);
                    Vector3 up = rotation * Vector3.up;
                    Vector3 head = feet + up * StandingHeadTop;
                    Vector3 top = head + up * AboveHead;
                    // Seated or lying, the posed eye says where the head really is.
                    if (nav.TryGetCrewBody(c) is ICrewBodyAnimator body && body.TryGetEye(out var bodyEye))
                    {
                        head = bodyEye;
                        top = bodyEye + up * AboveEye;
                    }
                    if (DistanceToSegment(eye, feet + up * BodyLow, head) > Range || Hidden(eye, head))
                        continue;
                    Show(c, top, eye);
                }
            }

            // Out of reach, gone from the roster, or the player can't look: hide (and drop tags with no crewman).
            _stale.Clear();
            bool roster = Time.frameCount % RosterEvery == 0;
            foreach (var kv in _tags)
            {
                var root = kv.Value.Root;
                if (!root)
                {
                    _stale.Add(kv.Key);
                    continue;
                }
                if (!_shown.Contains(kv.Key) && root.activeSelf)
                    root.SetActive(false);
                if (roster && (mgr == null || mgr.Crew.Find(c => c != null && c.Id == kv.Key) == null))
                    _stale.Add(kv.Key);
            }
            foreach (var id in _stale)
            {
                if (_tags.TryGetValue(id, out var t) && t.Root) Object.Destroy(t.Root);
                _tags.Remove(id);
            }
        }

        /// <summary>Harness: the names whose tags show now.</summary>
        internal static List<string> Showing()
        {
            var list = new List<string>();
            foreach (var t in _tags.Values)
                if (t.Root && t.Root.activeSelf) list.Add(t.Text);
            return list;
        }

        internal static void Shutdown()
        {
            foreach (var t in _tags.Values)
                if (t.Root) Object.Destroy(t.Root);
            _tags.Clear();
            _shown.Clear();
            _style = null;
        }

        private static void Show(Crewman c, Vector3 top, Vector3 eye)
        {
            if (!_tags.TryGetValue(c.Id, out var tag) || !tag.Root)
            {
                tag = Create(c.Id);
                if (tag == null) return;
                _tags[c.Id] = tag;
            }
            if (tag.Main.text != c.Name)
                SetText(tag, c.Name);
            var t = tag.Root.transform;
            t.position = top;
            // A TextMesh reads correctly with its forward pointing away from the viewer.
            Vector3 away = top - eye;
            if (away.sqrMagnitude > 1e-6f) t.rotation = Quaternion.LookRotation(away, Vector3.up);
            if (!tag.Root.activeSelf) tag.Root.SetActive(true);
            _shown.Add(c.Id);
        }

        private static void SetText(Tag tag, string text)
        {
            tag.Main.text = text;
            foreach (var o in tag.Outline)
                o.text = text;
            // The outline copies sit a fixed share of a line's height off the main text, whatever the font's size
            // (a TextMesh line is about 0.17 × fontSize × characterSize local units tall; measured on the look text).
            int fontSize = tag.Main.fontSize > 0 ? tag.Main.fontSize : 13;
            float lineHeight = fontSize * tag.Main.characterSize * LineHeightPerFontSize;
            float width = lineHeight * OutlineWidth;
            for (int i = 0; i < tag.Outline.Count; i++)
            {
                Vector2 d = OutlineDirections[i] * width;
                // A hair behind the main text too, so it draws over the outline whatever the sorting.
                tag.Outline[i].transform.localPosition = new Vector3(d.x, d.y, width * 0.5f);
            }
        }

        // A mast or a deck between the player and the head hides the name, as it would the crewman.
        private static bool Hidden(Vector3 eye, Vector3 head)
        {
            Vector3 v = head - eye;
            float d = v.magnitude;
            return d > 0.01f && Physics.Raycast(eye, v / d, out var hit, d, CrewLookTargeting.SightMask, QueryTriggerInteraction.Ignore) && hit.distance < d - 0.3f;
        }

        private static float DistanceToSegment(Vector3 p, Vector3 a, Vector3 b)
        {
            Vector3 ab = b - a;
            float len = ab.sqrMagnitude;
            float t = len > 1e-6f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / len) : 0f;
            return (p - (a + ab * t)).magnitude;
        }

        // The game's look text (the item name over cargo), which the tags copy.
        private static TextMesh Style()
        {
            if (_style) return _style;
            var look = Object.FindObjectOfType<LookUI>();
            _style = look ? ExtraText(look) : null;
            return _style;
        }

        private static Tag Create(string id)
        {
            var style = Style();
            if (!style) return null;
            var root = new GameObject(Prefix + id);
            Object.DontDestroyOnLoad(root);
            root.transform.localScale = style.transform.lossyScale;
            var tag = new Tag { Root = root };
            // Outline first and sorted below, so the main text draws over it.
            for (int i = 0; i < OutlineDirections.Length; i++)
                tag.Outline.Add(AddText(root.transform, "Outline", style, OutlineColor, 0));
            tag.Main = AddText(root.transform, "Text", style, style.color, 1);
            root.SetActive(false);
            return tag;
        }

        private static TextMesh AddText(Transform parent, string name, TextMesh style, Color color, int order)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var text = go.AddComponent<TextMesh>();
            text.font = style.font;
            text.fontSize = style.fontSize;
            text.fontStyle = style.fontStyle;
            text.characterSize = style.characterSize;
            text.lineSpacing = style.lineSpacing;
            text.color = color;
            text.richText = false;
            text.anchor = TextAnchor.LowerCenter;
            text.alignment = TextAlignment.Center;
            var source = style.GetComponent<MeshRenderer>();
            var renderer = go.GetComponent<MeshRenderer>();
            if (source && renderer)
            {
                renderer.sharedMaterial = source.sharedMaterial;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.sortingOrder = order;
            }
            return text;
        }
    }
}
