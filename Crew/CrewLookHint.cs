using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Key hints over a looked-at crewman ("J  ask for a chart"), drawn exactly like the game's own control hints on
    /// cargo and winches: copies of <see cref="LookUI"/>'s controls text (font, colour, material, size, anchor), pinned
    /// at the crewman's chest and turned to the camera the way LookUI turns itself. As in the look text
    /// (<see cref="LookControlLines"/>), the keys are a column of their own, right-aligned where the game's key icons
    /// end, and the descriptions start beside them. Whoever wants a hint calls <see cref="Show"/> every frame it
    /// applies; <see cref="Tick"/> hides them a frame after the calls stop.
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

        /// <summary>Shows <paramref name="description"/> over <paramref name="crew"/> this frame, <paramref name="key"/> beside it.</summary>
        internal static void Show(Crewman crew, string key, string description)
        {
            var cam = Camera.main;
            var nav = CrewNavigationCoordinator.Instance;
            if (crew == null || string.IsNullOrEmpty(description) || !cam || nav == null
                || !nav.TryGetCrewWorldPose(crew, out var feet, out var rotation) || !Ensure())
                return;
            Show(crew, feet + rotation * Vector3.up * ChestHeight, cam, key, description);
        }

        /// <summary>The same over someone who is not of the crew, standing at <paramref name="feet"/>.</summary>
        internal static void Show(Vector3 feet, string key, string description)
        {
            var cam = Camera.main;
            if (cam && Ensure())
                Show(null, feet + Vector3.up * ChestHeight, cam, key, description);
        }

        private static void Show(Crewman crew, Vector3 at, Camera cam, string key, string description)
        {
            // Several keys can apply to one crewman (a navigator: J for a chart, L for the Island Log): each caller's
            // hint goes on its own line, for this frame.
            if (_shownFrame != Time.frameCount || _frameCrew != crew)
            {
                FrameKeys.Clear();
                FrameLines.Clear();
            }
            else if (FrameLines.Contains(description))
                return;
            FrameKeys.Add(key ?? "");
            FrameLines.Add(description);
            _frameCrew = crew;
            string text = string.Join("\n", FrameLines.ToArray());
            string keys = string.Join("\n", FrameKeys.ToArray());
            if (_text.text != text)
                _text.text = text;
            if (_keys.text != keys)
                _keys.text = keys;
            var t = _root.transform;
            t.position = at;
            // LookUI.ShowLookText: the look UI faces the camera, its texts turned 180° inside it.
            t.LookAt(cam.transform);
            if (!_root.activeSelf)
                _root.SetActive(true);
            _shownFrame = Time.frameCount;
        }

        /// <summary>Each frame: hides the hint once nobody has shown it since the last frame.</summary>
        internal static void Tick()
        {
            if (_root && _root.activeSelf && Time.frameCount - _shownFrame > 1)
                _root.SetActive(false);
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
            _keys = LookControlLines.NewKeyColumn(look, style, _root.transform, "hint keys");
            _root.SetActive(false);
            return true;
        }
    }
}
