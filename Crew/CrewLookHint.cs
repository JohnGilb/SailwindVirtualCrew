using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Key hints over a looked-at crewman ("J  ask for a chart"), drawn exactly like the game's own control hints on
    /// cargo and winches: copies of <see cref="LookUI"/>'s controls text (font, colour, material, size, anchor), pinned
    /// at the crewman's chest and turned to the camera the way LookUI turns itself. As in the look text
    /// (<see cref="LookControlLines"/>), the keys are a column of their own, right-aligned where the game's key icons
    /// end, and the descriptions start beside them. Whoever wants a hint calls <see cref="Show"/> every frame it
    /// applies; <see cref="Tick"/> hides them a frame after the calls stop.
    /// <para>The mouse works the hints too: with empty hands and nothing of the game's under the crosshair, the wheel
    /// picks a line (highlighted) and a left-click (the game's Pick Up, on release) does what that line's key does. Nothing
    /// is picked until the wheel turns, so a stray click at a crewman does nothing.</para>
    /// </summary>
    internal static class CrewLookHint
    {
        /// <summary>Height above the feet the hint is pinned at, as LookUI pins its text at an item's centre.</summary>
        private const float ChestHeight = 1.15f;

        private static readonly AccessTools.FieldRef<LookUI, TextMesh> ControlsText =
            AccessTools.FieldRefAccess<LookUI, TextMesh>("controlsText");

        private static GameObject _root;
        private static TextMesh _text;
        private static TextMesh _keys;
        private static int _shownFrame = -10;
        private static Crewman _frameCrew;
        private static readonly List<string> FrameKeys = new List<string>();
        private static readonly List<string> FrameLines = new List<string>();
        private static readonly List<Action> FrameActions = new List<Action>();
        // The last whole frame's lines: the dialogs' Updates and the Tick run in no set order, so mid-frame the lists
        // being built may hold only some of them.
        private static readonly List<string> PrevLines = new List<string>();
        private static readonly List<Action> PrevActions = new List<Action>();
        private static Crewman _prevCrew;

        // The lines the mouse works on: this frame's once complete, else the last frame's.
        private static bool Building => _shownFrame == Time.frameCount;
        private static List<string> Lines => Building ? PrevLines : FrameLines;
        private static List<Action> Actions => Building ? PrevActions : FrameActions;
        private static Crewman LinesCrew => Building ? _prevCrew : _frameCrew;

        private static readonly AccessTools.FieldRef<GoPointer, GoPointerButton> PointedAtButton =
            AccessTools.FieldRefAccess<GoPointer, GoPointerButton>("pointedAtButton");

        /// <summary>The highlighted line's description (wheel), for <see cref="_selectedCrew"/>; null when none is.</summary>
        private static string _selected;
        private static Crewman _selectedCrew;
        /// <summary>The left button went down on <see cref="_selected"/>: it acts when the button comes up there.</summary>
        private static bool _clickArmed;

        /// <summary>
        /// The highlight on the picked line, key and description alike: the teal the windows mark a selection with
        /// (<see cref="UI.KitTheme.ButtonSelected"/>), bold (the font is dynamic), against the game's gold hint text.
        /// </summary>
        private static readonly string PickedColour = "#" + ColorUtility.ToHtmlStringRGB(UI.KitTheme.ButtonSelected);

        /// <summary>
        /// Shows <paramref name="description"/> over <paramref name="crew"/> this frame, <paramref name="key"/> beside it.
        /// <paramref name="activate"/>: what the line does when picked with the wheel and clicked (as its key does).
        /// </summary>
        internal static void Show(Crewman crew, string key, string description, Action activate = null)
        {
            var cam = Camera.main;
            var nav = CrewNavigationCoordinator.Instance;
            if (crew == null || string.IsNullOrEmpty(description) || !cam || nav == null
                || !nav.TryGetCrewWorldPose(crew, out var feet, out var rotation) || !Ensure())
                return;
            Show(crew, feet + rotation * Vector3.up * ChestHeight, cam, key, description, activate);
        }

        /// <summary>The same over someone who is not of the crew, standing at <paramref name="feet"/>.</summary>
        internal static void Show(Vector3 feet, string key, string description, Action activate = null)
        {
            var cam = Camera.main;
            if (cam && Ensure())
                Show(null, feet + Vector3.up * ChestHeight, cam, key, description, activate);
        }

        private static void Show(Crewman crew, Vector3 at, Camera cam, string key, string description, Action activate)
        {
            // Several keys can apply to one crewman (a navigator: J for a chart, L for the Island Log): each caller's
            // hint goes on its own line, for this frame.
            if (_shownFrame != Time.frameCount || _frameCrew != crew)
            {
                if (_shownFrame != Time.frameCount)
                {
                    PrevLines.Clear();
                    PrevActions.Clear();
                    _prevCrew = null;
                    if (_shownFrame == Time.frameCount - 1)
                    {
                        PrevLines.AddRange(FrameLines);
                        PrevActions.AddRange(FrameActions);
                        _prevCrew = _frameCrew;
                    }
                }
                FrameKeys.Clear();
                FrameLines.Clear();
                FrameActions.Clear();
            }
            else if (FrameLines.Contains(description))
                return;
            FrameKeys.Add(key ?? "");
            FrameLines.Add(description);
            FrameActions.Add(activate);
            _frameCrew = crew;
            Render();
            var t = _root.transform;
            t.position = at;
            // LookUI.ShowLookText: the look UI faces the camera, its texts turned 180° inside it.
            t.LookAt(cam.transform);
            if (!_root.activeSelf)
                _root.SetActive(true);
            _shownFrame = Time.frameCount;
        }

        // The lines as text, the picked one highlighted.
        private static void Render()
        {
            if (!_text || !_keys)
                return;
            int picked = _selected != null && _selectedCrew == _frameCrew ? FrameLines.IndexOf(_selected) : -1;
            var lines = new string[FrameLines.Count];
            var keys = new string[FrameKeys.Count];
            for (int i = 0; i < lines.Length; i++)
            {
                lines[i] = i == picked ? Highlight(FrameLines[i]) : FrameLines[i];
                keys[i] = i == picked && FrameKeys[i].Length > 0 ? Highlight(FrameKeys[i]) : FrameKeys[i];
            }
            string text = string.Join("\n", lines), keyText = string.Join("\n", keys);
            if (_text.text != text)
                _text.text = text;
            if (_keys.text != keyText)
                _keys.text = keyText;
        }

        private static string Highlight(string s) => "<b><color=" + PickedColour + ">" + s + "</color></b>";

        /// <summary>Each frame: hides the hint once nobody has shown it since the last frame; the wheel and the click.</summary>
        internal static void Tick()
        {
            bool live = _root && _root.activeSelf && Time.frameCount - _shownFrame <= 1;
            if (_root && _root.activeSelf && !live)
                _root.SetActive(false);
            if (!live)
            {
                Unpick();
                return;
            }
            // The picked line is gone (another crewman, the hint changed): nothing is picked.
            if (_selected != null && Lines.Count > 0 && (_selectedCrew != LinesCrew || !Lines.Contains(_selected)))
                Unpick();
            if (!MouseFree())
            {
                _clickArmed = false;
                return;
            }
            float wheel = Input.mouseScrollDelta.y;
            if (wheel > 0.01f || wheel < -0.01f)
                Step(wheel > 0f ? -1 : 1);
            if (_selected == null)
                return;
            if (GameInput.GetKeyDown(InputName.PickUp))
                _clickArmed = true;
            else if (_clickArmed && GameInput.GetKeyUp(InputName.PickUp))
            {
                _clickArmed = false;
                int i = Lines.IndexOf(_selected);
                var act = i >= 0 ? Actions[i] : null;
                Unpick();
                try
                {
                    act?.Invoke();
                }
                catch (Exception e)
                {
                    CrewDebugLog.Warn("CrewLookHint", "A picked hint failed: " + e.Message);
                }
            }
        }

        /// <summary>Moves the pick among the lines that can be clicked; from none, down starts at the top and up at the bottom.</summary>
        private static void Step(int step)
        {
            var lines = Lines;
            int count = lines.Count;
            int at = _selected != null ? lines.IndexOf(_selected) : -1;
            if (at < 0)
                at = step > 0 ? -1 : count;
            for (int n = 0; n < count; n++)
            {
                at = ((at + step) % count + count) % count;
                if (Actions[at] != null)
                {
                    _selected = lines[at];
                    _selectedCrew = LinesCrew;
                    _clickArmed = false;
                    Render();
                    return;
                }
            }
        }

        private static void Unpick()
        {
            bool had = _selected != null;
            _selected = null;
            _selectedCrew = null;
            _clickArmed = false;
            if (had)
                Render();
        }

        /// <summary>Empty hands, nothing of the game's pointed at, no text being typed, no conversation: the wheel and the click are free.</summary>
        private static bool MouseFree()
        {
            if (TextInputHotkeySuppressor.ShouldSuppressFavoriteActionHotkeys || ConversationRules.AnyOpen
                || GameState.inCursorMenu || !GameState.playing || BoatCamera.on)
                return false;
            var pointer = NavigatorMapService.PlayerPointer();
            return pointer != null && pointer.GetHeldItem() == null && PointedAtButton(pointer) == null;
        }

        /// <summary>Harness: the picked line's description, or null.</summary>
        internal static string Picked() => _selected;

        /// <summary>Harness: moves the pick as a wheel notch would (1 down, -1 up).</summary>
        internal static string HarnessWheel(int step)
        {
            if (!_root || !_root.activeSelf)
                return null;
            Step(step);
            return _selected;
        }

        /// <summary>Harness: does what the picked line does, as a click would.</summary>
        internal static bool HarnessClick()
        {
            int i = _selected != null ? Lines.IndexOf(_selected) : -1;
            var act = i >= 0 ? Actions[i] : null;
            Unpick();
            act?.Invoke();
            return act != null;
        }

        /// <summary>Harness: the hint showing now (each line "key description"), or null.</summary>
        internal static string Showing()
        {
            if (!_root || !_root.activeSelf)
                return null;
            var lines = new List<string>();
            for (int i = 0; i < FrameLines.Count; i++)
                lines.Add((FrameKeys[i].Length > 0 ? FrameKeys[i] + " " : "") + FrameLines[i]);
            return string.Join("\n", lines.ToArray());
        }

        internal static void Shutdown()
        {
            if (_root)
                Object.Destroy(_root);
            _root = null;
            _text = null;
            _keys = null;
            _shownFrame = -10;
            _selected = null;
            _selectedCrew = null;
            _clickArmed = false;
            FrameActions.Clear();
            PrevLines.Clear();
            PrevActions.Clear();
            _prevCrew = null;
        }

        // Copies of the game's controls text, made once the look UI exists.
        private static bool Ensure()
        {
            if (_root && _text && _keys)
                return true;
            var look = Object.FindObjectOfType<LookUI>();
            var style = look ? ControlsText(look) : null;
            if (!style)
                return false;
            if (_root)
                Object.Destroy(_root);

            _root = new GameObject("VC_CrewLookHint");
            Object.DontDestroyOnLoad(_root);
            _root.transform.localScale = look.transform.lossyScale;
            _root.layer = look.gameObject.layer;

            _text = LookControlLines.CopyStyle(style, _root.transform, "controls text");
            _text.lineSpacing = style.lineSpacing * LookControlLines.HintLineSpacing;
            _text.richText = true;
            _keys = LookControlLines.NewKeyColumn(look, style, _root.transform, "hint keys");
            _keys.richText = true;
            _root.SetActive(false);
            return true;
        }
    }
}
