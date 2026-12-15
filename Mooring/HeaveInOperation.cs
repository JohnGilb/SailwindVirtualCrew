using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>One moored line during a heave.</summary>
    internal sealed class HeaveLine
    {
        internal PickupableBoatMooringRope Rope;
        internal HeaveLineRole Role;
        /// <summary>Hauled in by a hand: toward the dock, or warping her along it.</summary>
        internal bool Hauled => MooringHeaveRules.IsHauled(Role);
        /// <summary>Which end of the hull the line works (0 or 1, split along the dock).</summary>
        internal int Half;
        /// <summary>Cosine of the line's pull along the dock (for surge control).</summary>
        internal float AlongDock;
        /// <summary>A deckhand is at the line, hauling.</summary>
        internal bool Manned;
        internal float HaulRate = MooringHeaveRules.HaulRate(3);
        internal bool Done;
        internal string DoneReason;
        /// <summary>What the line's hand is doing, for the task list.</summary>
        internal string Activity;
        /// <summary>The board task putting a hand on the line (haul lines only).</summary>
        internal HeaveInTask Task;
        /// <summary>Seconds the hand has held this line at full strain without it coming in.</summary>
        internal float StrainSeconds;
        /// <summary>The hand should leave this line for one nobody is on (the task ends without finishing the line).</summary>
        internal bool SwapRequested;
        /// <summary>No hand is called back to the line before this time (Time.time).</summary>
        internal float RestUntil;
        /// <summary>A held or eased line whose hand was stood down: it is still worked, but no hand is called to it.</summary>
        internal bool Unattended;

        internal void Finish(string reason)
        {
            if (Done)
                return;
            Done = true;
            DoneReason = reason;
            Manned = false;
        }
    }

    /// <summary>
    /// Heave In: the deckhands shorten the moored lines until the hull lies close alongside the dock. Each line is
    /// sorted by its lead: lines leading toward the dock are hauled (one deckhand each, a <see cref="HeaveInTask"/>),
    /// springs leading along it are held (paid out if they strain), and lines leading away (crossed to the far side)
    /// are eased. Deckhands left over once every hauled line has its hand stand by the held and eased lines (a
    /// lower-priority task each, given up whenever a hauled line needs the hand); those lines are worked whether or
    /// not anyone is at them. Each end of the hull stops at its own gap, so a bow line can't swing the stern in to nothing; lines
    /// pulling her along the dock wait if she surges; nothing is hauled shorter than the height it spans; and the crew
    /// stop on any contact, or when she stops coming. Afterwards the lines are tended (<see cref="MooringLineTender"/>)
    /// against tide and swell. Driven every frame by <see cref="VirtualCrewManager.TrimTick"/>.
    /// </summary>
    internal sealed class HeaveInOperation
    {
        private const string Phase = "HeaveIn";
        private const float MeasureInterval = 0.2f;
        private const float TimeoutSeconds = 360f;
        private const float ContactEase = 0.2f;
        private const float ReportInterval = 2f;

        internal static HeaveInOperation Current { get; private set; }

        internal IReadOnlyList<HeaveLine> Lines => _lines;
        internal float TargetGap { get; }
        internal string Outcome { get; private set; }
        /// <summary>She was stopped by the bottom before she was alongside.</summary>
        internal bool TouchedBottom { get; private set; }

        private readonly HeaveInSurvey _survey;
        private readonly List<HeaveLine> _lines = new List<HeaveLine>();
        private readonly float?[] _gap = new float?[2];

        // Measurements in a row that found a half within the target: one stray reading doesn't end the heave.
        private const int AlongsideReadings = 3;
        private readonly int[] _alongsideReadings = new int[2];
        private readonly float?[] _startGap = new float?[2];
        private readonly string[] _obstacle = new string[2];
        private readonly HeaveProgress _progress = new HeaveProgress();
        // The hauled lines' runs coming in count as progress too: she may surge toward the cleats along the dock
        // before she comes in across it.
        private readonly HeaveProgress _linesProgress = new HeaveProgress();
        private readonly Vector3 _startPosition;
        // Where her surge along the dock is counted from: the start, or where warping her along ended.
        private Vector3 _driftOrigin;
        private readonly float _startTime;
        private HeaveInContactProbe _probe;
        private float _nextMeasure;
        private float _haulingSeconds;
        private float _nextReport;
        private bool _finished;

        private HeaveInOperation(HeaveInSurvey survey, float targetGap)
        {
            _survey = survey;
            TargetGap = targetGap;
            _startPosition = survey.WorldBoat.position;
            _driftOrigin = _startPosition;
            _startTime = Time.time;
        }

        /// <summary>
        /// Starts a heave on the current vessel: surveys it, sorts the lines and puts a task on the board for each line
        /// (hauling those leading toward the dock, standing by the rest). False (with the reason) when there is nothing to heave on.
        /// </summary>
        internal static bool TryStart(out HeaveInOperation operation, out string why)
        {
            operation = null;
            if (Current != null && !Current._finished)
            {
                why = "the lines are already being hove in";
                return false;
            }
            if (!HeaveInSurvey.TryCreate(out var survey, out why))
                return false;

            float target = Plugin.HeaveInGap != null ? Mathf.Max(0.1f, Plugin.HeaveInGap.Value) : MooringHeaveRules.DefaultTargetGap;
            var op = new HeaveInOperation(survey, target);
            Vector3 toward = survey.TowardDockWorld, along = survey.AlongDockWorld;
            foreach (var rope in survey.MooringRopes.ropes.Where(r => r && r.IsMoored()))
            {
                Vector3 lead = HeaveInSurvey.Lead(rope);
                op._lines.Add(new HeaveLine
                {
                    Rope = rope,
                    Role = MooringHeaveRules.Classify(Vector3.Dot(lead, toward)),
                    Half = survey.HalfOf(survey.WorldBoat.InverseTransformPoint(HeaveInSurvey.FairleadWorld(rope))),
                    AlongDock = Vector3.Dot(lead, along),
                });
            }

            op.Measure();
            foreach (var line in op._lines.Where(l => l.Role == HeaveLineRole.Haul))
                if (op._gap[line.Half] is float g && g <= target)
                    line.Finish("already alongside");

            // Off the dock with nothing leading in (she has surged along the dock past her cleats, the lines running
            // out ahead or astern): warp her back along the dock by the lines leading that way. Their leads swing in
            // toward the dock as she comes, and they are hauled from there.
            bool offTheDock = op._gap.Any(g => g == null || g > target);
            if (offTheDock && !op._lines.Any(l => l.Role == HeaveLineRole.Haul))
            {
                var held = op._lines.Where(l => l.Role == HeaveLineRole.Hold).ToList();
                int direction = MooringHeaveRules.WarpDirection(held.Select(l => (l.AlongDock, HeaveInSurvey.Run(l.Rope))).ToList());
                foreach (var line in held)
                    if (MooringHeaveRules.Warps(line.AlongDock, direction))
                        line.Role = HeaveLineRole.Warp;
            }

            if (op._lines.All(l => !l.Hauled || l.Done))
            {
                // Nothing to bring in: if she is alongside, at least take the slack out of the lines so she lies still.
                if (!offTheDock || op._lines.Any(l => l.Role == HeaveLineRole.Haul))
                {
                    int snugged = Snug(op._lines.Where(l => l.Role != HeaveLineRole.Ease).Select(l => l.Rope));
                    if (snugged > 0)
                    {
                        CrewDebugLog.Debug(Phase, "Heave in: already alongside; took the slack out of " + snugged + " line(s)");
                        return true;
                    }
                    why = "she's already alongside and her lines are snug";
                    return false;
                }
                why = "her lines lead away from the dock, or along it both ways; there's nothing to haul her in by";
                return false;
            }

            for (int h = 0; h < 2; h++)
                op._startGap[h] = op._gap[h];
            op._probe = survey.Body ? survey.Body.gameObject.AddComponent<HeaveInContactProbe>() : null;
            if (op._probe)
                op._probe.Body = survey.Body;

            // The tender lets go of these lines while they are worked; it takes them back at the end.
            foreach (var line in op._lines)
                MooringLineTender.Release(line.Rope);

            Current = op;
            operation = op;
            op.PostTasks();
            CrewDebugLog.Debug(Phase, "Heave in: dock " + (survey.EndOn ? "end-on" : "alongside")
                + ", gaps " + Describe(op._gap[0]) + "/" + Describe(op._gap[1]) + " (" + op._obstacle[0] + "/" + op._obstacle[1] + ")"
                + ", target " + target.ToString("0.00") + " m; lines "
                + string.Join(", ", op._lines.Select(l => l.Rope.name + "=" + l.Role + "@" + l.Half
                    + " L=" + HeaveInSurvey.Length(l.Rope).ToString("0.00") + " run=" + HeaveInSurvey.Run(l.Rope).ToString("0.00"))));
            return true;
        }

        /// <summary>
        /// Takes the loose slack out of moored lines (not one in the Captain's hands) and tends them from there, so she
        /// lies still instead of ranging about on long lines. Returns how many were shortened.
        /// </summary>
        private static int Snug(IEnumerable<PickupableBoatMooringRope> ropes)
        {
            int snugged = 0;
            foreach (var rope in ropes)
            {
                if (!rope || !rope.IsMoored() || HeaveInSurvey.InPlayersHands(rope))
                    continue;
                float length = HeaveInSurvey.Length(rope);
                float snug = MooringHeaveRules.SnugLength(length, HeaveInSurvey.Run(rope), MooringHeaveRules.MinLength(HeaveInSurvey.Height(rope)));
                if (snug < length - 0.001f)
                {
                    HeaveInSurvey.SetLength(rope, snug);
                    snugged++;
                }
                MooringLineTender.Tend(rope);
            }
            return snugged;
        }

        /// <summary>The gap at one end of the hull, or null when the dock can't be seen from it.</summary>
        internal float? Gap(int half) => _gap[half];

        /// <summary>How far one end of the hull has come in, 0..1.</summary>
        internal float ProgressOf(int half)
        {
            if (!(_startGap[half] is float start) || !(_gap[half] is float now) || start <= TargetGap)
                return 0f;
            return Mathf.Clamp01((start - now) / (start - TargetGap));
        }

        internal static void Frame(float dt)
        {
            var op = Current;
            if (op == null)
                return;
            if (op._finished)
            {
                Current = null;
                return;
            }
            op.Update(dt);
        }

        private void Update(float dt)
        {
            if (!_survey.WorldBoat || !_survey.Body)
            {
                End("the vessel is gone");
                return;
            }

            if (Time.time >= _nextMeasure)
            {
                _nextMeasure = Time.time + MeasureInterval;
                Measure();
                PostTasks();
            }

            // Lines dropped by the player or cast off are out of it.
            foreach (var line in _lines)
            {
                if (line.Done)
                    continue;
                if (!line.Rope || !line.Rope.IsMoored())
                    line.Finish("cast off");
                else if (HeaveInSurvey.InPlayersHands(line.Rope))
                    line.Finish("the Captain took the line");
            }

            if (_probe && _probe.ContactSince(_startTime, out string contact, out bool ground))
            {
                foreach (var line in _lines.Where(l => l.Hauled && !l.Done))
                {
                    TouchedBottom |= ground;
                    HeaveInSurvey.SetLength(line.Rope, HeaveInSurvey.Length(line.Rope) + ContactEase);
                    line.Finish(ground ? "she touched bottom" : "she's touching " + contact);
                }
            }

            bool frozen = _survey.Body.isKinematic;
            bool anyHauling = false;
            foreach (var line in _lines)
            {
                if (line.Done || !line.Rope)
                    continue;
                float length = HeaveInSurvey.Length(line.Rope);
                float run = HeaveInSurvey.Run(line.Rope);
                switch (line.Role)
                {
                    case HeaveLineRole.Haul:
                    case HeaveLineRole.Warp:
                        bool warping = line.Role == HeaveLineRole.Warp;
                        if (warping)
                        {
                            // Warped back far enough that the line now leads in toward the dock: haul her in by it. Her
                            // surge is counted from here, since warping her along was the point.
                            Vector3 lead = HeaveInSurvey.Lead(line.Rope);
                            if (MooringHeaveRules.Classify(Vector3.Dot(lead, _survey.TowardDockWorld)) == HeaveLineRole.Haul)
                            {
                                line.Role = HeaveLineRole.Haul;
                                line.AlongDock = Vector3.Dot(lead, _survey.AlongDockWorld);
                                _driftOrigin = _survey.WorldBoat.position;
                                warping = false;
                                CrewDebugLog.Debug(Phase, line.Rope.name + " now leads in toward the dock; hauling her in by it");
                            }
                        }
                        if (_alongsideReadings[line.Half] >= AlongsideReadings)
                        {
                            line.Finish("alongside");
                            break;
                        }
                        if (!line.Manned)
                        {
                            line.Activity = null;
                            break;
                        }
                        if (frozen)
                        {
                            line.Activity = "waiting for her to float free";
                            break;
                        }
                        float min = MooringHeaveRules.MinLength(HeaveInSurvey.Height(line.Rope));
                        if (length <= min + 0.01f)
                        {
                            line.Finish("the line is up and down");
                            break;
                        }
                        float drift = Vector3.Dot(_survey.WorldBoat.position - _driftOrigin, _survey.AlongDockWorld);
                        bool paused = !warping && MooringHeaveRules.PausedForDrift(drift, line.AlongDock, HeldBack(line));
                        float next = MooringHeaveRules.NextHaulLength(length, run, min, line.HaulRate, dt, paused);
                        HeaveInSurvey.SetLength(line.Rope, next);
                        bool strained = run > length * MooringHeaveRules.HaulStretchMax;
                        line.Activity = run < length - MooringHeaveRules.SlackThreshold ? "taking up slack"
                            : paused ? "holding while she surges"
                            : strained ? "holding the strain"
                            : warping ? "warping her along the dock"
                            : "hauling";
                        anyHauling = true;
                        line.StrainSeconds = strained ? line.StrainSeconds + dt : 0f;
                        // One hand for more lines than hands: while this one is held at full strain, work another
                        // (the hull swings in at one end, then the other).
                        if (line.StrainSeconds >= MooringHeaveRules.SwapAfterStrainSeconds && WaitingForAHand(line))
                        {
                            line.SwapRequested = true;
                            line.RestUntil = Time.time + MooringHeaveRules.SwapRestSeconds;
                            line.Manned = false;
                            line.StrainSeconds = 0f;
                            line.Activity = "handing off";
                        }
                        break;
                    case HeaveLineRole.Hold:
                        float held = MooringHeaveRules.HoldLength(length, run);
                        HeaveInSurvey.SetLength(line.Rope, held);
                        line.Activity = !line.Manned ? null : held > length + 0.001f ? "paying out the spring" : "holding the spring";
                        break;
                    case HeaveLineRole.Ease:
                        float eased = MooringHeaveRules.EaseLength(length, run);
                        HeaveInSurvey.SetLength(line.Rope, eased);
                        line.Activity = !line.Manned ? null : eased > length + 0.001f ? "easing the line" : "minding the slack";
                        break;
                }
            }

            if (anyHauling)
            {
                _haulingSeconds += dt;
                float? worst = null;
                foreach (var line in _lines.Where(l => l.Hauled && !l.Done && l.Manned))
                {
                    float? g = _gap[line.Half];
                    if (g != null && (worst == null || g > worst))
                        worst = g;
                }
                // With no gap in sight, progress is the lines themselves coming in.
                float measure = worst ?? _lines.Where(l => l.Hauled && !l.Done).Sum(l => HeaveInSurvey.Run(l.Rope));
                float runs = _lines.Where(l => l.Hauled && !l.Done && l.Rope).Sum(l => HeaveInSurvey.Run(l.Rope));
                bool gapStalled = _progress.Record(_haulingSeconds, measure);
                if (_linesProgress.Record(_haulingSeconds, runs) && gapStalled)
                {
                    bool strained = _lines.Any(l => l.Hauled && !l.Done && l.Rope
                        && HeaveInSurvey.Run(l.Rope) > HeaveInSurvey.Length(l.Rope) * MooringHeaveRules.HaulStretchMax);
                    string reason = strained ? "the lines are bar taut and she won't come" : "she won't come any closer";
                    foreach (var line in _lines.Where(l => l.Hauled))
                        line.Finish(reason);
                }
            }
            else
            {
                _progress.Pause(_haulingSeconds);
                _linesProgress.Pause(_haulingSeconds);
            }

            if (Time.time >= _nextReport)
            {
                _nextReport = Time.time + ReportInterval;
                Report();
            }

            if (Time.time - _startTime > TimeoutSeconds)
                foreach (var line in _lines.Where(l => l.Hauled))
                    line.Finish("it took too long");

            if (_lines.All(l => !l.Hauled || l.Done))
                End(null);
        }

        // A task for every line still being worked that has none: at the start, and again for a line whose hand was
        // taken off it for something more urgent (a withdrawn order ends a hauled line, and leaves a held or eased one
        // to be worked without a hand).
        private void PostTasks()
        {
            var board = VirtualCrewManager.Instance?.Tasks;
            if (board == null)
                return;
            foreach (var line in _lines)
            {
                if (line.Done || line.Unattended || !line.Rope)
                    continue;
                if (line.Task != null && line.Task.Status != CrewTaskStatus.Finished)
                    continue;
                if (Time.time < line.RestUntil && _lines.Any(o => o != line && o.Hauled && o.Manned))
                    continue;
                line.Manned = false;
                line.SwapRequested = false;
                line.Task = board.Submit(new HeaveInTask(this, line));
            }
        }

        // Another line still to haul has its task waiting on the board with nobody on it.
        // Whether another line still being hauled leads the other way along the dock, and so could bring her back
        // from a surge this line is pulling her into.
        private bool HeldBack(HeaveLine line)
        {
            return _lines.Any(o => o != line && o.Role == HeaveLineRole.Haul && !o.Done
                && Mathf.Abs(o.AlongDock) >= MooringHeaveRules.DriftLeadMin
                && Mathf.Sign(o.AlongDock) != Mathf.Sign(line.AlongDock));
        }

        private bool WaitingForAHand(HeaveLine except)
        {
            return _lines.Any(o => o != except && o.Hauled && !o.Done && !o.Manned
                && o.Task != null && o.Task.Status == CrewTaskStatus.Open);
        }

        // Every couple of seconds while hauling: the gaps, each worked line and how fast she is coming in.
        private void Report()
        {
            float closing = Vector3.Dot(_survey.Body.velocity, _survey.TowardDockWorld);
            CrewDebugLog.Debug(Phase, "Heaving: gaps " + Describe(_gap[0]) + "/" + Describe(_gap[1])
                + " (" + _obstacle[0] + "/" + _obstacle[1] + ")"
                + ", closing " + closing.ToString("0.00") + " m/s" + (_survey.Body.isKinematic ? " (kinematic)" : "") + "; "
                + string.Join(", ", _lines.Where(l => !l.Done && l.Rope).Select(l => l.Rope.name + " " + l.Role
                    + (l.Manned ? " manned" : "") + " L=" + HeaveInSurvey.Length(l.Rope).ToString("0.00")
                    + " run=" + HeaveInSurvey.Run(l.Rope).ToString("0.00")
                    + (l.Activity != null ? " " + l.Activity : "")).ToArray()));
        }

        // The gap at each end; where no ray reaches the dock, the nearest cleat stands in for it.
        private void Measure()
        {
            for (int half = 0; half < 2; half++)
            {
                _gap[half] = _survey.MeasureGap(half, out _obstacle[half]);
                if (_gap[half] != null)
                    continue;
                foreach (var line in _lines.Where(l => l.Half == half && l.Role == HeaveLineRole.Haul && l.Rope && l.Rope.IsMoored()))
                {
                    float? g = _survey.CleatGap(line.Rope);
                    if (g != null && (_gap[half] == null || g < _gap[half]))
                    {
                        _gap[half] = g;
                        _obstacle[half] = "cleat";
                    }
                }
            }
            for (int half = 0; half < 2; half++)
                _alongsideReadings[half] = _gap[half] is float g && g <= TargetGap ? _alongsideReadings[half] + 1 : 0;
        }

        /// <summary>Stops the heave now (the command was withdrawn); the lines stay as they are and are tended.</summary>
        internal void Stop(string reason)
        {
            foreach (var line in _lines)
                line.Finish(reason);
            End(reason);
        }

        private void End(string reason)
        {
            if (_finished)
                return;
            _finished = true;
            if (_probe)
                Object.Destroy(_probe);
            // The hands standing by the held and eased lines are done too.
            foreach (var line in _lines.Where(l => !l.Hauled))
                line.Finish(reason ?? "the heave is done");
            var board = VirtualCrewManager.Instance?.Tasks;
            foreach (var line in _lines)
                if (line.Task != null && line.Task.Status == CrewTaskStatus.Open && board != null)
                    board.Cancel(line.Task, line.DoneReason ?? reason ?? "done");

            // Hauled lines still at full strain are eased to just taut (she is alongside; nothing needs bar-taut lines
            // now) and eased lines are left with their slack. The springs have the slack taken out of them, so she can't
            // range along the dock (not when the order was withdrawn: then every line stays as it is). All are tended
            // from here.
            foreach (var line in _lines)
            {
                if (!line.Rope || !line.Rope.IsMoored())
                    continue;
                if (line.Hauled && !HeaveInSurvey.InPlayersHands(line.Rope))
                    HeaveInSurvey.SetLength(line.Rope, MooringHeaveRules.HoldLength(HeaveInSurvey.Length(line.Rope), HeaveInSurvey.Run(line.Rope)));
                MooringLineTender.Tend(line.Rope);
            }
            if (reason == null)
            {
                int snugged = Snug(_lines.Where(l => l.Role == HeaveLineRole.Hold).Select(l => l.Rope));
                if (snugged > 0)
                    CrewDebugLog.Debug(Phase, "Took the slack out of " + snugged + " spring(s)");
            }

            var hauled = _lines.Where(l => l.Hauled).ToList();
            Outcome = reason
                ?? (hauled.All(l => l.DoneReason == "alongside" || l.DoneReason == "already alongside") ? "alongside"
                    : hauled.Select(l => l.DoneReason).FirstOrDefault(r => r != "alongside" && r != "already alongside") ?? "done");
            CrewDebugLog.Debug(Phase, "Heave in ended (" + Outcome + "): gaps " + Describe(_gap[0]) + "/" + Describe(_gap[1])
                + " after " + (Time.time - _startTime).ToString("0") + " s; "
                + string.Join(", ", _lines.Select(l => (l.Rope ? l.Rope.name : "?") + " " + l.Role + " "
                    + (l.Rope ? HeaveInSurvey.Length(l.Rope).ToString("0.00") : "-") + " (" + l.DoneReason + ")")));
        }

        private static string Describe(float? gap) => gap.HasValue ? gap.Value.ToString("0.00") + " m" : "?";
    }

    /// <summary>
    /// Put on the vessel's rigidbody for a heave: notes when the hull touches anything that isn't adrift (the dock,
    /// the bottom, another moored vessel).
    /// </summary>
    internal sealed class HeaveInContactProbe : MonoBehaviour
    {
        // Whatever she already lies against when the heave begins (a fender on the dock at one end) doesn't count.
        private const float BaselineSeconds = 0.5f;

        internal Rigidbody Body;
        private readonly HashSet<Collider> _baseline = new HashSet<Collider>();
        private float _created = -1f;
        private float _lastContact = -1f;
        private string _what;
        private bool _ground;

        private void Awake() => _created = Time.time;

        private void OnCollisionEnter(Collision collision) => Note(collision);

        private void OnCollisionStay(Collision collision) => Note(collision);

        private void Note(Collision collision)
        {
            var other = collision.collider;
            if (!other || other.isTrigger)
                return;
            var body = other.attachedRigidbody;
            if (body == Body || (body && !body.isKinematic && body.mass < 200f))
                return;
            if (Time.time < _created + BaselineSeconds)
            {
                _baseline.Add(other);
                return;
            }
            if (_baseline.Contains(other))
                return;
            _lastContact = Time.time;
            _what = other.name;
            _ground = false;
            for (int i = 0; i < collision.contactCount; i++)
                if (collision.GetContact(i).normal.y > 0.7f)
                    _ground = true;
        }

        internal bool ContactSince(float since, out string what, out bool ground)
        {
            what = _what;
            ground = _ground;
            return _lastContact >= since;
        }
    }
}
