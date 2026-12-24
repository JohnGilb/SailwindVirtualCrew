using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

namespace SailwindVirtualCrew
{
    internal enum OrderSource { Player, Standing, AutoTrim, Pilot, Crew, Unknown }

    // Builds the diagnostic session log: ship snapshots, orders (with who issued them), the
    // requests they create, and crew progress on those requests. See Prototypes/CrewLogReplay
    // for the viewer and the record format.
    internal static class DiagnosticRecorder
    {
        private const float HeaderCheckIntervalSeconds = 5f;
        private const float MaxSkippedSnapshotSeconds = 30f;
        private const float FlagsPollIntervalSeconds = 0.25f;

        // Both keep pace with sped-up time (sleep), so a night leaves as close a record as a watch on deck.
        private static readonly Core.RecorderPace _snapshotPace = new Core.RecorderPace();
        private static readonly Core.RecorderPace _flagsPace = new Core.RecorderPace();
        private static float _headerTimer;
        private static float _lastSnapshotRealtime = -1f;
        private static string _lastHeaderBody;
        private static string _lastSnapshotSignature;
        private static string _lastWindState;
        private static string _lastFlags;
        private static float? _lastPilotHeading;
        private static bool _lastPilotHoldsWind;

        private static readonly List<ICommonSailActions> _sails = new List<ICommonSailActions>();
        private static readonly Dictionary<ICommonSailActions, int> _sailIndex = new Dictionary<ICommonSailActions, int>();
        private static readonly Dictionary<Crewman, int> _crewIndex = new Dictionary<Crewman, int>();
        private static readonly Dictionary<Sail, HingeJoint> _hinges = new Dictionary<Sail, HingeJoint>();

        private static int _nextOrderId;
        private static int _nextRequestId;
        private static readonly Stack<int> _scopeOrders = new Stack<int>();
        private static int _implicitOrderId;
        private static int _implicitOrderFrame = -1;
        private static OrderSource _implicitOrderSource;

        private sealed class TrackedRequest
        {
            public int Id;
            public SailwindVirtualCrew.Core.CrewTaskStatus Status;
            public Crewman Crew;
            public Crewman Crew2;
            public bool Finished;
        }

        private static readonly Dictionary<object, TrackedRequest> _tracked = new Dictionary<object, TrackedRequest>();

        private static readonly IDisposable NoScope = new ScopeHandle(false);

        internal static bool IsRecording => DiagnosticLog.IsRecording;

        private static bool _fileWanted;

        // Called every frame from Plugin.Update. The recorder runs whenever the report buffer keeps vessel records
        // or the diagnostic log file is switched on; the file opens and closes without restarting the session.
        internal static void Tick()
        {
            bool fileWanted = Plugin.DiagnosticLogEnabled != null && Plugin.DiagnosticLogEnabled.Value;
            bool wanted = fileWanted || ReportBuffers.VesselEnabled;
            if (wanted && !DiagnosticLog.IsRecording)
                BeginSession();
            else if (!wanted && DiagnosticLog.IsRecording)
                EndSession();

            if (!DiagnosticLog.IsRecording)
                return;

            // Started once per switch-on (a failed start is not retried every frame).
            if (fileWanted != _fileWanted)
            {
                _fileWanted = fileWanted;
                if (fileWanted)
                    DiagnosticLog.Start(Plugin.DiagnosticMaxFileSizeMb.Value, Plugin.DiagnosticMaxFiles.Value);
                else
                    DiagnosticLog.Stop();
            }

            if (Plugin.DiagnosticMarkKey.Value.IsDown() && !TextInputHotkeySuppressor.ShouldSuppressFavoriteActionHotkeys)
                Mark("(hotkey)");

            _headerTimer += Time.unscaledDeltaTime;
            if (_headerTimer >= HeaderCheckIntervalSeconds || _lastHeaderBody == null)
            {
                _headerTimer = 0f;
                RefreshHeader();
            }

            if (_lastHeaderBody == null)
                return;

            // A few times a second, not every frame: the recorder now runs all the time for the report buffer.
            if (_flagsPace.Due(Time.unscaledDeltaTime, Time.timeScale, FlagsPollIntervalSeconds))
                PollFlags();

            float interval = Mathf.Max(0.1f, Plugin.DiagnosticSnapshotIntervalSeconds.Value);
            if (_snapshotPace.Due(Time.unscaledDeltaTime, Time.timeScale, interval))
                WriteSnapshot();
        }

