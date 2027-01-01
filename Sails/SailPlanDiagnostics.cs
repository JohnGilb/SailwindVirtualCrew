using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Public entry points for the harness (which cannot see the mod's internal types) into the heel-limited sail plan
    /// (docs/HeelLimitedTrim.md): build the plan problem for the vessel now, set a sail's hoist or trim instantly, and
    /// read a sail's live force on the same footing as the planner's options.
    /// </summary>
    public static class SailPlanDiagnostics
    {
        public sealed class Built
        {
            public SailPlanProblem Problem;
            public List<ICommonSailActions> Sails;
            public List<string> Notes;
            public string Error;
            public int Evaluations;
            public double Milliseconds;
        }

        /// <summary>Builds the problem for every sail of the current vessel, in one frame. Sails below 1/8 hoist count as the Captain's,
        /// unless <paramref name="furledToo"/> (as when a captain sets sail).</summary>
        public static Built BuildNow(bool furledToo = false)
        {
            var mgr = VirtualCrewManager.Instance;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var b = new SailPlanBuilder(mgr != null ? mgr.AllSails : (IEnumerable<ICommonSailActions>)new ICommonSailActions[0],
                                        furledToo ? _ => false : (System.Func<ICommonSailActions, bool>)SailPlanBuilder.FurledNow).RunToEnd();
            return new Built
            {
                Problem = b.Problem,
                Sails = b.Sails,
                Notes = b.Notes,
                Error = b.Error,
                Evaluations = b.Evaluations,
                Milliseconds = sw.Elapsed.TotalMilliseconds,
            };
        }

        /// <summary>
        /// The heel-limited plan for <paramref name="budget"/> (heeling moment), with the director's limits (budget and
        /// helm-balance band); every sail may go from struck to full hoist. <paramref name="free"/> is the max-forward plan.
        /// </summary>
        public static SailPlan PlanForBudget(Built built, double budget, out SailPlan free)
        {
            var p = built.Problem;
            foreach (var ps in p.Sails)
            {
                if (ps.CaptainFurled) continue;
                ps.MinStep = 0;
                ps.MaxStep = SailPlanner.Steps;
                ps.TrimLocked = false;
            }
            free = HeelTrimDirector.Constrain(p, budget);
            return SailPlanner.Solve(p);
        }

        /// <summary>The max-forward plan with no limits (every sail full, best-forward trims).</summary>
        public static SailPlan FreePlan(Built built) => PlanForBudget(built, double.PositiveInfinity, out _);

        /// <summary>Sets every sail's hoist and trim to <paramref name="plan"/>, at once.</summary>
        public static void ApplyPlan(Built built, SailPlan plan) => ApplyPlan(built, plan, -1f);

        /// <summary>
        /// Sets every sail to <paramref name="plan"/>'s trims; hoists are the plan's, or, with <paramref name="uniform"/>
        /// in 0..1, that share of each sail's planned hoist (the baseline: the same plan reefed evenly).
        /// </summary>
        public static void ApplyPlan(Built built, SailPlan plan, float uniform)
        {
            for (int i = 0; i < built.Sails.Count; i++)
            {
                var sail = built.Sails[i];
                float hoist = plan.Steps[i] / (float)SailPlanner.Steps;
                if (uniform >= 0f) hoist *= uniform;
                SetHoist(sail, hoist);
                int o = plan.Options[i];
                if (hoist > 0f && o >= 0 && o < built.Problem.Sails[i].Options.Count)
                    ApplyTrim(sail, built.Problem.Sails[i].Options[o]);
            }
        }

        /// <summary>Sets the halyard rope so the sail is hoisted to <paramref name="unroll"/> (0..1), at once.</summary>
        public static void SetHoist(ICommonSailActions sail, float unroll)
        {
            var rope = sail?.getHalyardWinch()?.rope;
            if (rope == null) return;
            unroll = Mathf.Clamp01(unroll);
            Set(rope, rope is RopeControllerSailReef reef && reef.reverseReefing ? 1f - unroll : unroll);
        }

        /// <summary>Sets the sail's sheets (and a Breathing Lateens lateen's pitch and ease) to an option's trim, at once.</summary>
        public static bool ApplyTrim(ICommonSailActions sail, SailPlanOption option)
        {
            if (!(option?.Tag is SailPlanTrim trim)) return false;
            if (trim.Lateen.HasValue && sail is SimpleSail lateen)
            {
                var lt = BreathingLateens.Get(lateen.getRealSail());
                var sheet = lateen.getSheetWinch();
                if (lt == null || sheet?.rope == null) return false;
                Set(sheet.rope, trim.Lateen.Value.Sheet);
                lt.YardPitch = trim.Lateen.Value.Pitch;
                lt.SheetEase = trim.Lateen.Value.Ease;
                return true;
            }
            if (trim.Sheets == null) return false;
            if (sail is SimpleSail simple && trim.Sheets.Length == 1 && simple.getSheetWinch()?.rope != null)
            {
                Set(simple.getSheetWinch().rope, trim.Sheets[0]);
                return true;
            }
            if (sail is DualSheetSail dual && trim.Sheets.Length == 2 && dual.getPortSheetWinch()?.rope != null && dual.getStarboardSheetWinch()?.rope != null)
            {
                Set(dual.getPortSheetWinch().rope, trim.Sheets[0]);
                Set(dual.getStarboardSheetWinch().rope, trim.Sheets[1]);
                return true;
            }
            return false;
        }

        // A rope's controller only re-applies its joint limits (or reef) when it is marked changed.
        private static void Set(RopeController rope, float length)
        {
            rope.currentLength = Mathf.Clamp01(length);
            rope.changed = true;
        }

        /// <summary>
        /// Breathing Lateens' sandboxed state for a lateen at a trim point (at the sail's present hoist and wind): forward
        /// and side force, alpha, luff, stall, tack quality and the posed yard's yaw relative to the hull. Null if not BL.
        /// </summary>
        public static string ProbeLateen(ICommonSailActions sail, float sheet, float pitch, float ease, int dip)
        {
            if (!(sail is SimpleSail lateen)) return null;
            var real = lateen.getRealSail();
            var trim = BreathingLateens.Get(real);
            if (trim == null) return null;
            using (var sb = new LateenTrimSolver.Sandbox(real, trim, lateen.getSheetWinch()))
            {
                if (!sb.Ok) return "sandbox: " + sb.Error;
                float fwd = sb.EvaluateAt(new LateenTrimSolver.Point(sheet, pitch, ease, dip), 0f, out float side, out float alpha, out float luff, out float stall, out float tack);
                var rel = Quaternion.Inverse(real.shipRigidbody.transform.rotation) * real.transform.rotation;
                return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "fwd {0:F1} side {1:F1} alpha {2:F1} luff {3:F2} stall {4:F2} tack {5:F2} yardYaw {6:F1}", fwd, side, alpha, luff, stall, tack, rel.eulerAngles.y);
            }
        }

        /// <summary>The heel limit's state: status, learned stiffness, budget now, last plan, sails it reefed ("step|id").</summary>
        public static string HeelLimit()
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null) return "no manager";
            var ht = mgr.HeelTrim;
            var struck = mgr.CurrentVesselRecord?.heelReefedSails;
            return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "max {0:0}, status [{1}], stiffness {2:F0}, budget {3}, owns trim {4}, reefed [{5}], plan: {6}",
                mgr.FirstOfficerMaxHeelDegrees, ht.Status, ht.Stiffness, ht.Budget.HasValue ? ht.Budget.Value.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) : "none",
                ht.OwnsTrim, struck != null ? string.Join(", ", struck.ToArray()) : "", ht.LastPlanText ?? "none");
        }

        /// <summary>New sail plans the heel limit has ordered this session.</summary>
        public static int HeelPlansIssued() => VirtualCrewManager.Instance?.HeelTrim.PlansIssued ?? 0;

        /// <summary>Auto-trim with no 90 s window and no per-invocation reach (long heel-limit scenarios). Restore it after.</summary>
        public static bool AutoTrimLimitsOff
        {
            get => VirtualCrewManager.AutoTrimLimitsOff;
            set => VirtualCrewManager.AutoTrimLimitsOff = value;
        }

        /// <summary>No sail work in hand (the crew's sail tasks all finished).</summary>
        public static bool SailsQuiet() => VirtualCrewManager.Instance?.SailsQuiet ?? true;

        /// <summary>The heel limit's status line (as the First Officer window shows it).</summary>
        public static string HeelStatus() => VirtualCrewManager.Instance?.HeelTrim.Status ?? "no manager";

        /// <summary>The sails the First Officer reefed or struck for the heel limit: identifier → the hoist step it came from.</summary>
        public static Dictionary<string, int> HeelReefed()
        {
            var map = new Dictionary<string, int>();
            var list = VirtualCrewManager.Instance?.CurrentVesselRecord?.heelReefedSails;
            if (list == null) return map;
            foreach (var entry in list)
            {
                int bar = entry?.IndexOf('|') ?? -1;
                if (bar > 0 && int.TryParse(entry.Substring(0, bar), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int step))
                    map[entry.Substring(bar + 1)] = step;
            }
            return map;
        }

        /// <summary>As if the Captain had worked this winch by hand just now (the winch patch's signal).</summary>
        public static void CaptainWorks(GPButtonRopeWinch winch) => HeelTrimDirector.NoteCaptainHands(winch);

        /// <summary>The sail is a lateen Breathing Lateens drives (its force comes from that mod's model).</summary>
        public static bool IsBreathingLateen(ICommonSailActions sail) => BreathingLateens.Handles(sail);

        /// <summary>A short description of an option's controls ("sheets 0.20/0.40", a lateen point).</summary>
        public static string Describe(SailPlanOption option) => option?.Tag?.ToString() ?? "?";

        /// <summary>
        /// The sail's live force, as the planner counts it: forward and heeling side force per unit hoist with the
        /// sail's shadow divided out (ApplyForce's scale, side ×1.5, + to leeward), and the lever arms of its windcenter
        /// about the ship's centre of mass. False when the sail is furled or heavily shadowed.
        /// </summary>
        public static bool LiveForce(ICommonSailActions sail, out double forward, out double side, out double heelArm, out double yawArm,
                                     out float shadow)
        {
            forward = side = heelArm = yawArm = 0;
            shadow = 1f;
            var real = sail?.getRealSail();
            if (real == null || real.shipRigidbody == null || real.currentUnroll < 0.05f) return false;
            var rb = real.shipRigidbody;
            float leeward = Vector3.Dot(real.apparentWind, rb.transform.right) >= 0f ? 1f : -1f;
            float power = real.GetRealSailPower();
            if (real.category == SailCategory.junk) power *= 0.75f;
            if (real.category == SailCategory.gaff) power *= 0.85f;
            shadow = real.GetCurrentShadowMult();
            if (shadow < 0.05f) return false;
            float per = power / (real.currentUnroll * shadow);
            forward = (float)HarmonyLib.AccessTools.Field(typeof(Sail), "unamplifiedForwardForce").GetValue(real) * per;
            side = (float)HarmonyLib.AccessTools.Field(typeof(Sail), "unamplifiedSidewayForce").GetValue(real) * leeward * per * SailPlanBuilder.SideAmplification;
            var r = real.windcenter.position - rb.worldCenterOfMass;
            heelArm = Vector3.Dot(r, rb.transform.up);
            yawArm = Vector3.Dot(r, rb.transform.forward);
            return true;
        }
    }
}
