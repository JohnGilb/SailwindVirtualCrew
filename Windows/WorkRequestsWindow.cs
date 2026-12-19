using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    public class WorkRequestsWindow : KitWindow
    {
        public override string WindowKey => "WorkRequestsWindow";
        protected override string Title => "Work Requests";
        protected override Rect DefaultRect => new Rect(20, 580, 560, 560);
        // Progress bars move while crew work.
        protected override float RefreshSeconds => 0.2f;

        private const float CancelWidth = 28f;
        private const float SleepWidth = 104f;

        private sealed class TaskRow
        {
            internal CrewTask Task;
            internal KitLabel Label;
            internal KitBar Bar;
            internal bool Sleep;
            internal int BarColor = -1;
        }

        private readonly List<TaskRow> _rows = new List<TaskRow>();
        private PilotTask _pilotTask;
        private LookoutTask _lookoutTask;
        private KitLabel _pilotLabel, _lookoutLabel;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        // The rows shown: which unfinished tasks are on the board (and whether the board is empty at all).
        protected override int StructureVersion
        {
            get
            {
                var board = Manager.Tasks;
                if (board == null)
                    return 0;
                var tasks = board.Tasks;
                int h = tasks.Count == 0 ? 1 : 2;
                for (int i = 0; i < tasks.Count; i++)
                {
                    var t = tasks[i];
                    if (t.Status == CrewTaskStatus.Finished)
                        continue;
                    h = unchecked(h * 31 + (int)t.Id);
                }
                return h;
            }
        }

        protected override void Build(KitPanel body)
        {
            _rows.Clear();
            _pilotLabel = _lookoutLabel = null;

            var manager = Manager;
            var boardTasks = manager.Tasks != null ? manager.Tasks.Tasks : (IReadOnlyList<CrewTask>)System.Array.Empty<CrewTask>();
            _pilotTask = manager.ActivePilotTask;
            _lookoutTask = manager.ActiveLookoutTask;

            body.Label("Tasks");

            if (boardTasks.Count == 0 && _pilotTask == null && _lookoutTask == null)
            {
                body.Label("No tasks queued.");
                return;
            }

            // One generic row per board task, whatever its family or the mod that issued it (architecture step 4).
            foreach (var task in boardTasks)
            {
                // The posts get their own rows below, with the stand-down orders.
                if (task.Status == CrewTaskStatus.Finished || task is SleepTask || task is PilotTask || task is LookoutTask)
                    continue;
                AddTaskRow(body, task, sleep: false);
            }

            if (_pilotTask != null)
            {
                var row = FixedRow(body.Row());
                _pilotLabel = row.Label("");
                _pilotLabel.Size(flexibleWidth: 1f);
                var pilot = _pilotTask.AssignedCrewman;
                row.Button("Send to Sleep", () => CrewCommands.SendPostToSleep(CommandSource.Player("Work Requests"), pilot), SleepWidth).Short("Sleep");
                row.Button("X", () => CrewCommands.StandDownPilot(CommandSource.Player("Work Requests")), CancelWidth);
            }

            if (_lookoutTask != null)
            {
                var row = FixedRow(body.Row());
                _lookoutLabel = row.Label("");
                _lookoutLabel.Size(flexibleWidth: 1f);
                var lookout = _lookoutTask.AssignedCrewman;
                row.Button("Send to Sleep", () => CrewCommands.SendPostToSleep(CommandSource.Player("Work Requests"), lookout), SleepWidth).Short("Sleep");
                row.Button("X", () => CrewCommands.StandDownLookout(CommandSource.Player("Work Requests")), CancelWidth);
            }

            // Sleeping crew are listed last so active work stays at the top.
            foreach (var task in boardTasks)
            {
                if (!(task is SleepTask) || task.Status == CrewTaskStatus.Finished)
                    continue;
                AddTaskRow(body, task, sleep: true);
            }
        }

        private void AddTaskRow(KitPanel body, CrewTask task, bool sleep)
        {
            var row = FixedRow(body.Row());
            var label = row.Label("");
            label.Size(flexibleWidth: 1f);
            row.Button("X", () => CrewCommands.CancelTask(CommandSource.Player("Work Requests"), task), CancelWidth);
            var bar = body.Bar(14f);
            bar.Visible = false;
            _rows.Add(new TaskRow { Task = task, Label = label, Bar = bar, Sleep = sleep });
        }

        // Narrow, the crew tags drop their roles so a line keeps to one row more often.
        private const float CompactWidth = 380f;

        protected override void Refresh()
        {
            bool compact = BodyWidth < CompactWidth;
            foreach (var row in _rows)
            {
                var task = row.Task;
                row.Label.Set(BoardTaskLine(task, compact));
                var progress = task.Progress;
                row.Bar.Visible = progress.HasValue;
                if (!progress.HasValue)
                    continue;
                row.Bar.Value = (float)progress.Value;
                // Walking there shows the blue countdown, working the green fill, as the old rows did.
                int color = !row.Sleep && task.Status == CrewTaskStatus.Positioning ? 1 : 0;
                if (color != row.BarColor)
                {
                    row.BarColor = color;
                    row.Bar.Color = color == 1 ? Color.blue : Color.green;
                }
            }

            if (_pilotLabel != null)
                _pilotLabel.Set($"[{CrewTag(_pilotTask.AssignedCrewman, compact)}] On Pilot Duty");
            if (_lookoutLabel != null)
                _lookoutLabel.Set($"[{CrewTag(_lookoutTask.AssignedCrewman, compact)}] On Watch");
        }

        // "Homer (Pilot)": the name with the role, so the board shows at a glance who is doing what. Dockhands have no role: name only.
        private static string CrewTag(ICrewMember member, bool compact)
        {
            if (member == null)
                return "?";
            var crewman = member as Crewman;
            return crewman != null && !compact && !Dockhands.Is(crewman) ? $"{crewman.Name} ({crewman.RoleInfo.DisplayName})" : member.Name;
        }

        // A row whose fixed-width cells keep their widths instead of sharing out the spare room.
        private static KitPanel FixedRow(KitPanel row)
        {
            row.Go.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
            return row;
        }

        private static string BoardTaskLine(CrewTask task, bool compact)
        {
            string who = task.Assigned.Count > 0 ? string.Join(", ", System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(task.Assigned, m => CrewTag(m, compact))))
                : task.CrewNeeded > 1 ? "Need " + task.CrewNeeded + " crew" : "Waiting";
            string state = task.Cancelling ? "stopping"
                : task.StatusText ?? (task.Status == CrewTaskStatus.Positioning ? "moving" : null);
            return "[" + who + "] " + (state != null ? "(" + state + ") " : "") + task.Label;
        }
    }
}