        internal static void Shutdown() => EndSession();

        private static void BeginSession()
        {
            _lastHeaderBody = null;
            _lastSnapshotSignature = null;
            _lastWindState = null;
            _lastFlags = null;
            _lastPilotHeading = null;
            _lastPilotHoldsWind = false;
            _tracked.Clear();
            _scopeOrders.Clear();
            _snapshotPace.Reset();
            _headerTimer = 0f;
            DiagnosticLog.SetHeader(null);
            DiagnosticLog.BeginRecording();
            _fileWanted = false;
            Subscribe();
        }

        private static void EndSession()
        {
            Unsubscribe();
            if (DiagnosticLog.IsWritingFile)
                DiagnosticLog.Stop();
            DiagnosticLog.EndRecording();
            _fileWanted = false;
            _tracked.Clear();
            _scopeOrders.Clear();
        }

        // ---------- public hooks ----------

        // Wrap code that issues work so the requests it creates are attributed to it.
        internal static IDisposable BeginOrder(OrderSource source, string via, string label)
        {
            if (!DiagnosticLog.IsRecording)
                return NoScope;

            int id = WriteOrder(source, via, label);
            _scopeOrders.Push(id);
            return new ScopeHandle(true);
        }

        internal static void OnRequestAdded(object request, ICommonSailActions sail, string command, WinchTarget[] targets)
        {
            if (!DiagnosticLog.IsRecording || request == null || _tracked.ContainsKey(request))
                return;

            int orderId = CurrentOrderId();
            int requestId = ++_nextRequestId;
            _tracked[request] = new TrackedRequest { Id = requestId, Status = SailwindVirtualCrew.Core.CrewTaskStatus.Open };

            var json = DiagJson.Record("r", GameHours()).Int("id", requestId).Int("o", orderId);
            if (sail != null && _sailIndex.TryGetValue(sail, out int sailIndex))
                json.Int("sail", sailIndex);
            else
                json.Null("sail");
            json.Str("cmd", command).Raw("tg", FormatTargets(sail, targets));
            DiagnosticLog.Write(json.ToString());
            WriteAction(requestId, null, "queue", null);
        }

        internal static void Note(string text)
        {
            if (!DiagnosticLog.IsRecording)
                return;
            DiagnosticLog.Write(DiagJson.Record("m", GameHours()).Str("txt", text).ToString());
        }

        internal static void Mark(string text)
        {
            if (!DiagnosticLog.IsRecording)
                return;
            DiagnosticLog.Write(DiagJson.Record("mk", GameHours()).Str("txt", text ?? "").ToString());
            CrewDebugLog.Info("Diagnostics", "Player mark: " + text);
        }

        // ---------- orders ----------

        private static int WriteOrder(OrderSource source, string via, string label)
        {
            int id = ++_nextOrderId;
            DiagnosticLog.Write(DiagJson.Record("o", GameHours())
                .Int("id", id).Str("src", SourceKey(source)).Str("via", via).Str("txt", label).ToString());
            return id;
        }

        private static int CurrentOrderId()
        {
            if (_scopeOrders.Count > 0)
                return _scopeOrders.Peek();

            // No scope: requests added while IMGUI is handling an event come from a player click.
            // Requests added in the same frame from the same kind of caller share one order.
            OrderSource source = Event.current != null ? OrderSource.Player : OrderSource.Unknown;
            if (_implicitOrderFrame != Time.frameCount || _implicitOrderSource != source)
            {
                _implicitOrderFrame = Time.frameCount;
                _implicitOrderSource = source;
                _implicitOrderId = WriteOrder(source,
                    source == OrderSource.Player ? "Crew windows" : "Unattributed",
                    source == OrderSource.Player ? "Window command" : "Request without an order source");
            }
            return _implicitOrderId;
        }

