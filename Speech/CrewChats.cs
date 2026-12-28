using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Crew talking among themselves and answering the player's look (docs/CrewLinesCatalogue.md section 13):
    /// <list type="bullet">
    /// <item>two idle crewmen spending time together (downtime's joint pose) may hold a short conversation, planned
    /// by <see cref="CrewConversation"/> from the <c>chat.*</c> sections;</item>
    /// <item>the player looking at a crewman for 2 s (<see cref="LookFocus"/>) gets a <c>look.status</c> line: the
    /// most pressing thing about them (exhausted, tired, their job), else small talk; right-click (Activate) with
    /// empty hands hails them for that line at once.</item>
    /// </list>
    /// </summary>
    internal static class CrewChats
    {
        private const string Phase = "Chatter";
        private const string LookKey = "look.status";
        private const string LookShoreKey = "look.shore";

        // A pair together starts a conversation with this chance (scaled by chattiness), once per time together,
        // and neither talks again for ChatGapSeconds (real time).
        internal const double ChatChance = 0.7;
        internal const float ChatGapSeconds = 180f;
        // How far the player can be from a crewman and still be looking at them, and how wide a crewman is to the gaze.
        // A stand-in column (no animated body to ask) is LookRadius wide; a posed skeleton's bones BoneRadius.
        internal const float LookRange = 7f, LookRadius = 0.4f, BoneRadius = 0.3f;
        // Something solid more than this in front of the body hides it (less is the deck or bunk it is on).
        private const float CoverMargin = 0.6f;
        private static readonly Vector3[] _skeleton = new Vector3[CrewLookTargeting.SkeletonPoints];

        private static readonly HashSet<string> _together = new HashSet<string>();
        private static readonly Dictionary<string, float> _lastChat = new Dictionary<string, float>();
        private static readonly LookFocus _focus = new LookFocus();
        private static string _deferredLook;
        private static CrewConversation _conversation;
        private static System.Random _random;

        private static CrewConversation Conversation
        {
            get
            {
                if (_conversation == null)
                {
                    var core = CrewRuntime.Current?.Core;
                    _conversation = new CrewConversation(() => CrewSpeech.Lines, CrewSpeech.Picker, core?.Random ?? new SystemRandom());
                }
                return _conversation;
            }
        }

        /// <summary>Who the player is looking at now and for how long, for the harness.</summary>
        internal static string Focus => _focus.Target == null ? "nobody" : _focus.Target + " for " + _focus.HeldFor(PlayClock.Now).ToString("0.0") + " s";

        // ---------------------------------------------------------------- conversations

        /// <summary>Once a second: a pair of idle crew who have just got together may talk.</summary>
        internal static void Poll(VirtualCrewManager mgr, bool talk)
        {
            var nav = CrewNavigationCoordinator.Instance;
            if (nav == null)
                return;
            var now = new HashSet<string>();
            foreach (var pair in nav.SocialPairs())
            {
                string key = pair.Key.Id + "|" + pair.Value.Id;
                now.Add(key);
                if (_together.Contains(key))
                    continue;
                _together.Add(key);
                if (!talk || ChatterSystem.Panicking || Quiet(pair.Key) || Quiet(pair.Value))
                    continue;
                _random = _random ?? new System.Random();
                double chance = Math.Min(1.0, ChatChance * ChatterSystem.Gate.Chattiness);
                if (!ChatterSystem.ForceAll && _random.NextDouble() >= chance)
                    continue;
                Start(pair.Key, pair.Value);
            }
            _together.RemoveWhere(k => !now.Contains(k));
        }

        private static bool Quiet(Crewman c) =>
            !ChatterSystem.CanTalk(c) || (_lastChat.TryGetValue(c.Id, out float t) && PlayClock.Now - t < ChatGapSeconds && !ChatterSystem.ForceAll);

        /// <summary>
        /// <paramref name="a"/> opens a conversation with <paramref name="b"/> (on <paramref name="topic"/>, or any that
        /// fits) and they play it out. Returns what was planned, for logs and the harness.
        /// </summary>
        internal static string Start(Crewman a, Crewman b, string topic = null)
        {
            if (a == null || b == null || !ChatterSystem.CanTalk(a) || !ChatterSystem.CanTalk(b))
                return "chat: " + (a?.Name ?? "?") + " and " + (b?.Name ?? "?") + " can't talk now";
            var turns = Conversation.Plan(Talker(a), Talker(b),
                Situation(), topic);
            if (turns.Count == 0)
                return "chat: nothing fits " + a.Name + (topic != null ? " on " + topic : "");
            float at = 0f;
            var said = new List<string>();
            foreach (var t in turns)
            {
                at = ChatterSystem.SayParts(t.Crew, t.Line.Parts, t.Key, at + (float)t.Pause);
                said.Add(t.ToString());
            }
            float now = PlayClock.Now;
            _lastChat[a.Id] = now;
            _lastChat[b.Id] = now;
            string text = "chat: " + string.Join(" | ", said.ToArray());
            CrewDebugLog.Debug(Phase, text);
            return text;
        }

        // Someone in a conversation, with what they are doing in downtime (activity=...).
        private static ReactionCandidate Talker(Crewman c)
        {
            string doing = CrewNavigationCoordinator.DowntimeActivityOf(c);
            return new ReactionCandidate(c, CrewSpeech.IsFemale(c), doing != null ? new LineContext().Set("activity", doing) : null);
        }

        /// <summary>Harness: start a conversation between two crewmen by id or name.</summary>
        internal static string StartById(string a, string b, string topic) =>
            Start(ChatterSystem.CrewById(a), ChatterSystem.CrewById(b), string.IsNullOrEmpty(topic) ? null : topic);

        // What the conversation can be about: the time of day, the weather, how long at sea, the port.
        internal static LineContext Situation()
        {
            var ctx = new LineContext()
                .Set("time", TimeOfDay())
                .Set("weather", ShipWatch.Weather)
                .Set("wind", Mathf.Round(Wind.currentWind.magnitude))
                .Set("hours_at_sea", CrewReactions.HoursAtSea)
                .Set("days_at_sea", Math.Floor(CrewReactions.HoursAtSea / 24.0));
            string port = PortRecruits.NearbyPortName();
            if (!string.IsNullOrEmpty(port)) ctx.Set("port", port);
            // Shore leave's conversations (chat.shore_*) only fit while the crew are ashore.
            if (ShoreLeave.Active) ctx.Set("ashore", 1);
            Api.CrewLines.AddTo(ctx);
            return ctx;
        }

        internal static string TimeOfDay()
        {
            if (Sun.sun == null) return "day";
            float h = Sun.sun.localTime;
            return h >= 5 && h < 11 ? "morning" : h >= 11 && h < 17 ? "afternoon" : h >= 17 && h < 21 ? "evening" : "night";
        }

        // ---------------------------------------------------------------- the player's look

        /// <summary>Each frame: follows the player's gaze and has a crewman looked at for 2 s say how they are.</summary>
        internal static void TickLook(bool talk)
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null)
                return;
            // Asking a navigator for a chart is a conversation of its own.
            var c = talk && !ChatterSystem.Panicking && !ConversationRules.AnyOpen ? LookedAt(mgr) : null;
            string id = _focus.Update(c?.Id, PlayClock.Now);
            // Right-click hails them: an answer now instead of after the gaze; a navigator mid-report goes straight
            // on to the next report.
            bool poking = HelmDrowsiness.Pokes(c);
            if (c != null && HailPressed(allowHelmWheel: poking))
            {
                // An exhausted pilot at the helm is poked awake instead of asked for a report.
                if (poking)
                {
                    _focus.Hail(c.Id, PlayClock.Now);
                    id = null;
                    _deferredLook = null;
                    CrewDebugLog.Debug(Phase, HelmDrowsiness.Poke(c));
                }
                else if (NavigatorReports.IsTalkingTo(c))
                    NavigatorReports.Hurry();
                else if (LookoutReports.IsTalkingTo(c))
                    LookoutReports.Hurry();
                else if (PilotReports.IsTalkingTo(c))
                    PilotReports.Hurry();
                else if (SupercargoReports.IsTalkingTo(c))
                    SupercargoReports.Hurry();
                else
                    id = _focus.Hail(c.Id, PlayClock.Now);
                CrewDebugLog.Debug(Phase, "hailed " + c.Name);
            }
            // A pilot asleep at the wheel doesn't answer a look (the right-click wakes them).
            if (id != null && HelmDrowsiness.AsleepAtHelm(c))
                id = null;
            // A navigator keeps reporting (course made good, destination) while still looked at.
            NavigatorReports.Tick(c);
            // So does the lookout on watch: what's in sight, then a full report.
            LookoutReports.Tick(c);
            // And the pilot at the helm: heading and point of sail, the wind, then the destination.
            PilotReports.Tick(c);
            // And the supercargo: the trade cargo in all, then each kind.
            SupercargoReports.Tick(c);
            // The gaze lasted while they were mid-line: they answer once they're done, if still looked at.
            if (id != null && c != null && !ChatterSystem.CanTalk(c))
                _deferredLook = c.Id;
            else if (id == null && c != null && _deferredLook == c.Id && ChatterSystem.CanTalk(c))
                id = c.Id;
            // Dropped once the gaze has really moved on (the focus keeps a short grace for flickers).
            if (_deferredLook != null && _focus.Target != _deferredLook)
                _deferredLook = null;
            if (id != null && c != null && ChatterSystem.CanTalk(c))
            {
                _deferredLook = null;
                if (c.Role == ShipRole.Navigator)
                    NavigatorReports.Begin(c);
                else if (LookoutReports.Reports(c))
                    LookoutReports.Begin(c);
                else if (PilotReports.Reports(c))
                    PilotReports.Begin(c);
                else if (!SupercargoReports.TryBegin(c))
                    SayStatus(c);
            }
        }

        private static readonly AccessTools.FieldRef<GoPointer, GoPointerButton> PointedAtButton =
            AccessTools.FieldRefAccess<GoPointer, GoPointerButton>("pointedAtButton");

        /// <summary>
        /// The Activate key (right-click, as the player's pointer reads it) went down with empty hands and nothing else
        /// under the crosshair, so it can't mean anything to the game. <paramref name="allowHelmWheel"/>: the helm's wheel
        /// may be under it (the pilot stands behind it, and the game only reads Activate on a wheel already being
        /// steered).
        /// </summary>
        private static bool HailPressed(bool allowHelmWheel = false)
        {
            if (TextInputHotkeySuppressor.ShouldSuppressFavoriteActionHotkeys)
                return false;
            var pointer = NavigatorMapService.PlayerPointer();
            if (pointer == null || !pointer.AltButtonDown() || pointer.GetHeldItem() != null)
                return false;
            var button = PointedAtButton(pointer);
            return button == null || (allowHelmWheel && button is GPButtonSteeringWheel wheel && wheel == Autopilot.Instance?.steeringWheel);
        }

        // No part of a body is further than this from where it stands.
        private const float BodyReach = 3f;
        private static int _lookedAtFrame = -1;
        private static Crewman _lookedAt;

        /// <summary>
        /// The crewman under the player's gaze: the nearest one whose body the view ray passes through, in sight. A Supercargo
        /// aboard another of the Captain's ships too; their ship is <see cref="RemoteCrew.BoatOf"/>.
        /// Worked out once a frame: the chatter, the command wheel and every closed conversation ask each frame.
        /// </summary>
        internal static Crewman LookedAt(VirtualCrewManager mgr)
        {
            if (_lookedAtFrame != Time.frameCount)
            {
                _lookedAt = FindLookedAt(mgr);
                _lookedAtFrame = Time.frameCount;
            }
            return _lookedAt;
        }

        private static Crewman FindLookedAt(VirtualCrewManager mgr)
        {
            var cam = Camera.main;
            var nav = CrewNavigationCoordinator.Instance;
            if (!cam || nav == null || GameState.sleeping)
                return null;
            Vector3 eye = cam.transform.position, forward = cam.transform.forward;
            int mask = CrewLookTargeting.SightMask;
            Func<Vector3, bool> visible = point =>
            {
                // Something solid well in front of them (a mast, a bulkhead) hides them.
                Vector3 v = point - eye;
                float d = v.magnitude;
                return d < 0.01f || !Physics.Raycast(eye, v / d, out var hit, d, mask, QueryTriggerInteraction.Ignore)
                    || hit.distance >= d - CoverMargin;
            };
            Crewman best = null;
            float bestAlong = LookRange;
            foreach (var c in mgr.Crew.Concat(RemoteCrew.Answering()))
            {
                // Nowhere near the view ray: no need to look at their bones.
                if (nav.TryGetCrewWorldPose(c, out var at, out _))
                {
                    Vector3 to = at - eye;
                    float ahead = Vector3.Dot(to, forward);
                    if (ahead < -BodyReach || ahead > LookRange + BodyReach
                        || (to - forward * ahead).sqrMagnitude > BodyReach * BodyReach)
                        continue;
                }
                // The body as posed: seated or lying, its bones are nowhere near a standing column over the feet.
                float radius = BoneRadius;
                if (!(nav.TryGetCrewBody(c) is ICrewBodyAnimator body && body.TryGetSkeleton(_skeleton)))
                {
                    if (!nav.TryGetCrewDrawnFeet(c, out var feet, out var rotation))
                        continue;
                    CrewLookTargeting.StandingSkeleton(feet, rotation * Vector3.up, _skeleton);
                    radius = LookRadius;
                }
                if (CrewLookTargeting.TryHitSkeleton(eye, forward, _skeleton, radius, 0.3f, bestAlong, visible, out float along))
                {
                    best = c;
                    bestAlong = along;
                }
            }
            return best;
        }

        /// <summary>Says <c>look.status</c> for <paramref name="c"/> now. Returns what was said or why not.</summary>
        internal static string SayStatus(Crewman c)
        {
            var task = c.CurrentTask;
            // On shore leave they're at their ease, not working.
            bool working = task != null && !task.IsRest && !(task is ShoreLeaveTask);
            bool tired = c.CurrentStamina <= CrewReactions.TiredStamina;
            var ctx = Situation()
                .Set("status", LookFocus.Status(c.IsExhausted, tired, working))
                .Set("fatigue", LookFocus.Fatigue(c.IsExhausted, tired))
                .Set("job", working ? Job(task) : task is ShoreLeaveTask ? "shore" : "none");
            if (c.RefreshBonus > 0) ctx.Set("refreshed", c.RefreshBonus);
            if (working) ctx.Set("task", task.Label);
            string result = null;
            // On leave, rested enough to enjoy it: a line about what they're doing ashore (look.shore).
            if (task is ShoreLeaveTask leave && !c.IsExhausted && !tired)
            {
                result = ChatterSystem.TrySay(c, LookShoreKey, leave.FillLook(ctx.Clone()), 1.0, null, 0, force: true);
                if (!result.StartsWith("said")) result = null;
            }
            if (result == null)
                result = ChatterSystem.TrySay(c, LookKey, ctx, 1.0, null, 0, force: true);
            CrewDebugLog.Debug(Phase, "look.status " + c.Name + ": " + result);
            return result;
        }

        /// <summary>Harness: say <c>look.status</c> for a crewman by id or name.</summary>
        internal static string SayStatusById(string crewId)
        {
            var c = ChatterSystem.CrewById(crewId);
            return c == null ? "no crewman " + crewId : SayStatus(c);
        }

        // ---------------------------------------------------------------- harness

        /// <summary>Harness: where a crewman's head is (world), or null without a body.</summary>
        internal static object Head(string crewId)
        {
            var c = ChatterSystem.CrewById(crewId);
            var nav = CrewNavigationCoordinator.Instance;
            if (c == null || nav == null || !nav.TryGetCrewWorldPose(c, out var feet, out var rotation))
                return null;
            if (nav.TryGetCrewBody(c) is ICrewBodyAnimator body && body.TryGetEye(out var eye))
                return eye - rotation * Vector3.up * 0.2f;
            return feet + rotation * Vector3.up * 1.45f;
        }

        /// <summary>Harness: the name of the crewman under the player's gaze now, or null.</summary>
        internal static string LookedAtName() => VirtualCrewManager.Instance != null ? LookedAt(VirtualCrewManager.Instance)?.Name : null;

        /// <summary>Harness: <paramref name="a"/> walks over to spend time with <paramref name="b"/> (ids or names).</summary>
        internal static bool ForceSocial(string a, string b) =>
            CrewNavigationCoordinator.Instance?.ForceSocial(ChatterSystem.CrewById(a), ChatterSystem.CrewById(b)) ?? false;

        /// <summary>
        /// Harness: makes where a crewman stands their rest location (downtime, and so getting together with others,
        /// needs one), as the roster window's button does for the player's spot. False without a body or a boat.
        /// </summary>
        internal static bool RestHere(string crewId) => RestNear(crewId, crewId, 0f);

        /// <summary>
        /// Harness: makes a spot <paramref name="metres"/> in front of <paramref name="nearId"/> the rest location of
        /// <paramref name="crewId"/>, who walks there (downtime only joins crew it has a full path to, and crew on
        /// different decks may have none).
        /// </summary>
        internal static bool RestNear(string crewId, string nearId, float metres)
        {
            var c = ChatterSystem.CrewById(crewId);
            var near = ChatterSystem.CrewById(nearId);
            var nav = CrewNavigationCoordinator.Instance;
            var context = CrewBoatContextResolver.ResolveAndLog();
            if (c == null || near == null || nav == null || context == null || !nav.TryGetCrewWorldPose(near, out var feet, out var rotation))
                return false;
            var mapper = new CrewSpaceMapper(context);
            Vector3 local = mapper.WorldBoatLocalFromWorld(feet + rotation * Vector3.forward * metres);
            if (metres > 0f) rotation = Quaternion.LookRotation(-(rotation * Vector3.forward), rotation * Vector3.up);
            if (nav.TryProjectLocalToNavMesh(local, out var projected))
                local = projected;
            VirtualCrewManager.Instance.SetCrewRestLocation(c, local, mapper.WorldBoatLocalRotationFromWorld(rotation));
            nav.OnRestLocationChanged(c);
            return true;
        }

        /// <summary>
        /// Harness: makes a spot <paramref name="metres"/> in front of the player (on the deck they stand on) the rest
        /// location of <paramref name="crewId"/>, who comes aboard there if they had no body.
        /// </summary>
        internal static bool RestByPlayer(string crewId, float metres)
        {
            var c = ChatterSystem.CrewById(crewId);
            var nav = CrewNavigationCoordinator.Instance;
            var context = CrewBoatContextResolver.ResolveAndLog();
            var cam = Camera.main;
            if (c == null || nav == null || context == null || !cam)
                return false;
            Vector3 ahead = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up);
            if (ahead.sqrMagnitude < 0.01f) ahead = Vector3.forward;
            Vector3 feet = cam.transform.position - Vector3.up * 1.5f + ahead.normalized * metres;
            var mapper = new CrewSpaceMapper(context);
            Vector3 local = mapper.WorldBoatLocalFromWorld(feet);
            if (nav.TryProjectLocalToNavMesh(local, out var projected))
                local = projected;
            VirtualCrewManager.Instance.SetCrewRestLocation(c, local, mapper.WorldBoatLocalRotationFromWorld(Quaternion.LookRotation(-ahead, Vector3.up)));
            nav.OnRestLocationChanged(c);
            return true;
        }

        /// <summary>Harness: the pairs of idle crew together now, "Ama+Brann, ...".</summary>
        internal static string Pairs()
        {
            var nav = CrewNavigationCoordinator.Instance;
            if (nav == null) return "";
            var names = new List<string>();
            foreach (var p in nav.SocialPairs()) names.Add(p.Key.Name + "+" + p.Value.Name);
            return string.Join(", ", names.ToArray());
        }

        // The kind of work, for (job=...) in look.status.
        internal static string Job(CrewTask task)
        {
            if (task is GalleyTask galley && galley.Role == ShipRole.Quartermaster)
                return "cargo";
            switch (task?.GetType().Name)
            {
                case "PilotTask": return "helm";
                case "LookoutTask": return "lookout";
                case "NavigateTask": return "navigate";
                case "SailWorkTask": case "SailStorageTask": case "JibTrimTask": case "SquareTrimTask": case "LateenTrimTask": case "LateenDipTask": case "LateenSetTask": return "sails";
                case "MooringTask": return "mooring";
                case "HaulLoadTask": case "HaulSellTask": return "cargo";
                case "BailTask": return "bail";
                case "LanternTask": case "LanternRefillTask": return "lantern";
                case "SkullingTask": return "oars";
                case "SwabDecksTask": return "swab";
                case "StewardWaterTask": case "StewardFoodTask": case "StewardTuckInTask": case "StewardRouseTask": case "GalleyTask": return "steward";
                case "ShoreLeaveTask": return "shore";
                case null: return "none";
                default: return "other";
            }
        }

        internal static void Shutdown()
        {
            _together.Clear();
            _lastChat.Clear();
            _focus.Reset();
            NavigatorReports.Reset();
            LookoutReports.Reset();
            PilotReports.Reset();
            SupercargoReports.Reset();
            _deferredLook = null;
            _conversation = null;
            _random = null;
        }
    }
}
