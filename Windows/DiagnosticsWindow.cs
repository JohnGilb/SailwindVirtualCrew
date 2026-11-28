using System.IO;
using UnityEngine;

namespace SailwindVirtualCrew
{
    // Controls for the diagnostic session log players can send with bug reports.
    public class DiagnosticsWindow : MonoBehaviour, IWindowPosition
    {
        private bool showWindow = false;
        private Rect windowRect = new Rect(880, 20, 320, 330);
        private static readonly int windowId = "VirtualCrewDiagnosticsWindow".GetHashCode();
        private const string MarkNoteControl = "DiagnosticsMarkNote";
        private const string MarkHotkeySuppressContext = "DiagnosticsMarkNote";

        private WindowResizer _resizer;
        private string _markNote = "";
        private string _lastMessage = "";

        public string WindowKey => "DiagnosticsWindow";
        public float[] GetPosition() => new[] { windowRect.x, windowRect.y, _resizer.UserHeight };
        public float[] GetDefaultPosition() => new[] { 880f, 20f, 0f };
        public void SetPosition(float x, float y, float userHeight) { windowRect.x = x; windowRect.y = y; _resizer.UserHeight = userHeight; }

        private void Update()
        {
            if (WindowLayoutUtility.ShouldToggleWindowsThisFrame())
                showWindow = !showWindow;

            TextInputHotkeySuppressor.SetActive(MarkHotkeySuppressContext,
                showWindow && WindowLayoutUtility.ModLayerVisible && TextInputHotkeySuppressor.IsFocusedControl(MarkNoteControl));
        }

        private void OnDestroy()
        {
            TextInputHotkeySuppressor.SetActive(MarkHotkeySuppressContext, false);
        }

        private void OnGUI()
        {
            if (!showWindow) return;
            SailwindGuiStyle.Apply();

            windowRect.height = _resizer.UserHeight > 0f ? _resizer.UserHeight : 330f;
            windowRect = WindowLayoutUtility.DrawClampedWindow(windowId, windowRect, DrawWindow, "Diagnostics");
        }

        private void DrawWindow(int id)
        {
            GUILayout.Space(4);

            bool recording = Plugin.DiagnosticLogEnabled.Value;
            bool wantRecording = GUILayout.Toggle(recording, " Record diagnostic log");
            if (wantRecording != recording)
                Plugin.DiagnosticLogEnabled.Value = wantRecording;

            if (DiagnosticLog.IsRecording)
                GUILayout.Label("Recording · " + (DiagnosticLog.CurrentFileBytes / 1024) + " KB · " + DiagnosticLog.LinesWritten + " lines");
            else
                GUILayout.Label(recording ? "Starting…" : "Not recording");
            if (!string.IsNullOrEmpty(DiagnosticLog.LastError))
                GUILayout.Label("Error: " + DiagnosticLog.LastError);

            GUILayout.Space(6);
            float interval = Plugin.DiagnosticSnapshotIntervalSeconds.Value;
            GUILayout.Label("Snapshot every " + interval.ToString("0.##") + " s");
            float newInterval = Mathf.Round(GUILayout.HorizontalSlider(interval, 0.25f, 10f) * 4f) / 4f;
            if (!Mathf.Approximately(newInterval, interval))
                Plugin.DiagnosticSnapshotIntervalSeconds.Value = Mathf.Max(0.25f, newInterval);

            int sizeMb = Plugin.DiagnosticMaxFileSizeMb.Value;
            int files = Plugin.DiagnosticMaxFiles.Value;
            GUILayout.Label("Max " + sizeMb + " MB per file × " + files + " files");
            int newSize = Mathf.RoundToInt(GUILayout.HorizontalSlider(sizeMb, 1f, 50f));
            if (newSize != sizeMb)
                Plugin.DiagnosticMaxFileSizeMb.Value = newSize;
            int newFiles = Mathf.RoundToInt(GUILayout.HorizontalSlider(files, 1f, 9f));
            if (newFiles != files)
                Plugin.DiagnosticMaxFiles.Value = newFiles;

            bool skip = Plugin.DiagnosticSkipUnchangedSnapshots.Value;
            bool newSkip = GUILayout.Toggle(skip, " Skip snapshots when nothing changes");
            if (newSkip != skip)
                Plugin.DiagnosticSkipUnchangedSnapshots.Value = newSkip;

            GUILayout.Space(8);
            GUILayout.Label("Mark this moment (optional note):");
            GUILayout.BeginHorizontal();
            GUI.SetNextControlName(TextInputHotkeySuppressor.ControlName(MarkNoteControl));
            _markNote = GUILayout.TextField(_markNote ?? "", 120);
            GUI.enabled = DiagnosticLog.IsRecording;
            if (GUILayout.Button("Mark", GUILayout.Width(60f)))
            {
                DiagnosticRecorder.Mark(_markNote);
                _lastMessage = "Marked at " + FormatGameTime();
                _markNote = "";
                GUI.FocusControl(null);
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            GUILayout.Space(8);
            GUILayout.BeginHorizontal();
            string path = DiagnosticLog.LogPath;
            GUI.enabled = !string.IsNullOrEmpty(path);
            if (GUILayout.Button("Copy log path"))
            {
                GUIUtility.systemCopyBuffer = path;
                _lastMessage = "Copied " + path;
            }
            if (GUILayout.Button("Open folder"))
                Application.OpenURL("file:///" + Path.GetDirectoryName(path).Replace('\\', '/'));
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(_lastMessage))
                GUILayout.Label(_lastMessage);

            _resizer.HandleInWindow(ref windowRect);
            GUI.DragWindow();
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
