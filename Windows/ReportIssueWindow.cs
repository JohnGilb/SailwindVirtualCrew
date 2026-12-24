using System.Collections.Generic;
using System.IO;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Report Issue: packages what a bug report needs (the recent crew log and vessel record, the blueprints of the
    /// boats sailed, Player.log, the BepInEx log, the mod's settings and saves) into one zip the player can attach.
    /// The problem can be from this session or from one of the last few (<see cref="SessionArchive"/>), so a player
    /// who hears about the button after the fact can still send what was recorded. Opened from the launcher.
    /// </summary>
    public sealed class ReportIssueWindow : KitWindow
    {
        public override string WindowKey => "ReportIssueWindow";
        protected override string Title => "Report Issue";
        protected override Rect DefaultRect => new Rect(880, 200, 340, 470);

        private const int NoteMaxLength = 200;
        private const int SessionsShown = 3;

        private static string _lastPath;
        private static string _lastMessage = "";

        private KitField _note;
        private KitButton _write, _openFolder, _copyPath, _thisSession, _earlierSession;
        private readonly List<KitButton> _sessionButtons = new List<KitButton>();
        private KitLabel _buffers, _message, _noSessions;

        private bool _earlier;
        private List<SessionArchive.Info> _sessions = new List<SessionArchive.Info>();
        private string _chosen;

        protected override void Build(KitPanel body)
        {
            body.Space(4);
            body.Label("Saves a zip with the crew's recent log and ship record, the game's logs, your Virtual Crew "
                       + "settings, this save and your boats' layout (decks, controls and rigging, not their look). "
                       + "Attach it to your bug report.", KitTextStyle.Small);

            body.Space(6);
            body.Label("When did it happen?");
            var when = body.Row();
            _thisSession = when.Button("This session", () => { _earlier = false; });
            _earlierSession = when.Button("An earlier session", () =>
            {
                _earlier = true;
                LoadSessions();
            });
            for (int i = 0; i < SessionsShown; i++)
            {
                int index = i;
                var button = body.Button("", () => _chosen = index < _sessions.Count ? _sessions[index].Path : null);
                _sessionButtons.Add(button);
            }
            _noSessions = body.Label("No earlier sessions are saved yet. They are kept when you quit the game "
                                     + "(and when it saves, in case it crashes).", KitTextStyle.Small);

            body.Space(6);
            body.Label("What went wrong? (optional)");
            _note = Field(body, "");
            _note.Input.characterLimit = NoteMaxLength;

            body.Space(4);
            _write = body.Button("Write report", () =>
            {
                WriteReport(_note.Input.text, _earlier ? _chosen : null);
                _note.Input.text = "";
                _note.Input.DeactivateInputField();
            });

            var row = body.Row();
            _openFolder = row.Button("Open folder", OpenFolder);
            _copyPath = row.Button("Copy path", () =>
            {
                GUIUtility.systemCopyBuffer = _lastPath;
                _lastMessage = "Copied " + _lastPath;
            });

            body.Space(4);
            _message = body.Label("");
            _buffers = body.Label("", KitTextStyle.Small);
        }

        private void LoadSessions()
        {
            _sessions = SessionArchive.Earlier(SessionsShown);
            if (_chosen == null || !_sessions.Exists(s => s.Path == _chosen))
                _chosen = _sessions.Count > 0 ? _sessions[0].Path : null;
        }

        protected override void Refresh()
        {
            bool busy = CrewReport.Busy;
            _thisSession.Selected = !_earlier;
            _earlierSession.Selected = _earlier;
            for (int i = 0; i < _sessionButtons.Count; i++)
            {
                var button = _sessionButtons[i];
                button.Visible = _earlier && i < _sessions.Count;
                if (!button.Visible)
                    continue;
                var s = _sessions[i];
                button.Set(s.Label + (s.Vessels.Count > 0 ? "\n" + string.Join(", ", s.Vessels.ToArray()) : ""));
                button.Selected = s.Path == _chosen;
            }
            _noSessions.Visible = _earlier && _sessions.Count == 0;

            _write.Interactable = !busy && (!_earlier || _chosen != null);
            _write.Set(busy ? "Writing report…" : "Write report");
            _copyPath.Interactable = _lastPath != null;

            _message.Visible = !string.IsNullOrEmpty(_lastMessage);
            if (_message.Visible)
                _message.Set(_lastMessage);

            _buffers.Set("Kept this session: log " + ReportBuffers.Log.Size / 1024 + " KB, ship record " + ReportBuffers.Vessel.Size / 1024
                         + " KB, ship motion " + ReportBuffers.Ship.Size / 1024 + " KB, sleep " + ReportBuffers.Sleep.Size / 1024 + " KB, other ships " + RemoteLog.Size / 1024 + " KB, " + ReportBuffers.Blueprints.Count + " boat layouts (sizes under [Report] in the config).");
        }

        /// <summary>Writes a report in the background and tells the player where it went. Also the report hotkey.</summary>
        internal static void WriteReport(string note, string earlierSession = null)
        {
            note = string.IsNullOrEmpty(note) ? null : note.Trim();
            bool started = CrewReport.BeginWrite(note, earlierSession, path =>
            {
                if (path != null)
                {
                    _lastPath = path;
                    _lastMessage = "Saved " + Path.GetFileName(path);
                    NotificationUi.instance?.ShowNotification("Crew report saved: " + Path.GetFileName(path));
                }
                else
                {
                    _lastMessage = "The report could not be written (see LogOutput.log).";
                    NotificationUi.instance?.ShowNotification("Crew report failed (see log)");
                }
            });
            if (started)
                _lastMessage = "Writing report…";
        }

        private static void OpenFolder()
        {
            string folder = CrewReport.Folder;
            Directory.CreateDirectory(folder);
            Application.OpenURL("file:///" + folder.Replace('\\', '/'));
        }
    }
}