        private static string SourceKey(OrderSource source)
        {
            switch (source)
            {
                case OrderSource.Player: return "player";
                case OrderSource.Standing: return "standing";
                case OrderSource.AutoTrim: return "autotrim";
                case OrderSource.Pilot: return "pilot";
                case OrderSource.Crew: return "crew";
                default: return "unknown";
            }
        }

        private sealed class ScopeHandle : IDisposable
        {
            private readonly bool _active;
            private bool _disposed;
            public ScopeHandle(bool active) { _active = active; }

            public void Dispose()
            {
                if (!_active || _disposed)
                    return;
                _disposed = true;
                if (_scopeOrders.Count > 0)
                    _scopeOrders.Pop();
            }
        }

        // ---------- request tracking ----------

        // Task transitions arrive as the board's events (step 9) instead of a per-frame poll of every list.
        private static Core.EventBus _subscribed;

        private static void Subscribe()
        {
            Unsubscribe();
            _subscribed = CrewRuntime.Current?.Core.Events;
            if (_subscribed != null)
                _subscribed.Published += OnCrewEvent;
        }

        private static void Unsubscribe()
        {
            if (_subscribed != null)
                _subscribed.Published -= OnCrewEvent;
            _subscribed = null;
        }

        private static void OnCrewEvent(Core.ICrewEvent e)
        {
            if (!DiagnosticLog.IsRecording || _lastHeaderBody == null)
                return;
            long id;
            switch (e)
            {
                case Core.TaskCreated c: id = c.TaskId; break;
                case Core.TaskAssigned a: id = a.TaskId; break;
                case Core.TaskStatusChanged st: id = st.TaskId; break;
                case Core.TaskFinished f: id = f.TaskId; break;
                default: return;
            }
            var board = VirtualCrewManager.Instance?.Tasks;
            var task = board?.Tasks.FirstOrDefault(t => t.Id == id);
            if (task == null)
                return;

            // Sail work and trims also carry their sail and targets.
            ICommonSailActions sail = null;
            WinchTarget[] targets = null;
            string command = task.Label;
            switch (task)
            {
                case SailWorkTask w: sail = w.Sail; targets = w.Targets; command = w.CommandName; break;
                case TrimTask tr: sail = tr.Sail; command = tr.CommandName; break;
                case JibTrimTask j: sail = j.Sail; command = j.CommandName; break;
                case SquareTrimTask sq: sail = sq.Sail; command = sq.CommandName; break;
                case LateenWorkTask lt: sail = lt.Sail; command = lt.CommandName; break;
            }
            Observe(task, sail, command, targets);
            if (_tracked.TryGetValue(task, out var tracked) && tracked.Finished)
                _tracked.Remove(task);
        }

        private static void Observe(SailwindVirtualCrew.Core.CrewTask request, ICommonSailActions sail, string command, WinchTarget[] targets)
        {
            var status = request.Status;
            Crewman crew = request.Assigned.Count > 0 ? request.Assigned[0] as Crewman : null;
            Crewman crew2 = request.Assigned.Count > 1 ? request.Assigned[1] as Crewman : null;
            if (!_tracked.TryGetValue(request, out var t))
            {
                // Added before recording started, or through a path without a hook.
                OnRequestAdded(request, sail, command, targets);
                t = _tracked[request];
            }

            if (t.Finished)
                return;

            if (crew != t.Crew && crew != null)
                WriteAction(t.Id, crew, "assign", null);
            if (crew2 != t.Crew2 && crew2 != null)
                WriteAction(t.Id, crew2, "assign", null);
            t.Crew = crew ?? t.Crew;
            t.Crew2 = crew2 ?? t.Crew2;

            if (status == t.Status)
                return;
            t.Status = status;

            switch (status)
            {
                case SailwindVirtualCrew.Core.CrewTaskStatus.Positioning:
                    WriteAction(t.Id, t.Crew, "position", null);
                    if (t.Crew2 != null) WriteAction(t.Id, t.Crew2, "position", null);
                    break;
                case SailwindVirtualCrew.Core.CrewTaskStatus.Working:
                    WriteAction(t.Id, t.Crew, "work", null);
                    if (t.Crew2 != null) WriteAction(t.Id, t.Crew2, "work", null);
                    break;
                case SailwindVirtualCrew.Core.CrewTaskStatus.Finished:
                    // Completed is "done"; cancelled, abandoned (preempted, fired) and failed are "cancel" with the reason.
                    var result = request.Result ?? SailwindVirtualCrew.Core.CrewTaskResult.Completed;
                    bool done = result.Outcome == SailwindVirtualCrew.Core.CrewTaskOutcome.Completed;
                    string why = done ? null : result.ToString();
                    WriteAction(t.Id, t.Crew, done ? "done" : "cancel", why);
                    if (t.Crew2 != null) WriteAction(t.Id, t.Crew2, done ? "done" : "cancel", why);
                    t.Finished = true;
                    break;
            }
        }

