using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// Crew work for other mods. A mod's task is a <see cref="CrewTask"/> subclass, exactly as built-in tasks are.
    /// Tasks are not saved: they vanish on load, and issuers re-issue them.
    /// </summary>
    public interface ICrewTasks
    {
        /// <summary>
        /// Puts the task on the board, issued by your mod (<paramref name="modId"/>: your BepInEx GUID, shown in the
        /// trace and the crew report). Returns the task. Throws if it was already submitted.
        /// </summary>
        T Submit<T>(T task, string modId) where T : CrewTask;

        /// <summary>Cancels a task you submitted: at once if nobody has it yet, otherwise through its OnCancel.</summary>
        void Cancel(CrewTask task, string reason = null);

        /// <summary>Every task still on the board, built-in and mods' alike, as read-only snapshots.</summary>
        /// <remarks>Cost: moderate. A new list and a snapshot per task (often dozens) each call. Not every frame: once a
        /// second at most, or follow the task events instead.</remarks>
        IReadOnlyList<CrewTaskInfo> Snapshot();

        /// <summary>
        /// Calls <paramref name="callback"/> once, when the task finishes, with its result. A task that has already
        /// finished calls it at once.
        /// </summary>
        void OnFinished(CrewTask task, Action<CrewTask, CrewTaskResult> callback);
    }

    /// <summary>One task on the board, as it was when the snapshot was taken.</summary>
    public sealed class CrewTaskInfo
    {
        public long Id { get; }
        public string Label { get; }
        public int Priority { get; }
        public CrewTaskStatus Status { get; }
        /// <summary>Who issued it: "Player", "Mod:com.example.mod", "Crew:Quartermaster", ...</summary>
        public string Issuer { get; }
        /// <summary>The ids of the crew on it; empty while it waits.</summary>
        public IReadOnlyList<string> CrewIds { get; }
        public string StatusText { get; }
        public double? Progress { get; }

        public CrewTaskInfo(long id, string label, int priority, CrewTaskStatus status, string issuer,
            IReadOnlyList<string> crewIds, string statusText, double? progress)
        {
            Id = id;
            Label = label;
            Priority = priority;
            Status = status;
            Issuer = issuer;
            CrewIds = crewIds ?? Array.Empty<string>();
            StatusText = statusText;
            Progress = progress;
        }

        public override string ToString() => "#" + Id + " " + Label + " [" + Status + "]";
    }

    internal sealed class CrewTasksApi : ICrewTasks, IDisposable
    {
        private readonly TaskBoard _board;
        private readonly Dictionary<CrewTask, List<Action<CrewTask, CrewTaskResult>>> _waiting =
            new Dictionary<CrewTask, List<Action<CrewTask, CrewTaskResult>>>();
        private readonly IDisposable _subscription;

        internal CrewTasksApi(CrewCore core)
        {
            _board = core.Tasks;
            _subscription = core.Events.Subscribe<TaskFinished>(OnTaskFinished);
        }

        public T Submit<T>(T task, string modId) where T : CrewTask
        {
            if (task == null) throw new ArgumentNullException(nameof(task));
            if (string.IsNullOrEmpty(modId)) throw new ArgumentException("give your mod's id", nameof(modId));
            return _board.Submit(task, CommandSource.Mod(modId));
        }

        public void Cancel(CrewTask task, string reason = null)
        {
            if (task == null) throw new ArgumentNullException(nameof(task));
            _board.Cancel(task, reason);
        }

        public IReadOnlyList<CrewTaskInfo> Snapshot() =>
            _board.Tasks
                .Where(t => t.Status != CrewTaskStatus.Finished)
                .Select(t => new CrewTaskInfo(t.Id, t.Label, t.Priority, t.Status, t.Issuer.ToString(),
                    t.Assigned.Select(m => m.Id).ToArray(), SafeStatusText(t), SafeProgress(t)))
                .ToList();

        public void OnFinished(CrewTask task, Action<CrewTask, CrewTaskResult> callback)
        {
            if (task == null) throw new ArgumentNullException(nameof(task));
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            if (task.Status == CrewTaskStatus.Finished)
            {
                Call(callback, task, task.Result ?? CrewTaskResult.Completed);
                return;
            }
            if (!_waiting.TryGetValue(task, out var list))
                _waiting[task] = list = new List<Action<CrewTask, CrewTaskResult>>();
            list.Add(callback);
        }

        public void Dispose()
        {
            _subscription.Dispose();
            _waiting.Clear();
        }

        // TaskFinished carries the id; the board raises it from Finish, so the task's result is already set.
        private void OnTaskFinished(TaskFinished e)
        {
            if (_waiting.Count == 0)
                return;
            CrewTask task = null;
            foreach (var t in _waiting.Keys)
                if (t.Id == e.TaskId && t.Status == CrewTaskStatus.Finished)
                {
                    task = t;
                    break;
                }
            if (task == null)
                return;
            var callbacks = _waiting[task];
            _waiting.Remove(task);
            var result = task.Result ?? CrewTaskResult.Completed;
            foreach (var callback in callbacks)
                Call(callback, task, result);
        }

        private static void Call(Action<CrewTask, CrewTaskResult> callback, CrewTask task, CrewTaskResult result)
        {
            try
            {
                callback(task, result);
            }
            catch (Exception ex)
            {
                VirtualCrewApi.ReportFailure(callback.Method.DeclaringType?.Assembly.GetName().Name, ex);
            }
        }

        // A mod's task may throw from its own properties: the snapshot shows nothing rather than failing.
        private static string SafeStatusText(CrewTask t)
        {
            try { return t.StatusText; } catch { return null; }
        }

        private static double? SafeProgress(CrewTask t)
        {
            try { return t.Progress; } catch { return null; }
        }
    }
}
