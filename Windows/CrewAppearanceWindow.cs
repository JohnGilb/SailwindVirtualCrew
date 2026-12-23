using System;
using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Edits one crewman's look and voice. The look (Sailwind Player Model mod only): gender, each body part and each
    /// color, with a rotating preview; the crewman's body aboard restyles as the edit goes. The voice (always): the
    /// sample set, pitch, scale, speed and variety, with a Preview button that says a line in it. Save keeps both on
    /// the crewman (saved with the game), Cancel puts the old ones back. Opened from the Crew Roster.
    /// </summary>
    public class CrewAppearanceWindow : KitWindow
    {
        public override string WindowKey => "CrewAppearanceWindow";
        protected override string Title => "Appearance";
        protected override Rect DefaultRect => new Rect(1270, 20, 560, 720);
        protected override float[] WidthBreakpoints => SideBySide;
        private static readonly float[] SideBySide = { 540f };
        protected override string CurrentTitle => _crewman != null ? "Appearance: " + _crewman.Name : "Appearance";

        // Every Open starts a new edit (a new editor, or none), so the widgets are rebuilt for it.
        protected override int StructureVersion => _editVersion;

        private const float PreviewWidth = 220f;
        private const float ArrowWidth = 30f;
        private const float LabelWidth = 90f;
        private const float ValueWidth = 110f;
        private const float DragTurnDegreesPerPixel = 0.6f;
        private const float TurnStepDegrees = 30f;

        private Crewman _crewman;
        private ICrewAppearanceEditor _editor;
        private string _message;
        private int _editVersion;

        private KitImage _preview;
        private KitLabel _preparing;
        private readonly List<KitPanel> _rows = new List<KitPanel>();
        private readonly List<KitLabel> _rowLabels = new List<KitLabel>();
        private readonly List<KitLabel> _rowValues = new List<KitLabel>();

        // The voice being edited: a copy, so Cancel leaves the crewman's own alone.
        private VoiceProfile _voice;
        private bool _female;
        private string _lastLook;
        private SpeechVoice _previewVoice;
        private KitLabel _previewText;
        private Utterance _previewLine;
        private readonly List<KeyValuePair<KitLabel, Func<string>>> _voiceValues = new List<KeyValuePair<KitLabel, Func<string>>>();

        // Pitch from C2 to C7; speed from 17 ms to 183 ms a letter.
        private const int LowestPitch = 2 * 12, HighestPitch = 7 * 12;
        private const int MaxDelay = 10;
        private const int MaxNoteVar = 8;
        private const float VarianceStep = 0.02f, MaxVariance = 0.3f;

        public bool IsEditing(Crewman crewman) => showWindow && _crewman == crewman;

        /// <summary>Start editing <paramref name="crewman"/>'s look, ending any edit already open without saving.</summary>
        public void Open(Crewman crewman)
        {
            EndEdit(keep: false);
            _crewman = crewman;
            _message = null;

            string appearance = CrewVisualFactory.ResolveAppearance(crewman);
            var liveBody = CrewNavigationCoordinator.Instance.TryGetCrewBody(crewman);
            _editor = PlayerModelCrewBodies.TryBeginEdit(appearance, liveBody);
            if (_editor == null)
                _message = PlayerModelCrewBodies.IsEnabled
                    ? "The appearance editor is not available yet. Try again once a port or ship has loaded."
                    : "Changing how crew look needs the Sailwind Player Model mod.";

            _female = CrewSpeech.IsFemale(crewman);
            _voice = CrewSpeech.VoiceOf(crewman).Clone();
            _lastLook = _editor?.Result;

            _editVersion++;
            SetVisible(true);
        }

        protected override void Update()
        {
            // The crewman left the crew (fired, removed) while their look was open.
            if (showWindow && _crewman != null && !VirtualCrewManager.Instance.Roster.All.Contains(_crewman))
                Close(keep: false);
            // Hidden without Save or Cancel (the title bar's close button, the harness): put the old look back.
            else if (!showWindow && _editor != null)
                EndEdit(keep: false);

            base.Update();
        }

        protected override void OnDestroy()
        {
            EndEdit(keep: false);
            _previewVoice?.Destroy();
            _previewVoice = null;
            base.OnDestroy();
        }

        protected override void Build(KitPanel body)
        {
            _preview = null;
            _preparing = null;
            _rows.Clear();
            _rowLabels.Clear();
            _rowValues.Clear();
            _voiceValues.Clear();
            _previewText = null;

            if (_crewman == null)
            {
                body.Label("Nothing to edit.");
                body.Button("Close", () => Close(keep: false));
                return;
            }

            if (_editor == null)
                body.Label(_message ?? "Nothing to edit.", KitTextStyle.Plain, TextAnchor.MiddleLeft);
            else
            {
                // The preview beside the look's rows when there is room, above them when not.
                var top = WidthTier > 0 ? FixedRow(body.Row(8f)) : body;
                BuildPreview(top);
                BuildRows(top);
            }

            body.Space(8);
            BuildVoice(body);

            body.Space(8);
            var actions = body.Row();
            if (_editor != null)
                actions.Button("Randomize Look", () => _editor?.Randomize());
            actions.Button("Save", () => Close(keep: true));
            actions.Button("Cancel", () => Close(keep: false));
        }

        // ---------------------------------------------------------------- voice

        private void BuildVoice(KitPanel body)
        {
            body.Heading("Voice");
            VoiceRow(body, "Voice", () => Capitalize(_voice.Voice), d => _voice.Voice = Cycle(VoiceProfile.Voices, _voice.Voice, d));
            VoiceRow(body, "Pitch", () => VoiceProfile.NoteNames[_voice.Root] + _voice.Octave, d =>
            {
                int semi = Mathf.Clamp(_voice.Semitone + d, LowestPitch, HighestPitch);
                VoiceRoll.SetPitch(_voice, semi);
            });
            VoiceRow(body, "Scale", () => Capitalize(_voice.Scale), d => _voice.Scale = Cycle(new List<string>(VoiceProfile.Scales.Keys).ToArray(), _voice.Scale, d));
            VoiceRow(body, "Speed", () => Mathf.RoundToInt((_voice.Delay + 1) * 1000f / 60f) + " ms", d => _voice.Delay = Mathf.Clamp(_voice.Delay - d, 0, MaxDelay));
            VoiceRow(body, "Notes", () => _voice.ScaleSteps() == null ? "-" : (_voice.NoteVar + 1).ToString(),
                d => _voice.NoteVar = Mathf.Clamp(_voice.NoteVar + d, 0, MaxNoteVar));
            VoiceRow(body, "Wobble", () => _voice.ScaleSteps() == null ? _voice.Variance.ToString("0.00") : "-",
                d => _voice.Variance = Mathf.Clamp(Mathf.Round((_voice.Variance + d * VarianceStep) / VarianceStep) * VarianceStep, 0f, MaxVariance));

            var buttons = body.Row();
            buttons.Button("Preview", Preview);
            buttons.Button("Re-roll Voice", () =>
            {
                _voice = VoiceRoll.Roll(_crewman.Id, _female);
                Preview();
            });
            _previewText = body.Label("", KitTextStyle.Plain, TextAnchor.MiddleCenter);
        }

        // A label, arrows and the value; any change marks the voice as set by hand.
        private void VoiceRow(KitPanel body, string label, Func<string> value, Action<int> step)
        {
            var line = FixedRow(body.Row());
            line.Label(label).Size(width: LabelWidth);
            line.Button("<", () => { step(-1); _voice.Custom = true; }, ArrowWidth);
            var shown = line.Label(value());
            shown.Size(width: ValueWidth);
            line.Button(">", () => { step(1); _voice.Custom = true; }, ArrowWidth);
            _voiceValues.Add(new KeyValuePair<KitLabel, Func<string>>(shown, value));
        }

        // Says a short line in the voice being edited (not saved, and no event: nobody aboard really spoke).
        private void Preview()
        {
            if (_crewman == null || _voice == null)
                return;
            if (_previewVoice == null)
                _previewVoice = new SpeechVoice(gameObject, spatial: false);
            var line = CrewSpeech.Picker.Pick("voice.preview", new LineContext().WithSpeaker(_crewman, _female));
            string text = line?.Text ?? "Aye aye, " + CrewSpeech.AnyTitle() + "! " + _crewman.Name + ", at your service.";
            _previewLine = CrewSpeech.Speak(text, _voice, AnimaleseScheduler.Seed(_crewman.Id, text), _previewVoice, play: true);
        }

        private static string Cycle(string[] options, string current, int step)
        {
            int i = Array.IndexOf(options, current);
            if (i < 0) i = 0;
            return options[((i + step) % options.Length + options.Length) % options.Length];
        }

        private static string Capitalize(string s) =>
            string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

        private void BuildPreview(KitPanel top)
        {
            var column = top.Column();
            column.Size(width: PreviewWidth);
            float height = PreviewWidth * _editor.PreviewHeightPerWidth;

            _preview = column.Image(_editor.PreviewTexture, height);
            // Drag across the preview to turn the model.
            _preview.Raw.raycastTarget = true;
            _preview.Go.AddComponent<PreviewDrag>().Owner = this;

            _preparing = column.Label("Preparing preview...", KitTextStyle.Plain, TextAnchor.MiddleCenter);
            _preparing.Size(height: height);

            var turn = column.Row();
            turn.Button("<", () => _editor?.TurnPreview(TurnStepDegrees));
            turn.Button(">", () => _editor?.TurnPreview(-TurnStepDegrees));
        }

        private void BuildRows(KitPanel top)
        {
            var column = top.Column();
            column.Size(flexibleWidth: 1f);
            for (int i = 0; i < _editor.RowCount; i++)
            {
                int row = i;
                var line = FixedRow(column.Row());
                var label = line.Label(_editor.RowLabel(row));
                label.Size(width: LabelWidth);
                line.Button("<", () => _editor?.Step(row, -1), ArrowWidth);
                var value = line.Label(_editor.RowValue(row));
                value.Size(width: ValueWidth);
                line.Button(">", () => _editor?.Step(row, 1), ArrowWidth);
                _rows.Add(line);
                _rowLabels.Add(label);
                _rowValues.Add(value);
            }
        }

        protected override void Refresh()
        {
            foreach (var v in _voiceValues)
                v.Key.Set(v.Value());
            if (_previewText != null)
            {
                // The preview line appears letter by letter, as it would over their head.
                string text = _previewLine?.Text ?? "";
                int n = _previewLine == null ? 0 : Mathf.Min(text.Length, _previewLine.Revealed(PlayClock.Now));
                _previewText.Set(text.Substring(0, n));
            }

            if (_editor == null || _preview == null)
                return;

            // A change of sex in the look moves the pitch into the new range, unless the voice was set by hand.
            string look = _editor.Result;
            if (look != _lastLook)
            {
                _lastLook = look;
                if (PlayerModelCrewBodies.TryGetFemale(look, out bool female) && female != _female)
                {
                    _female = female;
                    if (_voice != null && !_voice.Custom)
                        VoiceRoll.SetPitch(_voice, VoiceRoll.RollSemitone(_crewman.Id, female));
                }
            }

            var texture = _editor.PreviewTexture;
            _preview.Texture = texture;
            _preview.Visible = texture != null;
            _preparing.Visible = texture == null;

            for (int row = 0; row < _rows.Count && row < _editor.RowCount; row++)
            {
                bool shown = _editor.IsRowShown(row);
                _rows[row].Visible = shown;
                if (!shown)
                    continue;
                _rowLabels[row].Set(_editor.RowLabel(row));
                _rowValues[row].Set(_editor.RowValue(row));
            }
        }

        // A row whose fixed-width cells keep their widths instead of sharing out the spare room.
        private static KitPanel FixedRow(KitPanel row)
        {
            row.Go.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
            return row;
        }

        private void Close(bool keep)
        {
            EndEdit(keep);
            SetVisible(false);
        }

        private void EndEdit(bool keep)
        {
            if (_editor != null)
            {
                if (keep && _crewman != null)
                {
                    _crewman.SetAppearance(_editor.Result);
                    CrewDebugLog.Debug("PlayerModel", "Saved appearance for crew='" + _crewman.Name + "': " + _crewman.Appearance);
                }
                _editor.Close(keep);
                _editor = null;
                // Either way the live figure was dressed and dressed again while the edit was open.
                if (_crewman != null)
                    Api.CrewFigures.Changed(_crewman.Id, Api.FigureChange.Redressed);
            }
            if (keep && _crewman != null && _voice != null)
            {
                _crewman.SetVoice(_voice.Clone());
                CrewDebugLog.Debug("Speech", "Saved voice for crew='" + _crewman.Name + "': " + _voice.Describe() + (_voice.Custom ? " (custom)" : ""));
            }
            _previewVoice?.Stop();
            _previewLine = null;
            _voice = null;
            _crewman = null;
        }

        /// <summary>Turns the model as the mouse drags across the preview.</summary>
        private sealed class PreviewDrag : MonoBehaviour, IBeginDragHandler, IDragHandler
        {
            internal CrewAppearanceWindow Owner;

            public void OnBeginDrag(PointerEventData e) { }

            public void OnDrag(PointerEventData e)
            {
                Owner?._editor?.TurnPreview(-e.delta.x * DragTurnDegreesPerPixel);
            }
        }
    }
}
