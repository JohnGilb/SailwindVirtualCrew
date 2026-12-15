using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// Heel-limited trim, phase 5 (docs/HeelLimitedTrim.md, "End-to-end crew scenario"): the First Officer and the crew
    /// keep the heel limit as the wind changes. Auto-trim on, Max heel 5° (the large dhow is stiff), the pilot on a beam reach, the jib furled by
    /// the Captain beforehand:
    /// <list type="bullet">
    /// <item>12 m/s: within the limit, nothing to do;</item>
    /// <item>36 m/s: the stiffness is learned and heel comes under the limit within 3 minutes, reefs before any sail is
    /// set higher, and
    /// steady wind does not keep replanning;</item>
    /// <item>back to 12 m/s: the sails the First Officer reefed go back up to where they were;</item>
    /// <item>36 m/s again, the Captain works one reefed sail's halyard: back at 12 m/s that sail is the Captain's and
    /// stays as it is;</item>
    /// <item>36 m/s once more, the Captain orders the crew to furl a sail the First Officer reefed: back at 12 m/s it stays
    /// furled.</item>
    /// </list>
    /// The jib stays furled throughout. Times are game seconds.
    /// </summary>
    [Scenario("trim.heel_limit_crew", "at_sea_crewed", Tags = "trim,sails,crew", Dirties = true)]
    public sealed class HeelLimitCrewScenario : Scenario
    {
        public override string Description => "Auto-trim with Max heel 5° on the large dhow: the crew reef to the limit when the wind rises from 12 to 36 m/s (reefs first, no churn), set the sails again when it drops, leave a sail the Captain worked and a sail the Captain furled alone.";
        public override float TimeoutSec => 2400f;

        // The large dhow is stiff: full sail heels about 4° at 22 m/s, so a 15° limit would never bind here; 5° is the
        // setting's smallest step.
        private const float MaxHeel = 5f;
        // The First Officer's auto-trim stands down while the game runs fast.
        private const float TimeScale = 1f;
        private const float Light = 12f, Strong = 36f;
        private const float SmoothSeconds = 3f;

        private ScenarioContext s;
        private Rigidbody rb;
        private ICommonSailActions furled;
        private float smooth = float.NaN;
        private float furledMax;

        public override IEnumerator Run(ScenarioContext ctx)
        {
            s = ctx;
            var mgr = s.Mgr;
            bool autoTrim = mgr.FirstOfficerAutoTrimEnabled, standing = mgr.FirstOfficerStandingOrdersEnabled;
            float maxHeel = mgr.FirstOfficerMaxHeelDegrees;
            float prevScale = Time.timeScale;
            bool limitsOff = SailPlanDiagnostics.AutoTrimLimitsOff;
            // The heel limit's planning over many minutes, not the player-facing tune-up (90 s, a quarter per line).
            SailPlanDiagnostics.AutoTrimLimitsOff = true;
            try
            {
                s.Step("crew on deck, pilot on a beam reach, jib furled by the Captain");
                yield return s.Cmd("weather", new { preset = "clear" });
                yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
                rb = GameState.currentBoat.GetComponentInParent<Rigidbody>();
                var sails = mgr.AllSails.Where(x => x.getRealSail() != null && x.getHalyardWinch()?.rope != null).ToList();
                s.Require(sails.Count >= 2, "the vessel has sails with halyards");
                furled = sails.FirstOrDefault(x => x.getSailName().IndexOf("jib", StringComparison.OrdinalIgnoreCase) >= 0)
                         ?? sails.Last();
                s.Note("furledByCaptain", furled.getSailName());
                foreach (var sail in sails) SailPlanDiagnostics.SetHoist(sail, sail == furled ? 0f : 1f);

                if (mgr.ActivePilotTask != null) mgr.StopPilot();
                Crewman pilot = null;
                yield return s.ReadyCrew(ShipRole.Pilot, c => pilot = c);
                s.Require(Command("PostPilot", CommandSource.Harness, pilot), "pilot posted");
                object autopilot = Services.Get("Autopilot");
                yield return s.WaitUntil(() => Services.Read(autopilot, "steeringWheel") as UnityEngine.Object != null, 60f, "the pilot has the wheel");
                float heading = (float)Services.Call(autopilot, "GetCurrentHeading");
                s.Check(Command("SetHeading", CommandSource.Harness, heading), "heading set");
                s.Check(Command("EngageAutopilot", CommandSource.Harness), "autopilot engaged");
                float windFrom = rb.rotation.eulerAngles.y + 90f;

                mgr.SetFirstOfficerStandingOrdersEnabled(false);
                mgr.SetFirstOfficerAutoTrimEnabled(true);
                mgr.SetFirstOfficerMaxHeelDegrees(MaxHeel);
                s.Check(mgr.FirstOfficerMaxHeelDegrees == MaxHeel, "Max heel set to 5°");

                // ---------------------------------------------------------- 12 m/s
                s.Step("12 m/s: within the limit");
                yield return s.Cmd("wind", new { from = windFrom, speed = Light });
                yield return Watch(60f, null);
                s.Note("at12", Status());

                // ---------------------------------------------------------- 36 m/s
                s.Step("36 m/s: learn how she heels, reef to the limit");
                int plans0 = SailPlanDiagnostics.HeelPlansIssued();
                yield return s.Cmd("wind", new { from = windFrom, speed = Strong });
                float stepAt = Time.time;
                float startHeel = 0f, afterMax = 0f;
                bool ordered = false;
                // Reefs first: while the first plan is worked, no sail goes up before the last one has come down.
                var last = sails.ToDictionary(x => x, x => x.getRealSail().currentUnroll);
                float lastDown = float.NegativeInfinity, firstUp = float.PositiveInfinity;
                float underSince = float.NaN, underAt = float.NaN;
                yield return Watch(180f, () =>
                {
                    if (!ordered && SailPlanDiagnostics.HeelPlansIssued() > plans0) ordered = true;
                    if (!ordered) startHeel = Mathf.Max(startHeel, smooth);
                    else afterMax = Mathf.Max(afterMax, smooth);
                    foreach (var sail in sails)
                    {
                        float u = sail.getRealSail().currentUnroll, d = u - last[sail];
                        last[sail] = u;
                        if (!ordered || SailPlanDiagnostics.HeelPlansIssued() > plans0 + 1) continue;
                        if (d < -0.002f) lastDown = Time.time;
                        else if (d > 0.002f) firstUp = Mathf.Min(firstUp, Time.time);
                    }
                    // Under the limit counts only once the crew has orders (the heel takes a while to build).
                    if (ordered && smooth <= MaxHeel + 1f) { if (float.IsNaN(underSince)) underSince = Time.time; }
                    else underSince = float.NaN;
                    if (!float.IsNaN(underSince) && Time.time - underSince >= 10f) { underAt = underSince - stepAt; return true; }
                    return false;
                });
                s.Note("at30", Status());
                s.Note("startHeel", startHeel.ToString("F1", CultureInfo.InvariantCulture));
                s.Check(ordered, "the First Officer ordered a sail plan");
                s.Check(!float.IsNaN(underAt), "heel under the limit within 180 s" + (float.IsNaN(underAt) ? " (" + smooth.ToString("F1", CultureInfo.InvariantCulture) + "° at the end)" : " (" + underAt.ToString("F0", CultureInfo.InvariantCulture) + " s)"));
                s.Note("peakHeel", string.Format(CultureInfo.InvariantCulture, "{0:F1}° before the first order, {1:F1}° after", startHeel, afterMax));
                s.Check(float.IsPositiveInfinity(firstUp) || firstUp >= lastDown,
                    float.IsPositiveInfinity(firstUp) ? "reefs first (nothing set higher)"
                        : string.Format(CultureInfo.InvariantCulture, "reefs first: the first sail went up {0:F0} s after the last came down", firstUp - lastDown));

                s.Step("36 m/s steady: no churn");
                int plans1 = SailPlanDiagnostics.HeelPlansIssued();
                double sum = 0; int n = 0;
                yield return Watch(240f, () => { sum += smooth; n++; return false; });
                int replans = SailPlanDiagnostics.HeelPlansIssued() - plans1;
                s.Note("steady30", Status() + ", replans " + replans + ", mean heel " + (n > 0 ? sum / n : 0).ToString("F1", CultureInfo.InvariantCulture));
                s.Check(replans <= 2, "at most 2 new plans in 4 steady minutes (" + replans + ")");
                s.Check(n > 0 && sum / n <= MaxHeel + 2f, "mean heel within the limit + 2° in steady wind (" + (n > 0 ? sum / n : 0).ToString("F1", CultureInfo.InvariantCulture) + "°)");
                var reefed = SailPlanDiagnostics.HeelReefed();
                s.Note("reefed", reefed.Select(kv => kv.Key + " from " + kv.Value).ToList());
                s.Check(reefed.Count > 0, "the First Officer reefed or struck at least one sail");

                // ---------------------------------------------------------- back to 12 m/s
                s.Step("12 m/s: set the sails again");
                yield return s.Cmd("wind", new { from = windFrom, speed = Light });
                var byId = sails.ToDictionary(x => x.getDefaultIdentifier(), x => x);
                yield return Watch(240f, () => SailPlanDiagnostics.HeelReefed().Count == 0
                                               && reefed.All(kv => !byId.ContainsKey(kv.Key) || Step(byId[kv.Key]) >= kv.Value));
                s.Note("back12", Status());
                foreach (var kv in reefed)
                    if (byId.TryGetValue(kv.Key, out var sail))
                        s.Check(Step(sail) >= kv.Value, sail.getSailName() + ": set again to " + kv.Value + "/4 (" + Step(sail) + "/4)");
                s.Check(SailPlanDiagnostics.HeelReefed().Count == 0, "no sails left on the First Officer's reefed list");

                // ---------------------------------------------------------- the Captain's hands
                s.Step("36 m/s again, then the Captain works a reefed sail's halyard");
                yield return s.Cmd("wind", new { from = windFrom, speed = Strong });
                ICommonSailActions taken = null;
                int takenStep = 0;
                yield return Watch(240f, () =>
                {
                    if (!SailPlanDiagnostics.SailsQuiet()) return false;
                    var now = SailPlanDiagnostics.HeelReefed();
                    taken = sails.FirstOrDefault(x => now.TryGetValue(x.getDefaultIdentifier(), out int from) && Step(x) < from);
                    return taken != null;
                });
                s.Require(taken != null, "a sail reefed again at 36 m/s");
                takenStep = Step(taken);
                s.Note("captainTakes", taken.getSailName() + " at " + takenStep + "/4");
                SailPlanDiagnostics.CaptainWorks(taken.getHalyardWinch());
                yield return s.Cmd("wind", new { from = windFrom, speed = Light });
                int highest = takenStep;
                yield return Watch(150f, () => { highest = Math.Max(highest, Step(taken)); return false; });
                s.Note("after", Status());
                s.Check(highest <= takenStep, taken.getSailName() + ": left at the Captain's " + takenStep + "/4 (highest " + highest + "/4)");
                s.Check(!SailPlanDiagnostics.HeelReefed().ContainsKey(taken.getDefaultIdentifier()), taken.getSailName() + ": off the First Officer's reefed list");

                // ---------------------------------------------------------- the Captain's order to the crew
                s.Step("36 m/s once more, then the Captain orders the crew to furl a reefed sail");
                yield return s.Cmd("wind", new { from = windFrom, speed = Strong });
                ICommonSailActions struck = null;
                yield return Watch(240f, () =>
                {
                    if (!SailPlanDiagnostics.SailsQuiet()) return false;
                    var now = SailPlanDiagnostics.HeelReefed();
                    struck = sails.FirstOrDefault(x => x != taken && now.ContainsKey(x.getDefaultIdentifier()));
                    return struck != null;
                });
                s.Require(struck != null, "another sail reefed at 36 m/s");
                s.Note("captainOrdersFurled", struck.getSailName() + " at " + Step(struck) + "/4");
                mgr.AddWorkRequest(new SailWorkTask(struck, "Halyard Reef", new WinchTarget(struck.getHalyardWinch(), 0f)));
                s.Check(!SailPlanDiagnostics.HeelReefed().ContainsKey(struck.getDefaultIdentifier()), struck.getSailName() + ": off the First Officer's reefed list when ordered furled");
                yield return Watch(60f, () => struck.getRealSail().currentUnroll < 0.05f);
                s.Check(struck.getRealSail().currentUnroll < 0.05f, struck.getSailName() + ": furled by the crew");
                yield return s.Cmd("wind", new { from = windFrom, speed = Light });
                float struckMax = 0f;
                yield return Watch(150f, () => { struckMax = Mathf.Max(struckMax, struck.getRealSail().currentUnroll); return false; });
                s.Note("afterOrder", Status());
                s.Check(struckMax < 0.05f, struck.getSailName() + ": stayed furled (most " + struckMax.ToString("F2", CultureInfo.InvariantCulture) + ")");

                s.Check(furledMax < 0.05f, furled.getSailName() + ": the Captain's furled sail stayed furled (most " + furledMax.ToString("F2", CultureInfo.InvariantCulture) + ")");
                yield return s.Screenshot("sails", new { target = TaskKit.BoatTarget(), distance = 45, elevation = 20, azimuth = 210 });
            }
            finally
            {
                Time.timeScale = prevScale;
                SailPlanDiagnostics.AutoTrimLimitsOff = limitsOff;
                mgr.SetFirstOfficerMaxHeelDegrees(maxHeel);
                mgr.SetFirstOfficerAutoTrimEnabled(autoTrim);
                mgr.SetFirstOfficerStandingOrdersEnabled(standing);
            }
        }

        private static int Step(ICommonSailActions sail) =>
            Mathf.Clamp(Mathf.RoundToInt((sail.getRealSail()?.currentUnroll ?? 0f) * SailPlanner.Steps), 0, SailPlanner.Steps);

        private string Status() => SailPlanDiagnostics.HeelLimit() + "; heel " + smooth.ToString("F1", CultureInfo.InvariantCulture)
                                   + "; hoists " + string.Join("/", s.Mgr.AllSails.Select(x => (x.getRealSail()?.currentUnroll ?? 0f).ToString("F2", CultureInfo.InvariantCulture)).ToArray());

        // Runs the game for up to <paramref name="gameSeconds"/> (sooner when <paramref name="until"/> holds), keeping
        // the smoothed heel and watching the Captain's furled sail every frame.
        private IEnumerator Watch(float gameSeconds, Func<bool> until)
        {
            Time.timeScale = TimeScale;
            float end = Time.time + gameSeconds;
            float realEnd = Time.realtimeSinceStartup + gameSeconds * 4f + 60f;
            while (Time.time < end && Time.realtimeSinceStartup < realEnd)
            {
                yield return null;
                float heel = Mathf.Asin(Mathf.Clamp01(Mathf.Abs(rb.transform.right.y))) * Mathf.Rad2Deg;
                smooth = float.IsNaN(smooth) ? heel : smooth + (heel - smooth) * Mathf.Min(1f, Time.deltaTime / SmoothSeconds);
                furledMax = Mathf.Max(furledMax, furled.getRealSail()?.currentUnroll ?? 0f);
                if (until != null && until()) break;
            }
        }

        private static bool Command(string method, params object[] args)
        {
            Type commands = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.CrewCommands", true);
            MethodInfo m = commands.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).First(x => x.Name == method && x.GetParameters().Length == args.Length);
            return (bool)m.Invoke(null, args);
        }
    }
}