        private static void WriteAction(int requestId, Crewman crew, string phase, string why)
        {
            var json = DiagJson.Record("a", GameHours()).Int("r", requestId);
            if (crew != null && _crewIndex.TryGetValue(crew, out int index))
                json.Int("c", index);
            else
                json.Null("c");
            json.Str("ph", phase);
            if (why != null)
                json.Str("why", why);
            DiagnosticLog.Write(json.ToString());
        }

        // ---------- flags and pilot ----------

        private static void PollFlags()
        {
            var manager = VirtualCrewManager.Instance;
            var piloting = Autopilot.Instance;
            float? pilotHeading = piloting != null ? piloting.DiagnosticOrderedHeading : null;
            bool holdsWind = piloting != null && piloting.DiagnosticHoldsWindAngle;

            bool pilotChanged = pilotHeading.HasValue != _lastPilotHeading.HasValue
                || (pilotHeading.HasValue && Mathf.Abs(Mathf.DeltaAngle(pilotHeading.Value, _lastPilotHeading.Value)) >= 1f)
                || holdsWind != _lastPilotHoldsWind;
            if (pilotChanged)
            {
                string label = !pilotHeading.HasValue ? "Release helm"
                    : holdsWind ? "Hold wind angle " + pilotHeading.Value.ToString("0") + "°"
                    : "Hold course " + pilotHeading.Value.ToString("0") + "°";
                WriteOrder(OrderSource.Pilot, "Piloting window", label);
                _lastPilotHeading = pilotHeading;
                _lastPilotHoldsWind = holdsWind;
            }

            var json = DiagJson.Record("f", GameHours())
                .Int("so", manager.FirstOfficerStandingOrdersEnabled ? 1 : 0)
                .Int("at", manager.FirstOfficerAutoTrimEnabled ? 1 : 0);
            if (pilotHeading.HasValue)
                json.Num("pilot", Mathf.Round(pilotHeading.Value), 0);
            else
                json.Null("pilot");
            json.Int("hw", holdsWind ? 1 : 0).Num("ts", Time.timeScale, 2);

            // Compare without the timestamp so only real changes are written.
            string line = json.ToString();
            string body = line.Substring(line.IndexOf(",\"so\"", StringComparison.Ordinal));
            if (body == _lastFlags)
                return;
            _lastFlags = body;
            DiagnosticLog.Write(line);
        }

        // ---------- header ----------

