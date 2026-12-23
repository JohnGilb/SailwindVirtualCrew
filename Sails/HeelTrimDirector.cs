using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Heel-limited trim (docs/HeelLimitedTrim.md, phase 4): while the First Officer's Heeling policy (Max heel) is set
    /// and auto-trim is on, it
    /// <list type="bullet">
    /// <item>learns the hull's stiffness (<see cref="HeelBudgetEstimator"/>, saved per vessel), from her
    /// heel to leeward less the list her loading gives her (<see cref="HeelList"/>);</item>
    /// <item>builds the sail plan problem (<see cref="SailPlanBuilder"/>) a few milliseconds a frame, every
    /// <see cref="PlanIntervalSeconds"/>, or at once when she heels past the limit;</item>
    /// <item>solves it (<see cref="SailPlanner"/>) and, when the plan should replace the present one, orders the work:
    /// reefing and trims first, setting sail only once the reefing is done, at auto-trim priority (the Captain's and
    /// standing orders replace them).</item>
    /// </list>
    /// Any sail the Captain left set may be set higher, up to full hoist, while the heel allows: a sail the Captain
    /// furled is never set. A halyard the Captain works, by hand or by an order to the crew, while auto-trim runs makes that sail's hoist its ceiling until
    /// auto-trim is switched on again. A sail the First Officer struck is not the Captain's furl and may be set again,
    /// unless the Captain works its halyard (it is then the Captain's). The Captain's hands on any of a sail's ropes,
    /// or a Captain's order on it, keep the plan off that sail for <see cref="HandsOffSeconds"/>.
    ///
    /// The Followers policy (Flagship Stance, docs/Flotilla.md, Keeping together) uses the same plans: while one of her
    /// followers lags and can't close the gap, the plan is eased (<see cref="SailPlanner.Ease"/>) to the drive that holds
    /// <see cref="FlotillaService.PaceWanted"/>, heel limit or not. With no heel limit only the sails it took in are set again.
    /// </summary>
    internal sealed class HeelTrimDirector
    {
        internal const float PlanIntervalSeconds = 30f;
        /// <summary>Heel this far over the limit, for <see cref="OverLimitSeconds"/>, replans at once.</summary>
        internal const float OverLimitMargin = 2f, OverLimitSeconds = 8f;
        internal const float HandsOffSeconds = 15f;
        internal const float StandingOrderPauseSeconds = 300f;
        internal const float BuildBudgetMs = 2f;
        /// <summary>The plan's centre of effort stays within this of a plain reef's (fore and aft, metres).</summary>
        internal const double BalanceMetres = 1.0;
        /// <summary>
        /// A sample is steady when the course moved less than this (degrees): the mean heading over the last
        /// <see cref="CourseSeconds"/> against the mean over the span before it. Waves yaw her a couple of degrees a
        /// second about a held course; that is not a turn.
        /// </summary>
        internal const float SteadyTurnDegrees = 3f;
        internal const float CourseSeconds = 5f;
        /// <summary>Heel is smoothed over about this long (seconds) for the over-limit check and the status: she rolls.</summary>
        internal const float HeelSmoothingSeconds = 10f;
        /// <summary>
        /// Sails whose predicted heel is within this fraction over the budget (and in balance) are kept unless a plan
        /// gains <see cref="SailPlanner.ReplaceFraction"/>: plans near the limit differ by a few percent, and the crew
        /// would otherwise swap reefs between sails every round.
        /// </summary>
        internal const double HoldOverBudget = 0.08;
        /// <summary>A change of budget (wind, gusts, learning) bigger than this replans even when the sails hold.</summary>
        internal const double ReplanBudgetChange = 0.10;
        /// <summary>
        /// Heel over the limit within this long of setting a sail blames that raise (seconds): the crew's work, the heel
        /// building and the over-limit check all fit inside it.
        /// </summary>
        internal const float RaiseBlameSeconds = 180f;
        /// <summary>A blamed sail is not set higher again until the wind is below this share of the wind it failed in.</summary>
        internal const float RaiseRetryWind = 0.9f;
        /// <summary>
        /// Auto-trim tunes the Captain's trim, it doesn't replace it: from where each sail stood when the trim round
        /// began, each sheet or lateen control moves at most this, however many plans follow. Halyards are free
        /// (reefing is how the heel limit is kept). A big trim mistake is left for the Captain.
        /// </summary>
        internal const float MaxLineMove = SailTrimSolver.MaxSheetMove;
        /// <summary>
        /// Setting sail is cautious: the heel model is least sure of sails it hasn't seen set (a half-hoisted lateen is
        /// overrated, so a stiffness learned with reefed lateens is too high). One sail goes up one step per plan, only
        /// while the plan keeps her within this share of the budget, and only once the stiffness has been learned from a
        /// full window (<see cref="MinRaiseWindows"/>, a 10 s seed alone counts as one).
        /// </summary>
        internal const double RaiseMargin = 0.8;
        internal const int MinRaiseWindows = 2;
        /// <summary>After a raise is done, no sail goes up for this long (seconds): the heel builds and is measured first.</summary>
        internal const float RaiseSettleSeconds = 20f;
        /// <summary>Keeping pace, the sails are changed only when the plan's drive is this share off what they make now.</summary>
        internal const double PaceBand = 0.15;
        /// <summary>The flagship's acceleration is smoothed over about this long (seconds).</summary>
        internal const float AccelerationSeconds = 5f;

        private static readonly CommandSource Issuer = new CommandSource(CommandSourceKind.AutoTrim, "Heel limit");

        /// <summary>When the Captain last worked each winch by hand (Time.time).</summary>
        private static readonly Dictionary<GPButtonRopeWinch, float> TouchedAt = new Dictionary<GPButtonRopeWinch, float>();

        private readonly VirtualCrewManager mgr;
        private readonly HeelBudgetEstimator estimator = new HeelBudgetEstimator();

        private string vesselKey;
        private SailPlanBuilder builder;
        private SailPlanProblem lastProblem;
        private List<ICommonSailActions> lastSails;
        private float lastBuiltAt = float.NegativeInfinity, windAtBuild;
        // When the last build started: a halyard the Captain touched since then is theirs again.
        private float lastBuildStartedAt = float.NegativeInfinity;
        private SailPlan lastPlan;
        // The plan last ordered: its hoist steps by sail identifier, predicted drive, and the budget it was made for.
        private Dictionary<string, int> issuedSteps;
        private double issuedForward, issuedBudget;
        private float nextPlanAt, pausedUntil = float.NegativeInfinity, overSince = -1f;
        // Recent (time, heading) readings, for the course over the last 2 × CourseSeconds.
        private readonly List<Vector2> headings = new List<Vector2>();
        // Heel to leeward, smoothed: below 0 she leans to windward, as a list may have her do.
        private float smoothHeel = float.NaN;
        private bool leeToStarboard;
        // Her list now and the list to plan for, + to leeward.
        private float list, worstList;
        private ReefRecovery recovery = new ReefRecovery();
        // The orders of a tack (pre-tack, post-tack) are being given.
        internal bool TackOrders;
        private readonly List<CrewTask> issued = new List<CrewTask>();
        private readonly List<Order> pendingRaises = new List<Order>();
        // Raises we ordered (sail identifier -> Time.time, wind), and raises that put her over the limit (identifier -> the
        // wind then): the model under-predicts some sails at full hoist (BL lateens: a 3/4 -> 4/4 raise predicted +25%
        // doubled the heel live), and without this the crew would set and reef the same sail every few minutes.
        private readonly Dictionary<string, Vector2> raisedAt = new Dictionary<string, Vector2>();
        private readonly Dictionary<string, float> raiseHeld = new Dictionary<string, float>();
        // The hoist step each recent raise came from: an overshooting raise is taken back to it.
        private readonly Dictionary<string, int> raisedFrom = new Dictionary<string, int>();
        private bool raisesInFlight;
        private float settleUntil;
        private StiffnessSeed seed = new StiffnessSeed();
        private int savedWindows = -1;
        private bool active;
        // What the water takes from her, and what the planner's drive gives her: the drive for a pace.
        private SpeedKeeper keeper;
        private float lastSpeed = float.NaN, acceleration;
        private double? paceDrive;
        // Where each sail's lines (identifier|line) stood when the trim round began.
        // When auto-trim was last switched on: a halyard the Captain works after this caps that sail's hoist.
        private float invokedAt;
        private readonly Dictionary<string, float> originLine = new Dictionary<string, float>();
        // Lateens whose yards this round's plans have already ordered dipped: once a round each.
        private readonly HashSet<string> dippedThisRound = new HashSet<string>();

        /// <summary>For the First Officer window: what the heel limit is doing.</summary>
        internal string Status { get; private set; } = "off";
        /// <summary>The last plan, described (harness and logs).</summary>
        internal string LastPlanText { get; private set; }

        /// <summary>New sail plans ordered since the director was made (diagnostics: replans in steady wind).</summary>
        internal int PlansIssued { get; private set; }

        // The last plan's verdict, for Thoughts.
        private string decision = "";
        // The First Officer's remarks on the sails: each kind at most every RemarkSeconds; "no more sail" once a run.
        private const float RemarkSeconds = 15f;
        private readonly Dictionary<string, float> remarkedAt = new Dictionary<string, float>();
        private bool saidNoMoreSail;

        /// <summary>
        /// What the First Officer is weighing now (First Officer window, diagnostics): where the heel limit's loop
        /// stands, and what the last plan decided and why.
        /// </summary>
        internal string Thoughts
        {
            get
            {
                if (!Wanted) return "no heel limit set";
                float now = Time.time;
                if (!active)
                    return raisedAt.Count > 0 ? "trim round over; still watching " + raisedAt.Count + " sail(s) set lately" : "not minding the sails";
                if (now < pausedUntil) return "a heel standing order has the sails (" + Secs(pausedUntil - now) + ")";
                string learn = estimator.Windows < MinRaiseWindows
                    ? " Learning how she heels: " + Secs((float)estimator.WindowElapsed(now)) + " of " + HeelBudgetEstimator.WindowSeconds.ToString("0", CultureInfo.InvariantCulture)
                      + " s steady (" + estimator.Windows + "/" + MinRaiseWindows + " windows)."
                    : "";
                string state;
                if (builder != null) state = "Looking the sails over.";
                else if (pendingRaises.Count > 0) state = "Reefing first, then setting " + pendingRaises.Count + " sail(s).";
                else if (raisesInFlight) state = "Setting sail; crew at the halyards.";
                else if (issued.Count > 0 || mgr.SailWorkOnBoard) state = "Waiting for sail work to finish.";
                else if (now < settleUntil) state = "Letting her settle after setting sail (" + Secs(settleUntil - now) + ").";
                else state = "Next look in " + Secs(Mathf.Max(0f, nextPlanAt - now)) + ".";
                string pace = FlotillaService.PaceWanted is float wanted
                    ? " Waiting for " + (FlotillaService.WaitedFor ?? "a follower") + ": holding " + wanted.ToString("F1", CultureInfo.InvariantCulture) + " m/s."
                    : "";
                return state + (decision.Length > 0 ? " Last: " + decision : "") + pace + (Limited ? learn : "");
            }
        }

        private static string Secs(float s) => Mathf.CeilToInt(s).ToString(CultureInfo.InvariantCulture) + " s";
        internal double Stiffness => estimator.Stiffness;
        internal double? Budget => mgr.Settings.FirstOfficer.MaxHeelEnabled ? estimator.Budget(mgr.Settings.FirstOfficer.MaxHeelDegrees, worstList) : null;
        /// <summary>Her list, + to leeward, as the plans count it.</summary>
        internal float List => list;

        /// <summary>
        /// The heel limit binds and the plan is fresh: trims are the plan's, so the First Officer's max-forward trim
        /// round stands aside.
        /// </summary>
        internal bool OwnsTrim => active && LimitBoundLastPlan && Time.time - lastBuiltAt < 3f * PlanIntervalSeconds;

        /// <summary>The heel limit bound in the last plan made, however long ago.</summary>
        internal bool LimitBoundLastPlan => lastPlan != null && !lastPlan.Unconstrained;

        private bool Limited => mgr.Settings.FirstOfficer.MaxHeelEnabled;

        /// <summary>
        /// Auto-trim plans the sails: a heel limit is set, the flotilla is kept together, or sails it took in are to be set
        /// again. Never the last two while she is docked or put to sea (the order has her sails).
        /// </summary>
        internal bool Wanted => Limited || mgr.PacingWanted || ReefedFrom().Count > 0 && !FlotillaService.FlagshipManoeuvring;

        internal HeelTrimDirector(VirtualCrewManager manager)
        {
            mgr = manager;
            estimator.Log += line => CrewDebugLog.Debug("HeelTrim", line);
        }

        private sealed class Order
        {
            public ICommonSailActions Sail;
            public SailPlanSail Plan;
            public int? Step;
            public SailPlanTrim Trim;
        }

        // ------------------------------------------------------------------ hooks

        /// <summary>Patches/GPButtonRopeWinchPatches: the Captain is working this winch by hand.</summary>
        internal static void NoteCaptainHands(GPButtonRopeWinch winch)
        {
            if (winch) TouchedAt[winch] = Time.time;
        }

        /// <summary>
        /// Someone else ordered this sail's halyard worked (VirtualCrewManager.AddWorkRequest). The Captain's order counts
        /// as the Captain's hands on the winch. Any order to furl (a standing order, all stop, striking sail to dock)
        /// makes the furl not ours to undo, but for a tack's own orders: they clear a sail out of the way of the manoeuvre,
        /// and one we had reefed is still ours to set again after it.
        /// </summary>
        internal void OnSailOrder(ICommonSailActions sail, WinchTarget target, CommandSource issuer)
        {
            if (sail == null || target?.Winch == null || issuer.Kind == CommandSourceKind.AutoTrim) return;
            var halyard = sail.getHalyardWinch();
            if (!halyard || target.Winch != halyard) return;
            bool captain = issuer.Kind == CommandSourceKind.Player || issuer.Kind == CommandSourceKind.Harness;
            if (captain) TouchedAt[halyard] = Time.time;
            else if (target.TargetLength >= SailPlanBuilder.FurledUnroll) return;

            string id = sail.getDefaultIdentifier();
            // Neither a raise still waiting its turn nor a later "take it back" may undo the order.
            pendingRaises.RemoveAll(o => o.Sail.getDefaultIdentifier() == id);
            raisedAt.Remove(id);
            raisedFrom.Remove(id);
            var reefed = ReefedFrom();
            if (!captain && TackOrders && reefed.ContainsKey(id))
            {
                CrewDebugLog.Info("HeelTrim", sail.getSailName() + ": furled to change tack; still ours to set again.");
                return;
            }
            if (!reefed.Remove(id)) return;
            SaveReefed(reefed);
            CrewDebugLog.Info("HeelTrim", sail.getSailName() + ": halyard ordered by " + issuer + "; no longer ours to set.");
        }

        /// <summary>The Max heel policy changed (degrees, 0 off).</summary>
        internal void OnPolicyChanged(float was, float now)
        {
            CrewDebugLog.Info("HeelTrim", "Max heel " + Degrees(was) + " -> " + Degrees(now) + ".");
            estimator.ResetFeedback();
            estimator.TargetHeel = now;
            nextPlanAt = 0f;
            if (now <= 0f && !mgr.PacingWanted)
            {
                // Off: the sails it reefed or struck go back to being the Captain's to set.
                var record = mgr.CurrentVesselRecord;
                if (record?.heelReefedSails != null && record.heelReefedSails.Count > 0)
                    CrewDebugLog.Info("HeelTrim", "Max heel off: forgetting reefed sails " + string.Join(", ", record.heelReefedSails) + ".");
                if (record != null) record.heelReefedSails = null;
                pendingRaises.Clear();
                raisedAt.Clear();
                raiseHeld.Clear();
                raisedFrom.Clear();
                raisesInFlight = false;
            }
        }

        /// <summary>A "Heel &gt; 20°/30°/40°" standing order fired: it has the sails for a while.</summary>
        internal void OnHeelStandingOrder()
        {
            if (!mgr.Settings.FirstOfficer.MaxHeelEnabled) return;
            pausedUntil = Time.time + StandingOrderPauseSeconds;
            pendingRaises.Clear();
            builder = null;
            CrewDebugLog.Debug("HeelTrim", "Heel standing order fired: plans paused for " + StandingOrderPauseSeconds + " s.");
        }

        // A tack moved the sheets: a new round, from where the lines stand once the sails have been left alone.
        private bool roundAfterTack;

        /// <summary>She is changing tack under the Captain's tack orders: no plans until it is over.</summary>
        internal void StandBy()
        {
            active = false;
            builder = null;
            pendingRaises.Clear();
            overSince = -1f;
            Status = "standing by: changing tack";
        }

        /// <summary>The tack is over: a new trim round starts once the sails are quiet.</summary>
        internal void OnTackOver() => roundAfterTack = true;

        /// <summary>Auto-trim was switched on: its reach is measured from where every sail stands now, and it plans at once.</summary>
        internal void BeginInvocation()
        {
            invokedAt = Time.time;
            saidNoMoreSail = false;
            BeginRound();
        }

        /// <summary>
        /// Another auto-trim round: reach is measured afresh and it plans at once. Halyards the Captain has worked since
        /// auto-trim was switched on stay capped.
        /// </summary>
        internal void BeginRound()
        {
            roundAfterTack = false;
            dippedThisRound.Clear();
            originLine.Clear();
            foreach (var sail in mgr.AllSails)
                NoteOrigin(sail);
            nextPlanAt = 0f;
        }

        // Records where a sail stands, unless it already has an origin (a sail first seen after the round began).
        private void NoteOrigin(ICommonSailActions sail)
        {
            var real = sail?.getRealSail();
            if (real == null) return;
            string id = sail.getDefaultIdentifier();
            void Line(string key, float value) { if (!originLine.ContainsKey(id + key)) originLine[id + key] = value; }
            var lt = sail is SimpleSail ? BreathingLateens.Get(real) : null;
            if (lt != null)
            {
                Line("|pitch", lt.YardPitch);
                Line("|ease", lt.SheetEase);
            }
            var sheets = Sheets(sail);
            for (int k = 0; sheets != null && k < sheets.Length; k++)
                if (sheets[k]?.rope != null) Line("|s" + k, sheets[k].rope.currentLength);
        }

        private static GPButtonRopeWinch[] Sheets(ICommonSailActions sail) =>
            sail is SimpleSail s ? new[] { s.getSheetWinch() }
            : sail is DualSheetSail d ? new[] { d.getPortSheetWinch(), d.getStarboardSheetWinch() } : null;

        private bool InReach(string id, string line, float target) =>
            !originLine.TryGetValue(id + line, out float from) || Mathf.Abs(target - from) <= MaxLineMove + 1e-3f;

        // Marks trims further than MaxLineMove from where the lines stood out of reach (the present trim always stays:
        // where the lines are now is never a move). Hoists are not limited.
        private void LimitReach(SailPlanProblem p, List<ICommonSailActions> sails)
        {
            if (VirtualCrewManager.AutoTrimLimitsOff) return;
            for (int i = 0; i < sails.Count; i++)
            {
                var ps = p.Sails[i];
                // A sail we struck: how its lines stand means nothing now (she may have tacked since), and it is sheeted as it goes up.
                if (ps.CurrentStep == 0 && !ps.CaptainFurled) continue;
                NoteOrigin(sails[i]);
                string id = sails[i].getDefaultIdentifier();
                for (int k = 0; k < ps.Options.Count; k++)
                {
                    if (k == ps.CurrentOption || !(ps.Options[k].Tag is SailPlanTrim t) || t.Present) continue;
                    bool reach = true;
                    if (t.Lateen.HasValue)
                    {
                        var pt = t.Lateen.Value;
                        reach = InReach(id, "|s0", pt.Sheet) && InReach(id, "|pitch", pt.Pitch) && InReach(id, "|ease", pt.Ease);
                    }
                    else if (t.Sheets != null)
                        for (int s = 0; reach && s < t.Sheets.Length; s++)
                            reach = InReach(id, "|s" + s, t.Sheets[s]);
                    ps.Options[k].OutOfReach = !reach;
                }
            }
        }

        /// <summary>A load, or a fresh manager: forget the runtime state (the vessel's record reloads on the next tick).</summary>
        internal void Reset()
        {
            vesselKey = null;
            builder = null;
            lastProblem = null;
            lastSails = null;
            lastPlan = null;
            issuedSteps = null;
            issued.Clear();
            pendingRaises.Clear();
            raisedAt.Clear();
            raiseHeld.Clear();
            raisedFrom.Clear();
            raisesInFlight = false;
            settleUntil = 0f;
            originLine.Clear();
            dippedThisRound.Clear();
            roundAfterTack = false;
            invokedAt = Time.time;
            decision = "";
            nextPlanAt = 0f;
            overSince = -1f;
            headings.Clear();
            smoothHeel = float.NaN;
            list = worstList = 0f;
            recovery = new ReefRecovery();
            seed = new StiffnessSeed();
            active = false;
            keeper = null;
            lastSpeed = float.NaN;
            acceleration = 0f;
            paceDrive = null;
        }

        // ------------------------------------------------------------------ per second

        /// <param name="autoTrimAllowed">Auto-trim is on, not held, and the heel watch is open.</param>
        /// <param name="guardAllowed">Not held (fast time, sleep): sails the First Officer set lately are still taken
        /// back if they put her over the limit, even once the heel watch has ended.</param>
        internal void Tick(Crewman officer, bool autoTrimAllowed, bool guardAllowed)
        {
            var settings = mgr.Settings.FirstOfficer;
            if (!Wanted || officer == null || !autoTrimAllowed || GameState.currentBoat == null)
            {
                active = false;
                builder = null;
                // Docking or putting to sea: nothing of ours is set after it, on the order's sails.
                if (FlotillaService.FlagshipManoeuvring && !Limited)
                    pendingRaises.Clear();
                Status = !Wanted ? "off" : officer == null ? "no First Officer"
                    : mgr.FirstOfficerAutoTrimEnabled && guardAllowed ? "resting until the next trim round" : "auto-trim off or held";
                if (settings.MaxHeelEnabled && officer != null && guardAllowed && GameState.currentBoat != null && raisedAt.Count > 0)
                {
                    SmoothHeel();
                    UndoOvershootingRaises(settings.MaxHeelDegrees);
                }
                return;
            }
            active = true;
            EnsureVessel();
            float maxHeel = settings.MaxHeelDegrees;
            bool limited = Limited;
            if (limited)
                estimator.TargetHeel = maxHeel;

            Sample(SmoothHeel());
            Accelerating();

            if (Time.time < pausedUntil)
            {
                Status = "paused: a heel standing order has the sails";
                return;
            }

            if (roundAfterTack)
            {
                if (!mgr.SailsQuiet)
                {
                    Status = "waiting for the sails to be set after the tack";
                    return;
                }
                BeginRound();
            }

            if (limited)
                UndoOvershootingRaises(maxHeel);

            // A raise is done: let the heel build and be measured, then look again.
            if (raisesInFlight && !WorkInHand())
            {
                raisesInFlight = false;
                settleUntil = Time.time + RaiseSettleSeconds;
                nextPlanAt = settleUntil;
            }

            // Heeling past the limit: don't wait for the next round.
            if (limited && smoothHeel > maxHeel + OverLimitMargin)
            {
                if (overSince < 0f) overSince = Time.time;
                if (Time.time - overSince >= OverLimitSeconds && nextPlanAt > Time.time && !WorkInHand())
                    nextPlanAt = Time.time;
            }
            else overSince = -1f;

            IssuePendingRaises();

            if (builder == null && Time.time >= nextPlanAt && !WorkInHand() && !DipFirst())
                StartBuild();
        }

        /// <summary>
        /// A plan is due: yards on the bad tack are dipped first, and the plan made once that is done (it only weighs
        /// trims on the side the yard is on). Over the limit the plan goes first, to reef. True when any dip was ordered.
        /// </summary>
        private bool DipFirst()
        {
            if (Limited && smoothHeel > mgr.Settings.FirstOfficer.MaxHeelDegrees + OverLimitMargin) return false;
            var due = mgr.AllSails.OfType<SimpleSail>().Where(l => BreathingLateens.Handles(l)
                && l.getRealSail().currentUnroll >= SailPlanBuilder.FurledUnroll && BreathingLateens.Get(l.getRealSail()).OnBadTack
                && !dippedThisRound.Contains(l.getDefaultIdentifier()) && !CaptainHands(l)).ToList();
            if (due.Count == 0) return false;
            var dipped = new List<string>();
            using (DiagnosticRecorder.BeginOrder(OrderSource.AutoTrim, "First Officer", "Heel limit: dip yards"))
                foreach (var sail in due)
                {
                    var dip = new LateenDipTask(sail) { PriorityLevel = TrimTask.PriorityAutoTrim, CommandPrefix = "Heel Limit " };
                    if (!mgr.SubmitLateenDip(dip, Issuer)) continue;
                    issued.Add(dip);
                    dippedThisRound.Add(sail.getDefaultIdentifier());
                    dipped.Add(sail.getSailName());
                }
            if (dipped.Count == 0) return false;
            // Those sails will draw differently: don't hold to the last plan.
            issuedSteps = null;
            estimator.ResetWindow();
            string names = string.Join(", ", dipped);
            decision = "on the bad tack; dipping " + names + " before planning.";
            Status = "dipping " + dipped.Count + " yard(s) off the bad tack";
            CrewDebugLog.Info("HeelTrim", "On the bad tack: dipping " + names + ", then planning.");
            RoleWatch.OnAutoTrim();
            return true;
        }

        // The heel now (degrees, + to leeward), and the smoothed heel and the list updated with it.
        private float SmoothHeel()
        {
            var body = GameState.currentBoat ? GameState.currentBoat.GetComponentInParent<Rigidbody>() : null;
            HeelList.TryRead(body, out float heel, out list, out worstList, out bool starboard);
            // The wind has gone over to her other side: so has what leeward means.
            if (starboard != leeToStarboard) smoothHeel = -smoothHeel;
            leeToStarboard = starboard;
            smoothHeel = float.IsNaN(smoothHeel) ? heel : smoothHeel + (heel - smoothHeel) / HeelSmoothingSeconds;
            return heel;
        }

        /// <summary>
        /// Over the limit soon after setting a sail (and the wind no fresher): that sail goes straight back down to the
        /// hoist it came from, and is held there until the wind eases. No waiting for the next plan, whose model was the
        /// thing that was wrong.
        /// </summary>
        private void UndoOvershootingRaises(float maxHeel)
        {
            if (raisedAt.Count == 0 || float.IsNaN(smoothHeel) || smoothHeel <= maxHeel + OverLimitMargin) return;
            float wind = Wind.currentWind.magnitude;
            var undo = new List<(ICommonSailActions sail, int from, int now)>();
            foreach (var kv in raisedAt.ToList())
            {
                string id = kv.Key;
                if (Time.time - kv.Value.x > RaiseBlameSeconds || !raisedFrom.TryGetValue(id, out int from))
                {
                    raisedAt.Remove(id);
                    continue;
                }
                if (wind > kv.Value.y / RaiseRetryWind) continue;   // the wind freshened: the next plan reefs for it
                var sail = mgr.AllSails.FirstOrDefault(s => s.getDefaultIdentifier() == id);
                var real = sail?.getRealSail();
                if (real == null || CaptainHands(sail)) continue;
                raisedAt.Remove(id);
                raiseHeld[id] = wind;
                int now = Mathf.Clamp(Mathf.CeilToInt(real.currentUnroll * SailPlanner.Steps - 0.05f), 0, SailPlanner.Steps);
                if (now > from) undo.Add((sail, from, now));
            }
            if (undo.Count == 0) return;
            pendingRaises.Clear();
            using (DiagnosticRecorder.BeginOrder(OrderSource.AutoTrim, "First Officer", "Heel limit: take back sail"))
                foreach (var (sail, from, now) in undo)
                {
                    var halyard = sail.getHalyardWinch();
                    if (halyard?.rope == null) continue;
                    CrewDebugLog.Info("HeelTrim", sail.getSailName() + ": setting it put her over the limit (heel "
                        + smoothHeel.ToString("F0", CultureInfo.InvariantCulture) + "°); back to " + from + "/" + SailPlanner.Steps
                        + ", held until the wind eases below " + (wind * RaiseRetryWind).ToString("F0", CultureInfo.InvariantCulture) + " m/s.");
                    Add(new SailWorkTask(sail, "Heel Limit Halyard", new WinchTarget(halyard, from / (float)SailPlanner.Steps)) { PriorityLevel = TrimTask.PriorityAutoTrim });
                    // Ours now, like any sail it reefs (a sail taken back to 0 is not the Captain's furl).
                    var reefed = ReefedFrom();
                    string id = sail.getDefaultIdentifier();
                    if (!reefed.ContainsKey(id)) { reefed[id] = now; SaveReefed(reefed); }
                }
            raisesInFlight = false;
            settleUntil = Time.time + RaiseSettleSeconds;
            nextPlanAt = Time.time + PlanIntervalSeconds;
            Remark("reef", () => RoleWatch.OnAutoTrimReef(undo[0].sail));
            Status = "taking back sail: she heeled past the limit";
            decision = "she heeled past the limit after setting sail; took back " + string.Join(", ", undo.Select(u => u.sail.getSailName())) + ".";
        }

        // Sails we took in that still stand lower than we found them.
        private bool ReefsIn()
        {
            var reefed = ReefedFrom();
            return reefed.Count > 0 && mgr.AllSails.Any(s => reefed.TryGetValue(s.getDefaultIdentifier(), out int from) && s.getRealSail() != null
                && Mathf.RoundToInt(s.getRealSail().currentUnroll * SailPlanner.Steps) < from);
        }

        /// <summary>
        /// Once a second, watch open or not: follows how hard she is pressed. True when our reefs are still in and she could
        /// likely carry more by now, so the heel is worth minding before the next trim round.
        /// </summary>
        internal bool ReefsWorthALook()
        {
            if (!Limited || GameState.currentBoat == null) return false;
            EnsureVessel();
            if (!active) SmoothHeel();
            float max = mgr.Settings.FirstOfficer.MaxHeelDegrees;
            recovery.Sample(Time.time, Wind.currentWind.magnitude, max, HeelBudgetEstimator.Room(max, worstList));
            return recovery.Eased && smoothHeel < max && !FlotillaService.FlagshipManoeuvring && ReefsIn();
        }

        /// <summary>
        /// The heel watch has run out: whether to keep it open. While our reefs are still in, and either sail was set during
        /// it or how she heels is still being learned. Otherwise they stay in until it eases further.
        /// </summary>
        internal bool KeepWatching()
        {
            bool learning = estimator.Windows < MinRaiseWindows && smoothHeel - list >= HeelBudgetEstimator.MinLearnHeel;
            bool keep = Limited && GameState.currentBoat != null && smoothHeel < mgr.Settings.FirstOfficer.MaxHeelDegrees
                && !FlotillaService.FlagshipManoeuvring && (recovery.Raised || learning) && ReefsIn();
            if (keep) recovery.WatchOpened();
            else recovery.HeldBack();
            return keep;
        }

        /// <summary>Per frame: build the plan problem a few milliseconds at a time, then plan.</summary>
        internal void Frame()
        {
            if (builder == null) return;
            if (!active) { builder = null; return; }
            if (!builder.Step(BuildBudgetMs)) return;
            var done = builder;
            builder = null;
            try
            {
                decision = "";
                OnBuilt(done);
                LogDecision();
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("HeelTrim", "Planning failed: " + e);
                Status = "planning failed (see the log)";
            }
        }

        // Every plan's verdict, also when nothing is ordered: why the sails were left is what gets asked afterwards.
        private void LogDecision()
        {
            if (decision.Length == 0) return;
            string N(double v) => v.ToString("F0", CultureInfo.InvariantCulture);
            CrewDebugLog.Debug("HeelTrim", "Decision: " + decision + "  [heel " + HeelText() + ", limit " + Degrees(mgr.Settings.FirstOfficer.MaxHeelDegrees)
                + ", sails now " + (lastProblem != null ? N(SailPlanner.Present(lastProblem).Heel) : "?") + " of budget " + (Budget is double b ? N(b) : "none")
                + ", stiffness " + N(estimator.Stiffness) + "/deg (" + estimator.Windows + " windows), wind "
                + Wind.currentWind.magnitude.ToString("F1", CultureInfo.InvariantCulture) + " m/s; plan " + (LastPlanText ?? "none") + "]");
        }

        // "3°", "1° to windward", and the list when she has one.
        private string HeelText()
        {
            string Lean(float v) => Mathf.Abs(v).ToString("F0", CultureInfo.InvariantCulture) + "°" + (v <= -0.5f ? " to windward" : "");
            return Lean(float.IsNaN(smoothHeel) ? 0f : smoothHeel)
                + (Mathf.Abs(list) >= 1f ? ", list " + Lean(list) + (list > 0f ? " to leeward" : "") : "");
        }

        private void EnsureVessel()
        {
            string key = mgr.CurrentVesselKey;
            if (key == vesselKey) return;
            Reset();
            vesselKey = key;
            active = true;
            var record = mgr.CurrentVesselRecord;
            keeper = ShipReader.Keeper(GameState.currentBoat ? GameState.currentBoat.GetComponentInParent<Rigidbody>() : null);
            HeelList.Restore(estimator, record);
            savedWindows = estimator.Windows;
            CrewDebugLog.Debug("HeelTrim", "Vessel " + key + ": stiffness " + (estimator.Windows > 0
                ? estimator.Stiffness.ToString("F1", CultureInfo.InvariantCulture) + " per degree (" + estimator.Windows + " windows)"
                : "not learned yet") + ".");
        }

        // The course changed: the mean heading of the last CourseSeconds against the CourseSeconds before (relative to
        // now, so north doesn't wrap). Not judged until both spans have readings.
        private bool Turning(float heading)
        {
            float now = Time.time;
            if (headings.Count > 0 && now < headings[headings.Count - 1].x) headings.Clear();
            headings.Add(new Vector2(now, heading));
            headings.RemoveAll(h => now - h.x > 2f * CourseSeconds);
            float recent = 0f, before = 0f;
            int nr = 0, nb = 0;
            foreach (var h in headings)
            {
                float d = Mathf.DeltaAngle(heading, h.y);
                if (now - h.x <= CourseSeconds) { recent += d; nr++; }
                else { before += d; nb++; }
            }
            return nr > 0 && nb > 0 && Mathf.Abs(recent / nr - before / nb) > SteadyTurnDegrees;
        }

        // One estimator reading: the present sails' predicted moment in this wind, and the heel.
        private void Sample(float heel)
        {
            float heading = GameState.currentBoat.eulerAngles.y;
            bool turning = Turning(heading);
            float wind = Wind.currentWind.magnitude;

            if (lastProblem == null || Time.time - lastBuiltAt > 4f * PlanIntervalSeconds)
                return;
            // Hoists as they stand now (trims as last built); force is linear in the wind.
            for (int i = 0; i < lastProblem.Sails.Count && i < lastSails.Count; i++)
            {
                var real = lastSails[i].getRealSail();
                if (real != null)
                    lastProblem.Sails[i].CurrentStep = Mathf.Clamp(Mathf.RoundToInt(real.currentUnroll * SailPlanner.Steps), 0, SailPlanner.Steps);
            }
            double moment = SailPlanner.Present(lastProblem).Heel * (windAtBuild > 0.1f ? wind / windAtBuild : 1f);
            bool steady = !turning && mgr.SailsQuiet;
            // Binding when the plan was cut to the limit, or when she heels past it anyway (the prediction is short):
            // either way the feedback steers the budget toward the limit.
            bool binding = (lastPlan != null && !lastPlan.Unconstrained)
                || (Limited && !float.IsNaN(smoothHeel) && smoothHeel > mgr.Settings.FirstOfficer.MaxHeelDegrees);
            estimator.Sample(Time.time, wind, moment, heel, steady, binding, list);

            if (estimator.Windows <= 1)
            {
                seed.Sample(Time.time, wind, moment, heel - list, steady);
                bool first = estimator.Windows == 0;
                double? guess = first ? seed.First
                    : Limited && smoothHeel > mgr.Settings.FirstOfficer.MaxHeelDegrees ? seed.Softer(estimator.Stiffness) : null;
                if (guess.HasValue)
                {
                    CrewDebugLog.Debug("HeelTrim", "Stiffness " + (first ? "seeded: " : "lowered (past the limit on a first guess): ")
                        + guess.Value.ToString("F1", CultureInfo.InvariantCulture) + " per degree at " + HeelText() + ".");
                    estimator.Restore(guess.Value, 1);
                    savedWindows = -1;
                }
            }

            if (estimator.Windows != savedWindows)
            {
                HeelList.Save(estimator, mgr.CurrentVesselRecord);
                savedWindows = estimator.Windows;
            }
        }

        // Our own orders, or the crew's sail work in general, still under way.
        private bool WorkInHand()
        {
            var board = mgr.Tasks;
            if (board == null) return false;
            issued.RemoveAll(t => t.Status == CrewTaskStatus.Finished || !board.Tasks.Contains(t));
            // Not SailsQuiet's 30 s after the last task: that, on top of RaiseSettleSeconds, spaced raises a minute
            // apart. The settle after our own raises is the wait that matters.
            return issued.Count > 0 || pendingRaises.Count > 0 || mgr.SailWorkOnBoard;
        }

        // ------------------------------------------------------------------ build and plan

        private void StartBuild()
        {
            // A sail we reefed whose halyard the Captain has worked since is the Captain's now.
            var reefed = ReefedFrom();
            bool changed = false;
            foreach (var sail in mgr.AllSails)
            {
                string id = sail.getDefaultIdentifier();
                if (!reefed.TryGetValue(id, out int from)) continue;
                var real = sail.getRealSail();
                if (CaptainWorkedSince(sail.getHalyardWinch(), lastBuildStartedAt))
                    CrewDebugLog.Info("HeelTrim", sail.getSailName() + ": the Captain worked its halyard; no longer ours to set.");
                // Back where we found it, whoever set it: our reef is over, and a later furl is not ours.
                else if (real != null && from > 0 && Mathf.RoundToInt(real.currentUnroll * SailPlanner.Steps) >= from)
                    CrewDebugLog.Debug("HeelTrim", sail.getSailName() + ": back at " + from + "/" + SailPlanner.Steps + "; its reef is forgotten.");
                else continue;
                reefed.Remove(id);
                changed = true;
            }
            if (changed) SaveReefed(reefed);

            lastBuildStartedAt = Time.time;
            builder = new SailPlanBuilder(mgr.AllSails, CaptainFurled);
            nextPlanAt = Time.time + PlanIntervalSeconds;
            Status = Status == "off" ? "looking the sails over" : Status;
        }

        /// <summary>
        /// The sails we reefed or struck (vessel record, "step|identifier"), with the hoist step each came from: the
        /// most we may set it to again.
        /// </summary>
        private Dictionary<string, int> ReefedFrom()
        {
            var map = new Dictionary<string, int>();
            var list = mgr.CurrentVesselRecord?.heelReefedSails;
            if (list == null) return map;
            foreach (var entry in list)
            {
                int bar = entry?.IndexOf('|') ?? -1;
                if (bar > 0 && int.TryParse(entry.Substring(0, bar), NumberStyles.Integer, CultureInfo.InvariantCulture, out int step))
                    map[entry.Substring(bar + 1)] = Mathf.Clamp(step, 0, SailPlanner.Steps);
            }
            return map;
        }

        private void SaveReefed(Dictionary<string, int> map)
        {
            var record = mgr.CurrentVesselRecord;
            if (record == null) return;
            record.heelReefedSails = map.Count == 0 ? null
                : map.Select(kv => kv.Value.ToString(CultureInfo.InvariantCulture) + "|" + kv.Key).ToList();
        }

        private bool WeReefed(ICommonSailActions sail) => ReefedFrom().ContainsKey(sail.getDefaultIdentifier());

        private bool CaptainFurled(ICommonSailActions sail) => SailPlanBuilder.FurledNow(sail) && !WeReefed(sail);

        // Since a time, not within HandsOffSeconds: builds are PlanIntervalSeconds apart, longer than the hands-off window.
        private static bool CaptainWorkedSince(GPButtonRopeWinch winch, float since) =>
            winch && TouchedAt.TryGetValue(winch, out float at) && at >= since;

        private static bool CaptainWorked(GPButtonRopeWinch winch) =>
            winch && TouchedAt.TryGetValue(winch, out float at) && Time.time - at < HandsOffSeconds;

        private static IEnumerable<GPButtonRopeWinch> WinchesOf(ICommonSailActions sail)
        {
            yield return sail.getHalyardWinch();
            if (sail is SimpleSail simple) yield return simple.getSheetWinch();
            if (sail is DualSheetSail dual)
            {
                yield return dual.getPortSheetWinch();
                yield return dual.getStarboardSheetWinch();
            }
        }

        /// <summary>The Captain's hands are on this sail: a rope worked by hand lately, or a Captain's order on it.</summary>
        private bool CaptainHands(ICommonSailActions sail)
        {
            var winches = WinchesOf(sail).Where(w => w).ToList();
            if (winches.Any(CaptainWorked)) return true;
            var board = mgr.Tasks;
            if (board == null) return false;
            var owners = new HashSet<object>(winches.Where(w => w.rope).Select(w => (object)w.rope));
            var real = sail.getRealSail();
            if (real) owners.Add(real);
            foreach (var t in board.Tasks)
            {
                if (t.Issuer.Kind != CommandSourceKind.Player || t.Status == CrewTaskStatus.Finished) continue;
                foreach (var d in t.Dimensions)
                    if (d is SailDimension sd && sd.Owner != null && owners.Contains(sd.Owner))
                        return true;
            }
            return false;
        }

        // Over the limit soon after we set a sail: that raise is blamed and the sail held at its hoist until the wind
        // eases; held sails come free again when it has.
        private void HoldFailedRaises(SailPlanProblem p, List<ICommonSailActions> sails)
        {
            float wind = Wind.currentWind.magnitude;
            if (Limited && !float.IsNaN(smoothHeel) && smoothHeel > mgr.Settings.FirstOfficer.MaxHeelDegrees + OverLimitMargin)
                foreach (var kv in raisedAt.ToList())
                {
                    raisedAt.Remove(kv.Key);
                    // Not the raise's fault when the wind has freshened since.
                    if (Time.time - kv.Value.x > RaiseBlameSeconds || wind > kv.Value.y / RaiseRetryWind) continue;
                    raiseHeld[kv.Key] = wind;
                    CrewDebugLog.Info("HeelTrim", kv.Key + ": setting it put her over the limit; held until the wind eases below "
                        + (wind * RaiseRetryWind).ToString("F0", CultureInfo.InvariantCulture) + " m/s.");
                }
            for (int i = 0; i < sails.Count; i++)
            {
                string id = sails[i].getDefaultIdentifier();
                if (!raiseHeld.TryGetValue(id, out float failedIn)) continue;
                if (wind < failedIn * RaiseRetryWind)
                {
                    raiseHeld.Remove(id);
                    continue;
                }
                var ps = p.Sails[i];
                if (ps.CaptainFurled) continue;
                ps.MaxStep = Math.Min(ps.MaxStep, ps.CurrentStep);
                ps.MinStep = Math.Min(ps.MinStep, ps.MaxStep);
            }
        }

        private void OnBuilt(SailPlanBuilder done)
        {
            if (done.Error != null)
            {
                Status = "can't plan: " + done.Error;
                CrewDebugLog.Debug("HeelTrim", "Build failed: " + done.Error);
                return;
            }
            var p = done.Problem;
            var sails = done.Sails;
            lastProblem = p;
            lastSails = sails;
            lastBuiltAt = Time.time;
            windAtBuild = Wind.currentWind.magnitude;

            // Any sail the Captain left set may go up to full hoist, unless the Captain has worked its halyard since
            // auto-trim was switched on: that hoist is the Captain's choice, and the ceiling. Up one step per plan, and
            // not while the last raise settles or the stiffness is only a seed.
            // With no heel limit only the sails it took in may go up again, back to where they were, all at once.
            bool limited = Limited;
            bool mayRaise = Time.time >= settleUntil && (!limited || estimator.Windows >= MinRaiseWindows);
            var reefedFrom = limited ? null : ReefedFrom();
            for (int i = 0; i < sails.Count; i++)
            {
                var ps = p.Sails[i];
                if (ps.CaptainFurled) continue;
                bool captainsHoist = CaptainWorkedSince(sails[i].getHalyardWinch(), invokedAt);
                int ceiling = !limited ? (reefedFrom.TryGetValue(sails[i].getDefaultIdentifier(), out int from) ? Math.Max(ps.CurrentStep, from) : ps.CurrentStep)
                    : Math.Min(SailPlanner.Steps, ps.CurrentStep + 1);
                ps.MaxStep = captainsHoist || !mayRaise ? ps.CurrentStep : ceiling;
                ps.MinStep = Math.Min(ps.MinStep, ps.MaxStep);
            }

            HoldFailedRaises(p, sails);
            LimitReach(p, sails);

            for (int i = 0; i < sails.Count; i++)
            {
                if (p.Sails[i].CaptainFurled || !CaptainHands(sails[i])) continue;
                var ps = p.Sails[i];
                ps.MinStep = ps.MaxStep = ps.CurrentStep;
                ps.TrimLocked = true;
                CrewDebugLog.Debug("HeelTrim", ps.Name + ": the Captain's hands are on it; planned around.");
            }

            float maxHeel = mgr.Settings.FirstOfficer.MaxHeelDegrees;
            double? budget = limited ? estimator.Budget(maxHeel, worstList) : double.PositiveInfinity;
            if (budget == null)
            {
                lastPlan = null;
                Status = "learning how she heels";
                decision = "no stiffness yet, so no plan.";
                return;
            }
            var free = Constrain(p, budget.Value);
            string heelNow = HeelText();
            var present = SailPlanner.Present(p);
            paceDrive = PaceDrive(present.Forward);
            // Under a heel limit that would let her drive past the pace, or with no limit at all (the eased plan sets back only
            // as much of what was taken in as the pace allows).
            if (paceDrive.HasValue && (!limited || free.Forward > paceDrive.Value))
            {
                KeepPace(p, sails, free, present, Math.Abs(free.Heel) > budget.Value, heelNow);
                return;
            }
            if (!limited)
            {
                // Nobody to wait for, and no heel limit: the sails taken in for the pace go back up.
                var back = RaisesOnly(p, free);
                lastPlan = back;
                back.Unconstrained = true;
                issuedSteps = null;
                LastPlanText = back.Describe(p);
                int up = Issue(p, sails, back, raisesOnly: true);
                decision = up > 0 ? "nobody to wait for; setting back " + up + " sail(s) taken in." : "nobody to wait for.";
                Status = up > 0 ? "setting back " + up + " sail(s)" : "nobody to wait for";
                return;
            }
            if (Math.Abs(free.Heel) <= budget.Value)
            {
                // The limit doesn't bind: trims and balance are the First Officer's usual round. Sails are only set
                // higher, to the free plan's hoist (every allowed sail up to its ceiling); none is reefed.
                bool couldRaise = false;
                for (int i = 0; i < sails.Count; i++)
                    couldRaise |= !p.Sails[i].CaptainFurled && free.Steps[i] > p.Sails[i].CurrentStep;
                free = LimitRaises(p, free, raisesOnly: true);
                free.Unconstrained = true;
                lastPlan = free;
                issuedSteps = null;
                LastPlanText = free.Describe(p);
                int raised = Issue(p, sails, free, raisesOnly: true);
                decision = raised > 0
                    ? "within the limit; setting " + string.Join(", ", Enumerable.Range(0, sails.Count).Where(i => free.Steps[i] > p.Sails[i].CurrentStep).Select(i => p.Sails[i].Name + " to " + free.Steps[i] + "/" + SailPlanner.Steps)) + "."
                    : couldRaise ? "within the limit, but more sail would heel her past " + (RaiseMargin * 100).ToString("0", CultureInfo.InvariantCulture) + "% of it."
                    : !mayRaise ? (estimator.Windows < MinRaiseWindows ? "within the limit; no more sail until the stiffness is learned." : "within the limit; no more sail while she settles.")
                    : "within the limit; every sail is as high as it may go"
                      + (raiseHeld.Count > 0 ? " (" + raiseHeld.Count + " held after overshooting)" : "") + ".";
                if (raised == 0 && couldRaise) NoMoreSail();
                if (raised == 0 && mayRaise) recovery.HeldBack();
                Status = raised > 0 ? "shaking out " + raised + " reef(s)"
                    : (smoothHeel > maxHeel ? "full sail, at the limit" : "within the limit")
                      + " (heel " + heelNow + ", limit " + Degrees(maxHeel) + ")";
                return;
            }

            var plan = LimitRaises(p, SailPlanner.Solve(p), raisesOnly: false);
            lastPlan = plan;
            LastPlanText = plan.Describe(p);

            bool presentClose = Math.Abs(present.Heel) <= p.HeelBudget * (1 + HoldOverBudget)
                && (p.YawReference == null || Math.Abs(present.Yaw - p.YawReference.Value) <= p.YawBand * 2);
            bool clearGain = plan.Forward > present.Forward * (1 + SailPlanner.ReplaceFraction);
            // The sails stand as last ordered: the measured heel judges them, not a fresh prediction of the same sails
            // (the model and the sea disagree by tens of percent on the lateens, which would swap reefs every round).
            bool asOrdered = issuedSteps != null && issuedBudget > 0
                && Math.Abs(p.HeelBudget - issuedBudget) <= issuedBudget * ReplanBudgetChange
                && (float.IsNaN(smoothHeel) || smoothHeel <= maxHeel + OverLimitMargin)
                && !(plan.Forward > issuedForward * (1 + SailPlanner.ReplaceFraction));
            for (int i = 0; asOrdered && i < sails.Count; i++)
                asOrdered = issuedSteps.TryGetValue(sails[i].getDefaultIdentifier(), out int st) ? st == p.Sails[i].CurrentStep : p.Sails[i].CaptainFurled;
            if (!SailPlanner.ShouldReplace(p, present, plan) || (presentClose && !clearGain) || asOrdered)
            {
                Status = (plan.Unconstrained ? "within the limit" : "holding the plan") + " (heel " + heelNow + ", limit " + Degrees(maxHeel) + ")";
                CrewDebugLog.Debug("HeelTrim", "Keeping the sails: present " + present.Describe(p) + "; best " + LastPlanText);
                decision = "the limit binds; keeping the sails as they are (a new plan gains too little).";
                NoMoreSail();
                if (mayRaise) recovery.HeldBack();
                return;
            }
            CrewDebugLog.Info("HeelTrim", "New sail plan for " + Degrees(maxHeel) + " (budget "
                + budget.Value.ToString("F0", CultureInfo.InvariantCulture) + ", gusts x" + estimator.GustFactor.ToString("F2", CultureInfo.InvariantCulture)
                + "): " + LastPlanText + "  [was " + present.Describe(p) + "]");
            PlansIssued++;
            decision = "the limit binds; new plan: " + LastPlanText;
            int ordered = Issue(p, sails, plan, raisesOnly: false);
            issuedSteps = new Dictionary<string, int>();
            for (int i = 0; i < sails.Count; i++)
                issuedSteps[sails[i].getDefaultIdentifier()] = plan.Steps[i];
            issuedForward = plan.Forward;
            issuedBudget = p.HeelBudget;
            Status = ordered + pendingRaises.Count == 0 ? "holding the plan (heel " + heelNow + ", limit " + Degrees(maxHeel) + ")"
                : "reefing and trimming for " + Degrees(maxHeel) + (pendingRaises.Count > 0 ? " (setting " + pendingRaises.Count + " sail(s) after)" : "");
            estimator.ResetWindow();
        }

        // ------------------------------------------------------------------ keeping together

        // The flagship's speed and acceleration, smoothed (FlotillaSea smooths the speed).
        private void Accelerating()
        {
            float speed = FlotillaSea.FlagshipSpeed;
            if (!float.IsNaN(lastSpeed))
                acceleration += (speed - lastSpeed - acceleration) / AccelerationSeconds;
            lastSpeed = speed;
        }

        /// <summary>
        /// The planner's drive that holds the pace the followers need, or null when nobody is waited for. Learned from how she
        /// goes under the sails she has; until then the drive she has now, scaled by what the water takes at each speed.
        /// </summary>
        private double? PaceDrive(double present)
        {
            if (!(FlotillaService.PaceWanted is float wanted))
                return null;
            float speed = FlotillaSea.FlagshipSpeed;
            if (keeper != null && mgr.SailsQuiet)
                keeper.Learn(present, speed, acceleration, 0f);
            double? drive = keeper?.DriveFor(wanted, speed);
            if (drive.HasValue || present <= 0 || speed < 0.5f)
                return drive;
            double ratio = keeper != null ? keeper.Drag(wanted) / Math.Max(1e-4f, keeper.Drag(speed)) : (wanted * wanted) / (double)(speed * speed);
            return present * ratio;
        }

        // A follower lags: the plan (under the heel limit, if it binds) eased to the pace's drive, all of it ordered.
        private void KeepPace(SailPlanProblem p, List<ICommonSailActions> sails, SailPlan free, SailPlan present, bool limitBinds, string heelNow)
        {
            var plan = limitBinds ? LimitRaises(p, SailPlanner.Solve(p), raisesOnly: false) : free;
            plan = SailPlanner.Ease(p, plan, paceDrive.Value, keepOne: true);
            lastPlan = plan;
            LastPlanText = plan.Describe(p);
            float wanted = FlotillaService.PaceWanted ?? 0f;
            string who = FlotillaService.WaitedFor ?? "a follower";
            string pace = wanted.ToString("F1", CultureInfo.InvariantCulture) + " m/s";
            bool change = Math.Abs(present.Forward - plan.Forward) > PaceBand * Math.Max(plan.Forward, present.Forward)
                || (limitBinds && !present.Feasible);
            if (!change)
            {
                Status = "keeping pace for " + who + " (" + pace + ")";
                decision = "waiting for " + who + "; the sails already make about " + pace + ".";
                return;
            }
            CrewDebugLog.Info("HeelTrim", "Keeping together: waiting for " + who + " at " + pace + " (drive "
                + paceDrive.Value.ToString("F0", CultureInfo.InvariantCulture) + "): " + LastPlanText + "  [was " + present.Describe(p) + "]");
            PlansIssued++;
            int ordered = Issue(p, sails, plan, raisesOnly: false);
            issuedSteps = new Dictionary<string, int>();
            for (int i = 0; i < sails.Count; i++)
                issuedSteps[sails[i].getDefaultIdentifier()] = plan.Steps[i];
            issuedForward = plan.Forward;
            issuedBudget = p.HeelBudget;
            decision = "waiting for " + who + "; sail for " + pace + ": " + LastPlanText;
            Status = ordered + pendingRaises.Count == 0 ? "keeping pace for " + who + " (" + pace + ")"
                : (plan.Forward < present.Forward ? "taking in sail for " : "setting sail for ") + who + " (" + pace + ")";
        }

        // The plan with no sail lower than it stands now (a sail the Captain furled stays furled).
        private static SailPlan RaisesOnly(SailPlanProblem p, SailPlan plan)
        {
            var steps = (int[])plan.Steps.Clone();
            for (int i = 0; i < steps.Length; i++)
                if (!p.Sails[i].CaptainFurled) steps[i] = Math.Max(steps[i], p.Sails[i].CurrentStep);
            return SailPlanner.Evaluate(p, steps, plan.Options);
        }

        /// <summary>
        /// The plan with at most one sail set higher (the ceilings already allow one step): the raise that adds the most
        /// drive while she stays within <see cref="RaiseMargin"/> of the budget, or none. With
        /// <paramref name="raisesOnly"/>, sails the plan would lower stay where they are.
        /// </summary>
        private static SailPlan LimitRaises(SailPlanProblem p, SailPlan plan, bool raisesOnly)
        {
            int n = p.Sails.Count;
            var baseSteps = (int[])plan.Steps.Clone();
            var raises = new List<int>();
            for (int i = 0; i < n; i++)
            {
                var ps = p.Sails[i];
                if (ps.CaptainFurled) continue;
                if (raisesOnly && baseSteps[i] < ps.CurrentStep) baseSteps[i] = ps.CurrentStep;
                if (baseSteps[i] > ps.CurrentStep)
                {
                    raises.Add(i);
                    baseSteps[i] = ps.CurrentStep;
                }
            }
            if (raises.Count == 0 && !raisesOnly) return plan;
            SailPlan best = SailPlanner.Evaluate(p, baseSteps, plan.Options);
            foreach (int i in raises)
            {
                var steps = (int[])baseSteps.Clone();
                steps[i] = plan.Steps[i];
                var candidate = SailPlanner.Evaluate(p, steps, plan.Options);
                if (Math.Abs(candidate.Heel) <= p.HeelBudget * RaiseMargin && candidate.Forward > best.Forward)
                    best = candidate;
            }
            return best;
        }

        /// <summary>
        /// Sets <paramref name="p"/>'s limits for a heel budget, as the director plans: the budget, and when the
        /// max-forward plan exceeds it, a yaw band about that plan's yaw moment reefed evenly to the same heel (so the
        /// helm stays near its usual balance). Returns the max-forward plan (no limits).
        /// </summary>
        internal static SailPlan Constrain(SailPlanProblem p, double budget)
        {
            p.HeelBudget = budget;
            p.YawReference = null;
            p.YawBand = 0;
            var free = SailPlanner.Solve(new SailPlanProblem { Sails = p.Sails, Occlusion = p.Occlusion });
            if (Math.Abs(free.Heel) <= budget) return free;

            double reef = budget / Math.Abs(free.Heel);
            double side = 0;
            for (int i = 0; i < p.Sails.Count; i++)
                if (free.Options[i] >= 0)
                    side += free.Steps[i] / (double)SailPlanner.Steps * p.Sails[i].Options[free.Options[i]].Side;
            p.YawReference = free.Yaw * reef;
            p.YawBand = Math.Max(BalanceMetres * Math.Abs(side * reef), 1e-3);
            return free;
        }

        // ------------------------------------------------------------------ orders

        /// <summary>Orders the work for <paramref name="plan"/>; returns how many sails were ordered now.</summary>
        private int Issue(SailPlanProblem p, List<ICommonSailActions> sails, SailPlan plan, bool raisesOnly)
        {
            var officer = mgr.FirstOfficer;
            float threshold = FirstOfficerSchedule.TrimNoticeThreshold(officer != null ? officer.Wisdom : 1);
            var now = new List<Order>();
            pendingRaises.Clear();
            int lowering = 0;
            for (int i = 0; i < p.Sails.Count; i++)
            {
                var ps = p.Sails[i];
                var sail = sails[i];
                if (ps.CaptainFurled) continue;
                int to = plan.Steps[i];
                var option = plan.Options[i] >= 0 && plan.Options[i] < ps.Options.Count ? ps.Options[plan.Options[i]] : null;
                // Trims are the plan's only while the limit binds; otherwise the First Officer's own trim round sets them.
                // A sail being struck gets no trim: nobody need walk to a furled sail. One we set again from nothing is sheeted for
                // this course, or it would go up as it was sheeted when it came down.
                var trim = to > 0 && (!plan.Unconstrained || ps.CurrentStep == 0) && !ps.TrimLocked && option?.Tag is SailPlanTrim t && !t.Present
                           && plan.Options[i] != ps.CurrentOption && TrimMoves(sail, t, threshold) ? t : null;
                var order = new Order { Sail = sail, Plan = ps, Step = to != ps.CurrentStep ? to : (int?)null, Trim = trim };
                if (raisesOnly && !(order.Step.HasValue && to > ps.CurrentStep)) continue;
                if (order.Step == null && order.Trim == null) continue;

                if (order.Step.HasValue && to > ps.CurrentStep)
                    pendingRaises.Add(order);   // set sail last
                else
                {
                    now.Add(order);
                    if (order.Step.HasValue) lowering++;
                }
            }

            if (lowering == 0 && pendingRaises.Count > 0)
            {
                now.AddRange(pendingRaises);
                pendingRaises.Clear();
            }
            if (now.Count > 0)
                using (DiagnosticRecorder.BeginOrder(OrderSource.AutoTrim, "First Officer", "Heel limit plan"))
                    foreach (var order in now)
                        Submit(order);
            var lowered = now.FirstOrDefault(o => o.Step.HasValue && o.Step.Value < o.Plan.CurrentStep);
            var raisedNow = now.FirstOrDefault(o => o.Step.HasValue && o.Step.Value > o.Plan.CurrentStep);
            if (lowered != null) Remark("reef", () => RoleWatch.OnAutoTrimReef(lowered.Sail));
            else if (raisedNow != null) Remark("raise", () => RoleWatch.OnAutoTrimRaise(raisedNow.Sail));
            else if (now.Count > 0) RoleWatch.OnAutoTrim();
            return now.Count;
        }

        // A remark of this kind, unless one was made lately.
        private void Remark(string kind, Action say)
        {
            if (remarkedAt.TryGetValue(kind, out float at) && Time.time - at < RemarkSeconds) return;
            remarkedAt[kind] = Time.time;
            say();
        }

        // She'd take more sail but for the heel: said once a run, and only once the stiffness is learned.
        private void NoMoreSail()
        {
            if (saidNoMoreSail || estimator.Windows < MinRaiseWindows) return;
            saidNoMoreSail = true;
            RoleWatch.OnAutoTrimNoMoreSail();
        }

        private void IssuePendingRaises()
        {
            if (pendingRaises.Count == 0) return;
            var board = mgr.Tasks;
            if (board == null) return;
            issued.RemoveAll(t => t.Status == CrewTaskStatus.Finished || !board.Tasks.Contains(t));
            if (issued.Count > 0) return;
            var raises = pendingRaises.ToList();
            pendingRaises.Clear();
            CrewDebugLog.Debug("HeelTrim", "Reefing done; setting " + string.Join(", ", raises.Select(o => o.Plan.Name)) + ".");
            using (DiagnosticRecorder.BeginOrder(OrderSource.AutoTrim, "First Officer", "Heel limit: set sail"))
                foreach (var order in raises)
                    Submit(order);
            Remark("raise", () => RoleWatch.OnAutoTrimRaise(raises[0].Sail));
            Status = "setting " + raises.Count + " sail(s) after reefing";
        }

        // Far enough from the plan's trim for the First Officer to notice (their Wisdom).
        private static bool TrimMoves(ICommonSailActions sail, SailPlanTrim t, float threshold)
        {
            if (t.Lateen.HasValue && sail is SimpleSail lateen)
            {
                var lt = BreathingLateens.Get(lateen.getRealSail());
                var sheet = lateen.getSheetWinch()?.rope;
                if (lt == null || sheet == null) return false;
                var pt = t.Lateen.Value;
                float off = Mathf.Max(Mathf.Abs(sheet.currentLength - pt.Sheet), Mathf.Max(Mathf.Abs(lt.YardPitch - pt.Pitch), Mathf.Abs(lt.SheetEase - pt.Ease)));
                return off > threshold;
            }
            if (t.Sheets == null) return false;
            var winches = sail is SimpleSail s ? new[] { s.getSheetWinch() }
                : sail is DualSheetSail d ? new[] { d.getPortSheetWinch(), d.getStarboardSheetWinch() } : null;
            if (winches == null || winches.Length != t.Sheets.Length) return false;
            float max = 0f;
            for (int k = 0; k < winches.Length; k++)
                if (winches[k]?.rope != null) max = Mathf.Max(max, Mathf.Abs(winches[k].rope.currentLength - t.Sheets[k]));
            return max > threshold;
        }

        private void Submit(Order order)
        {
            var sail = order.Sail;
            var record = mgr.CurrentVesselRecord;
            string id = sail.getDefaultIdentifier();
            if (order.Step.HasValue && order.Step.Value > order.Plan.CurrentStep)
            {
                raisedAt[id] = new Vector2(Time.time, Wind.currentWind.magnitude);
                raisedFrom[id] = order.Plan.CurrentStep;
                raisesInFlight = true;
                recovery.SailSet();
            }
            int priority = TrimTask.PriorityAutoTrim;

            if (order.Step.HasValue)
            {
                var halyard = sail.getHalyardWinch();
                if (halyard?.rope != null)
                    Add(new SailWorkTask(sail, "Heel Limit Halyard", new WinchTarget(halyard, order.Step.Value / (float)SailPlanner.Steps)) { PriorityLevel = priority });
                // Remember where a sail we reef came from; forget it once it is back there.
                var reefed = ReefedFrom();
                if (order.Step.Value < order.Plan.CurrentStep)
                {
                    recovery.Reefed();
                    if (!reefed.ContainsKey(id)) reefed[id] = order.Plan.CurrentStep;
                }
                else if (reefed.TryGetValue(id, out int from) && order.Step.Value >= from)
                    reefed.Remove(id);
                SaveReefed(reefed);
            }

            var trim = order.Trim;
            if (trim == null) return;
            if (trim.Lateen.HasValue && sail is SimpleSail lateen)
            {
                var pt = trim.Lateen.Value;
                var sheet = lateen.getSheetWinch();
                if (sheet?.rope != null)
                    Add(new SailWorkTask(sail, "Heel Limit Sheet", new WinchTarget(sheet, pt.Sheet)) { PriorityLevel = priority });
                var ease = new LateenSetTask(lateen, LateenSetTask.Control.Ease, pt.Ease,
                    UI.KitSailCommandPalette.FormatLateen(LateenSetTask.Control.Ease, pt.Ease)) { PriorityLevel = priority, CommandPrefix = "Heel Limit " };
                if (mgr.AddLateenSetRequest(ease, Issuer)) issued.Add(ease);
                var pitch = new LateenSetTask(lateen, LateenSetTask.Control.Pitch, pt.Pitch,
                    UI.KitSailCommandPalette.FormatLateen(LateenSetTask.Control.Pitch, pt.Pitch)) { PriorityLevel = priority, CommandPrefix = "Heel Limit " };
                if (mgr.AddLateenSetRequest(pitch, Issuer)) issued.Add(pitch);
                return;
            }
            if (trim.Sheets == null) return;
            if (sail is SimpleSail simple && trim.Sheets.Length == 1 && simple.getSheetWinch()?.rope != null)
                Add(new SailWorkTask(sail, "Heel Limit Sheet", new WinchTarget(simple.getSheetWinch(), trim.Sheets[0])) { PriorityLevel = priority });
            else if (sail is DualSheetSail dual && trim.Sheets.Length == 2)
            {
                var port = dual.getPortSheetWinch();
                var star = dual.getStarboardSheetWinch();
                if (port?.rope == null || star?.rope == null) return;
                if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
                    Add(new SailWorkTask(sail, "Heel Limit Square Sheet", new WinchTarget(port, trim.Sheets[0]), new WinchTarget(star, trim.Sheets[1]))
                    { PriorityLevel = priority, RequiresTwoDeckhands = true });
                else
                {
                    Add(new SailWorkTask(sail, "Heel Limit Port Sheet", new WinchTarget(port, trim.Sheets[0])) { PriorityLevel = priority });
                    Add(new SailWorkTask(sail, "Heel Limit Starboard Sheet", new WinchTarget(star, trim.Sheets[1])) { PriorityLevel = priority });
                }
            }
        }

        private void Add(SailWorkTask task)
        {
            if (mgr.SubmitAutoTrimOrder(task, Issuer))
                issued.Add(task);
        }

        private static string Degrees(float d) => d <= 0f ? "off" : d.ToString("0", CultureInfo.InvariantCulture) + "°";
    }
}
