using System.IO;
using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    // Controls for the diagnostic session log players can send with bug reports.
    public sealed class DiagnosticsWindow : KitWindow
    {
        public override string WindowKey => "DiagnosticsWindow";
        protected override string Title => "Diagnostics";
        protected override Rect DefaultRect => new Rect(880, 20, 320, 330);

        private const int MarkNoteMaxLength = 120;

        private string _lastMessage = "";

        private KitToggle _record, _skip;
        private KitLabel _status, _error, _limits, _message;
        private KitSlider _interval, _size, _files;
        private KitField _markNote;
        private KitButton _mark, _copyPath, _openFolder;

        protected override void Build(KitPanel body)
        {
            body.Space(4);

            _record = body.Toggle("Record diagnostic log", Plugin.DiagnosticLogEnabled.Value,
                v => Plugin.DiagnosticLogEnabled.Value = v);
            _status = body.Label("");
            _error = body.Label("");

            body.Space(6);
            _interval = body.Slider("", 0.25f, 10f, Plugin.DiagnosticSnapshotIntervalSeconds.Value, v =>
            {
                float rounded = Mathf.Max(0.25f, Mathf.Round(v * 4f) / 4f);
                if (!Mathf.Approximately(rounded, Plugin.DiagnosticSnapshotIntervalSeconds.Value))
                    Plugin.DiagnosticSnapshotIntervalSeconds.Value = rounded;
            }, v => "Snapshot every " + (Mathf.Round(v * 4f) / 4f).ToString("0.##") + " s");

            _limits = body.Label("");
            _size = body.Slider("", 1f, 50f, Plugin.DiagnosticMaxFileSizeMb.Value, v =>
            {
                int size = Mathf.RoundToInt(v);
                if (size != Plugin.DiagnosticMaxFileSizeMb.Value)
                    Plugin.DiagnosticMaxFileSizeMb.Value = size;
            }, v => Mathf.RoundToInt(v) + " MB per file", wholeNumbers: true);
            _files = body.Slider("", 1f, 9f, Plugin.DiagnosticMaxFiles.Value, v =>
            {
                int files = Mathf.RoundToInt(v);
                if (files != Plugin.DiagnosticMaxFiles.Value)
                    Plugin.DiagnosticMaxFiles.Value = files;
            }, v => Mathf.RoundToInt(v) + " files", wholeNumbers: true);

            _skip = body.Toggle("Skip snapshots when nothing changes", Plugin.DiagnosticSkipUnchangedSnapshots.Value,
                v => Plugin.DiagnosticSkipUnchangedSnapshots.Value = v);

            body.Space(8);
            body.Label("Mark this moment (optional note):");
            var markRow = body.Row();
            markRow.Go.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
            _markNote = Field(markRow, "");
            _markNote.Input.characterLimit = MarkNoteMaxLength;
            _mark = markRow.Button("Mark", () =>
            {
                DiagnosticRecorder.Mark(_markNote.Input.text ?? "");
                _lastMessage = "Marked at " + FormatGameTime();
                _markNote.Input.text = "";
                _markNote.Input.DeactivateInputField();
            }, 60f);

            body.Space(8);
            var pathRow = body.Row();
            _copyPath = pathRow.Button("Copy log path", () =>
            {
                string path = DiagnosticLog.LogPath;
                GUIUtility.systemCopyBuffer = path;
                _lastMessage = "Copied " + path;
            });
            _openFolder = pathRow.Button("Open folder", () =>
                Application.OpenURL("file:///" + Path.GetDirectoryName(DiagnosticLog.LogPath).Replace('\\', '/')));

            _message = body.Label("");
        }

        protected override void Refresh()
        {
            bool recording = Plugin.DiagnosticLogEnabled.Value;
            _record.Value = recording;

            if (DiagnosticLog.IsWritingFile)
                _status.Set("Recording · " + (DiagnosticLog.CurrentFileBytes / 1024) + " KB · " + DiagnosticLog.LinesWritten + " lines");
            else
                _status.Set(recording ? "Starting…" : "Not recording");

            string error = DiagnosticLog.LastError;
            _error.Visible = !string.IsNullOrEmpty(error);
            if (_error.Visible)
                _error.Set("Error: " + error);

            _interval.Value = Plugin.DiagnosticSnapshotIntervalSeconds.Value;
            int sizeMb = Plugin.DiagnosticMaxFileSizeMb.Value;
            int files = Plugin.DiagnosticMaxFiles.Value;
            _limits.Set("Max " + sizeMb + " MB per file × " + files + " files");
            _size.Value = sizeMb;
            _files.Value = files;
            _skip.Value = Plugin.DiagnosticSkipUnchangedSnapshots.Value;

            _mark.Interactable = DiagnosticLog.IsRecording;
            bool hasPath = !string.IsNullOrEmpty(DiagnosticLog.LogPath);
            _copyPath.Interactable = hasPath;
            _openFolder.Interactable = hasPath;

            _message.Visible = !string.IsNullOrEmpty(_lastMessage);
            if (_message.Visible)
                _message.Set(_lastMessage);
        }

        private static string FormatGameTime()
        {
            if (Sun.sun == null)
                return "?";
            float t = Sun.sun.globalTime;
            int h = Mathf.FloorToInt(t) % 24;
            int m = Mathf.FloorToInt((t - Mathf.Floor(t)) * 60f);
            return h.ToString("00") + ":" + m.ToString("00");
        }
    }
}