        private static void RefreshHeader()
        {
            var manager = VirtualCrewManager.Instance;
            Transform boat = WindAngleUtils.GetSailInfoBoatTransform();
            if (boat == null || manager.AllSails == null || manager.AllSails.Count == 0)
                return;

            var sails = manager.AllSails.Where(s => s != null && s.getRealSail() != null).ToList();
            var crew = manager.Crew.ToList();

            var sb = new StringBuilder(2048);
            sb.Append('[');
            for (int i = 0; i < sails.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(DescribeSail(i, sails[i], boat));
            }
            string sailsJson = sb.Append(']').ToString();

            sb.Clear().Append('[');
            for (int i = 0; i < crew.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(DiagJson.Object().Int("i", i).Str("id", crew[i].Id).Str("n", crew[i].Name)
                    .Str("r", crew[i].Role.ToString()).Str("sh", crew[i].Shift.DisplayName()).ToString());
            }
            string crewJson = sb.Append(']').ToString();

            string soJson = DescribeStandingOrders((state, sail) => manager.TryGetStandingOrderTargets(state, sail, out var t) ? t : null, sails);
            string cfgJson = DiagJson.Object()
                .Num("snap", Plugin.DiagnosticSnapshotIntervalSeconds.Value, 2)
                .Int("maxMB", Plugin.DiagnosticMaxFileSizeMb.Value)
                .Int("files", Plugin.DiagnosticMaxFiles.Value).ToString();

            string boatName = manager.Vessels.DisplayName(manager.CurrentVesselKey) ?? boat.name;
            string body = boatName + sailsJson + crewJson + soJson + cfgJson;
            if (body == _lastHeaderBody)
                return;

            _sails.Clear();
            _sails.AddRange(sails);
            _sailIndex.Clear();
            for (int i = 0; i < sails.Count; i++)
                _sailIndex[sails[i]] = i;
            _crewIndex.Clear();
            for (int i = 0; i < crew.Count; i++)
                _crewIndex[crew[i]] = i;
            _hinges.Clear();
            _lastSnapshotSignature = null;

            string header = DiagJson.Record("hdr", GameHours())
                .Int("v", 1).Str("mod", Plugin.PLUGIN_VERSION).Str("game", Application.version)
                .Str("wall", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"))
                .Str("boat", boatName).Str("vessel", manager.CurrentVesselKey)
                .Raw("sails", sailsJson).Raw("crew", crewJson).Raw("so", soJson).Raw("cfg", cfgJson).ToString();

            _lastHeaderBody = body;
            DiagnosticLog.SetHeader(header);
            DiagnosticLog.Write(header);
        }

        internal static string DescribeSail(int index, ICommonSailActions sail, Transform boat)
        {
            Sail real = sail.getRealSail();
            Vector3 local = boat.InverseTransformPoint(real.transform.position);
            var json = DiagJson.Object().Int("i", index).Str("id", sail.getDefaultIdentifier()).Str("n", sail.getSailName());

            var halyard = sail.getHalyardWinch()?.rope as RopeControllerSailReef;
            json.Str("cat", real.category.ToString())
                .Raw("lp", "[" + Fmt(local.x, 2) + "," + Fmt(local.z, 2) + "]")
                .Num("ue", real.upwindEfficiency, 3)
                .Bool("rev", halyard != null && halyard.reverseReefing);

            // close / max (fore-and-aft) or min / max (square) are in the viewer's terms: the sheet
            // window runs from the closest angle at 0% eased to the widest angle at 100%.
            if (sail is DualSheetSail dual && dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
            {
                json.Str("t", "square").Num("min", real.minAngle).Num("max", real.maxAngle);
            }
            else if (sail is DualSheetSail jib)
            {
                var rope = jib.getPortSheetWinch()?.rope as RopeControllerSailAngleJib
                    ?? jib.getStarboardSheetWinch()?.rope as RopeControllerSailAngleJib;
                json.Str("t", "jib").Num("close", rope != null ? rope.closestAngle : 0f).Num("max", real.maxAngle)
                    .Num("min", real.minAngle);
            }
            else if (sail is SimpleSail simple)
            {
                var rope = simple.getSheetWinch()?.rope as RopeControllerSailAngle;
                string mode = rope == null ? "none" : rope.limitBoth ? "both" : rope.limitMax ? "max" : "min";
                float close = rope != null && rope.limitBoth ? rope.limitBothClosestAngle : Mathf.Min(Mathf.Abs(real.minAngle), Mathf.Abs(real.maxAngle));
                json.Str("t", "simple").Num("close", close).Num("max", Mathf.Max(Mathf.Abs(real.minAngle), Mathf.Abs(real.maxAngle)))
                    .Num("min", real.minAngle).Num("hmax", real.maxAngle).Str("mode", mode);
            }
            return json.ToString();
        }

        internal static string DescribeStandingOrders(Func<StandingOrderWindState, ICommonSailActions, StandingOrderTargets> orders, List<ICommonSailActions> sails)
        {
            var sb = new StringBuilder(512).Append('{');
            bool firstState = true;
            foreach (StandingOrderWindState state in Enum.GetValues(typeof(StandingOrderWindState)))
            {
                if (state == StandingOrderWindState.None)
                    continue;

                var entries = new StringBuilder();
                for (int i = 0; i < sails.Count; i++)
                {
                    StandingOrderTargets t = orders(state, sails[i]);
                    if (t == null || !t.HasAny)
                        continue;
                    var json = DiagJson.Object();
                    if (t.HasHalyard) json.Num("h", t.Halyard * 100f, 0);
                    if (t.HasSimpleSheet) json.Num("s", t.SimpleSheet * 100f, 0);
                    if (t.HasPortSheet) json.Num("p", t.PortSheet * 100f, 0);
                    if (t.HasStarboardSheet) json.Num("b", t.StarboardSheet * 100f, 0);
                    if (t.HasTrim) json.Bool("trim", true);
                    if (t.HasPitch) json.Num("pitch", t.Pitch * 100f, 0);
                    if (t.HasEase) json.Num("ease", t.Ease * 100f, 0);
                    if (t.HasDipSide) json.Num("dip", t.DipSide, 0);
                    if (entries.Length > 0) entries.Append(',');
                    DiagJson.AppendString(entries, i.ToString());
                    entries.Append(':').Append(json.ToString());
                }
                if (entries.Length == 0)
                    continue;

                if (!firstState) sb.Append(',');
                firstState = false;
                DiagJson.AppendString(sb, state.ToString());
                sb.Append(":{").Append(entries).Append('}');
            }
            return sb.Append('}').ToString();
        }

        // ---------- snapshots ----------

        private static void WriteSnapshot()
        {
            Transform boat = WindAngleUtils.GetSailInfoBoatTransform();
            if (boat == null)
                return;
            Rigidbody body = WindAngleUtils.GetSailInfoBoatRigidbody(boat);

            Vector3 forward = boat.forward;
            float heading = Normalize360(Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg);
            float speedKnots = body != null ? new Vector3(body.velocity.x, 0f, body.velocity.z).magnitude * 1.94384f : 0f;
            Vector3 realPos = FloatingOriginManager.instance != null
                ? FloatingOriginManager.instance.ShiftingPosToRealPos(boat.position)
                : boat.position;

            Vector3 wind = Wind.currentWind;
            float trueWindFrom = Normalize360(Mathf.Atan2(-wind.x, -wind.z) * Mathf.Rad2Deg);
            float trueWindKnots = new Vector3(wind.x, 0f, wind.z).magnitude * 1.94384f;
            bool hasAwa = WindAngleUtils.TryGetApparentWindAngle(out float awa);
            WindAngleUtils.TryGetHeelAngle(out float heel);
            string windState = hasAwa ? WindAngleUtils.ClassifyStandingOrderWindState(awa).ToString() : "None";

            var damage = boat.GetComponentInParent<BoatDamage>() ?? boat.GetComponentInChildren<BoatDamage>();
            float water = damage != null ? damage.waterLevel * 100f : 0f;

            var sl = new StringBuilder(128).Append('[');
            var ha = new StringBuilder(64).Append('[');
            for (int i = 0; i < _sails.Count; i++)
            {
                if (i > 0) { sl.Append(','); ha.Append(','); }
                AppendSailValues(sl, _sails[i]);
                HingeJoint hinge = GetHinge(_sails[i].getRealSail());
                if (hinge != null) DiagJson.AppendNumber(ha, hinge.angle, 1); else ha.Append("null");
            }
            string sailValues = sl.Append(']').ToString();
            string hingeAngles = ha.Append(']').ToString();

            if (windState != _lastWindState)
            {
                if (_lastWindState != null)
                    Note("Wind state " + _lastWindState + " → " + windState);
                _lastWindState = windState;
            }

            string signature = Mathf.Round(heading) + "|" + Mathf.Round(realPos.x / 5f) + "|" + Mathf.Round(realPos.z / 5f)
                + "|" + Mathf.Round(awa) + "|" + Mathf.Round(water) + "|" + sailValues;
            float now = Time.realtimeSinceStartup;
            if (Plugin.DiagnosticSkipUnchangedSnapshots.Value && signature == _lastSnapshotSignature
                && now - _lastSnapshotRealtime < MaxSkippedSnapshotSeconds)
                return;
            _lastSnapshotSignature = signature;
            _lastSnapshotRealtime = now;

            var json = DiagJson.Record("s", GameHours())
                .Num("rt", now, 2)
                .Num("hdg", heading).Num("sog", speedKnots)
                .Raw("pos", "[" + Fmt(realPos.x, 0) + "," + Fmt(realPos.z, 0) + "]")
                .Num("twd", trueWindFrom).Num("tws", trueWindKnots);
            if (hasAwa) json.Num("awa", awa); else json.Null("awa");
            json.Num("heel", heel).Str("ws", windState).Num("wl", water)
                .Raw("sl", sailValues).Raw("ha", hingeAngles);
            DiagnosticLog.Write(json.ToString());
        }

        internal static void AppendSailValues(StringBuilder sb, ICommonSailActions sail)
        {
            sb.Append('[');
            DiagJson.AppendNumber(sb, HalyardSetPercent(sail.getHalyardWinch()), 0);
            if (sail is SimpleSail simple)
            {
                sb.Append(',');
                DiagJson.AppendNumber(sb, RopePercent(simple.getSheetWinch()), 0);
            }
            else if (sail is DualSheetSail dual)
            {
                sb.Append(',');
                DiagJson.AppendNumber(sb, RopePercent(dual.getPortSheetWinch()), 0);
                sb.Append(',');
                DiagJson.AppendNumber(sb, RopePercent(dual.getStarboardSheetWinch()), 0);
            }
            sb.Append(']');
        }

        // Halyard percent set, accounting for halyards that reef in the opposite direction.
        private static float HalyardSetPercent(GPButtonRopeWinch winch)
        {
            if (winch == null || winch.rope == null)
                return float.NaN;
            float length = winch.rope.currentLength;
            if (winch.rope is RopeControllerSailReef reef && reef.reverseReefing)
                length = 1f - length;
            return length * 100f;
        }

        private static float RopePercent(GPButtonRopeWinch winch)
        {
            return winch == null || winch.rope == null ? float.NaN : winch.rope.currentLength * 100f;
        }

        private static HingeJoint GetHinge(Sail sail)
        {
            if (sail == null)
                return null;
            if (!_hinges.TryGetValue(sail, out HingeJoint hinge))
            {
                hinge = sail.GetComponent<HingeJoint>();
                _hinges[sail] = hinge;
            }
            return hinge;
        }

        private static string FormatTargets(ICommonSailActions sail, WinchTarget[] targets)
        {
            if (targets == null || targets.Length == 0)
                return "{}";

            var json = DiagJson.Object();
            foreach (var target in targets)
            {
                if (target?.Winch == null)
                    continue;

                string key = WinchKey(sail, target.Winch);
                float value = target.TargetLength;
                if (key == "h" && target.Winch.rope is RopeControllerSailReef reef && reef.reverseReefing)
                    value = 1f - value;
                json.Num(key, value * 100f, 0);
            }
            return json.ToString();
        }

        private static string WinchKey(ICommonSailActions sail, GPButtonRopeWinch winch)
        {
            if (sail != null && winch == sail.getHalyardWinch()) return "h";
            if (sail is SimpleSail simple && winch == simple.getSheetWinch()) return "s";
            if (sail is DualSheetSail dual)
            {
                if (winch == dual.getPortSheetWinch()) return "p";
                if (winch == dual.getStarboardSheetWinch()) return "b";
            }
            return winch.rope is RopeControllerAnchor ? "anchor" : "w";
        }

        // ---------- helpers ----------

        internal static double GameHours()
        {
            double time = Sun.sun != null ? Sun.sun.globalTime : 0f;
            return GameState.day * 24.0 + time;
        }

        private static float Normalize360(float angle)
        {
            angle %= 360f;
            return angle < 0f ? angle + 360f : angle;
        }

        private static string Fmt(float value, int decimals)
        {
            var sb = new StringBuilder();
            DiagJson.AppendNumber(sb, value, decimals);
            return sb.ToString();
        }
    }
}
