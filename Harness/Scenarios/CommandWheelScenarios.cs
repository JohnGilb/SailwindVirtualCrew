using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// The command wheel's outer slices and Reports wheel (docs/CommandWheelExtensions.md) on the large dhow, worked through
    /// the wheel itself with the cursor and button stood in for:
    /// <list type="bullet">
    /// <item>Reports opens its wheel at the cursor, Back returns, and a report is given from it;</item>
    /// <item>looking across the wind, Wear takes her round by the stern and Tack by the bow, whatever the policy;</item>
    /// <item>Take My Heading follows the Changing Tack policy with the Wind Response off.</item>
    /// </list>
    /// </summary>
    [Scenario("wheel.outer_and_reports", "at_sea_crewed", Tags = "wheel,crew,pilot", Dirties = true)]
    public sealed class CommandWheelScenario : Scenario
    {
        public override string Description => "The command wheel's Reports wheel opens, goes back and gives a report; Tack and Wear bring her round their own way, and Take My Heading follows the Changing Tack policy without the Wind Response.";
        public override float TimeoutSec => 1500f;

        private const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const float WindSpeed = 12f, Angle = 60f;

        private ScenarioContext s;
        private object autopilot;
        private Type wheel;
        private Transform hull;

        private float Heading => (float)Services.Call(autopilot, "GetCurrentHeading");
        /// <summary>The bow's angle off the true wind, positive with the wind to starboard.</summary>
        private float Wind => WindAngle(hull.forward);
        private static float WindAngle(Vector3 forward)
        {
            Vector3 wind = global::Wind.currentWind;
            wind.y = 0f;
            return Vector3.SignedAngle(-forward, wind.normalized, Vector3.up);
        }
        /// <summary>The world direction that has the true wind this far off.</summary>
        private static Vector3 Direction(float windAngle)
        {
            Vector3 wind = global::Wind.currentWind;
            wind.y = 0f;
            return -(Quaternion.AngleAxis(-windAngle, Vector3.up) * wind.normalized);
        }

        public override IEnumerator Run(ScenarioContext ctx)
        {
            s = ctx;
            var mgr = s.Mgr;
            wheel = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.UI.CommandWheelController", true);

            s.Step("crew on deck, sails full, pilot sailing with the wind to port");
            yield return s.Cmd("weather", new { preset = "clear" });
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            foreach (var sail in mgr.AllSails.Where(x => x.getRealSail() != null && x.getHalyardWinch()?.rope != null))
                SailPlanDiagnostics.SetHoist(sail, 1f);
            if (mgr.ActivePilotTask != null) mgr.StopPilot();
            Crewman pilot = null;
            yield return s.ReadyCrew(ShipRole.Pilot, c => pilot = c);
            s.Require(Command("PostPilot", CommandSource.Harness, pilot), "pilot posted");
            autopilot = Services.Get("Autopilot");
            hull = (Transform)Services.Call(autopilot, "GetSailInfoBoatTransform");
            yield return s.WaitUntil(() => Services.Read(autopilot, "steeringWheel") as UnityEngine.Object != null, 60f, "the pilot has the wheel");
            mgr.SetFirstOfficerAutoTrimEnabled(true);
            mgr.SetFirstOfficerStandingOrdersEnabled(false);
            mgr.SetPilotWindResponsePoints(0);
            mgr.SetFirstOfficerDestinationWear(false);
            var rb = GameState.currentBoat.GetComponentInParent<Rigidbody>();
            yield return s.Cmd("wind", new { from = rb.rotation.eulerAngles.y - Angle, speed = WindSpeed });
            yield return Settle(-Angle);

            s.Step("the Reports wheel");
            yield return Look(Direction(-Angle));
            yield return Open(true);
            s.Check(!Describe().Contains("wear"), "no tack or wear for a heading on her own side: " + Describe());
            yield return s.Screenshot("wheel-main", new { ui = true });
            string main = Describe();
            s.Require(main.Contains("reports"), "two reports or more on hand: " + main);
            string[] ids = main.Substring(main.IndexOf('[') + 1).TrimEnd(']').Split(',');
            int at = Array.FindIndex(ids, x => x.StartsWith("reports"));
            Vector2 over = Polar(at * 360f / ids.Length, 180f);
            Cursor(over);
            yield return s.Seconds(0.45f);
            yield return s.Screenshot("wheel-filling", new { ui = true });
            yield return s.WaitUntil(() => Describe().Contains("back"), 3f, "the Reports wheel opens");
            yield return s.Seconds(0.3f);
            yield return s.Screenshot("wheel-reports", new { ui = true });
            Cursor(over * 0.5f);
            yield return s.WaitUntil(() => !Describe().Contains("back"), 3f, "Back returns");
            yield return s.Seconds(1.2f);
            s.Check(!Describe().Contains("back"), "and doesn't bounce open again");
            Cursor(Vector2.zero);
            yield return s.Seconds(0.1f);
            Cursor(over);
            yield return s.WaitUntil(() => Describe().Contains("back"), 3f, "leaving and returning opens it");
            long mark = s.TraceMark();
            Cursor(over * 2f); // directly away from Back
            yield return s.Seconds(0.2f);
            yield return Release();
            s.Check(s.TraceSince(mark).Any(r => r.Values.Any(v => v is string t && t.Contains("_report"))), "a report was ordered");

            s.Step("Wear, the policy being to tack");
            yield return Round(ordersWear: true, choose: 1, newSide: 1);
            s.Step("Tack, the policy being to wear");
            mgr.SetFirstOfficerDestinationWear(true);
            yield return Round(ordersWear: false, choose: 0, newSide: -1);
            s.Step("Take My Heading, the policy being to wear");
            yield return Round(ordersWear: true, choose: -1, newSide: 1);
            s.Step("Take My Heading, the policy being to tack");
            mgr.SetFirstOfficerDestinationWear(false);
            yield return Round(ordersWear: false, choose: -1, newSide: -1);
            s.Step("Wear to a heading too near the wind");
            yield return Round(ordersWear: true, choose: 1, newSide: 1, goal: 20f);
            s.Check((bool)Services.Read(autopilot, "holdWindAngle"), "she holds close-hauled by the wind");
        }

        // One order through the wheel and the turn it makes: choose 0 tack, 1 wear, -1 Take My Heading itself.
        private IEnumerator Round(bool ordersWear, int choose, int newSide, float goal = Angle)
        {
            yield return Look(Direction(newSide * goal));
            yield return Open(true);
            s.Require(Describe().Contains("heading(tack|wear)"), "tack and wear are offered: " + Describe());
            Cursor(choose < 0 ? new Vector2(0f, 180f) : new Vector2(choose == 0 ? -60f : 60f, 330f));
            yield return s.Seconds(0.3f);
            yield return s.Screenshot("wheel-" + (choose < 0 ? "heading" : choose == 0 ? "tack" : "wear"), new { ui = true });
            yield return Release();

            float nearest = 180f, furthest = 0f;
            yield return s.WaitUntil(() =>
            {
                float off = Mathf.Abs(Wind);
                nearest = Mathf.Min(nearest, off);
                furthest = Mathf.Max(furthest, off);
                return Wind * newSide > 15f && Mathf.Abs(Wind) < 90f;
            }, 240f, "she comes round", timeScale: 2f);
            s.Note("windAngles", nearest.ToString("0") + " to " + furthest.ToString("0"));
            s.Check(ordersWear ? furthest > 165f : nearest < 8f, ordersWear ? "round by the stern" : "round by the bow");
            yield return s.Seconds(20f);
            s.Check(Wind * newSide > 0f, "and stays on the new side (" + Wind.ToString("0") + ")");
        }

        private IEnumerator Settle(float windAngle)
        {
            s.Check(Command("SetWindAngle", CommandSource.Harness, windAngle), "wind angle ordered");
            s.Check(Command("EngageAutopilot", CommandSource.Harness), "autopilot engaged");
            yield return s.WaitUntil(() => Mathf.Sign(Wind) == Mathf.Sign(windAngle) && Mathf.Abs(Wind) > 30f, 120f, "she settles");
            yield return s.Seconds(20f);
        }

        private IEnumerator Look(Vector3 direction)
        {
            Vector3 at = Camera.main.transform.position + direction * 500f;
            yield return s.Cmd("look", new { at = new object[] { at.x, at.y, at.z } });
            yield return null;
        }

        private IEnumerator Open(bool openView)
        {
            Cursor(Vector2.zero);
            wheel.GetField("HarnessHeld", Any).SetValue(null, true);
            if (openView) wheel.GetField("_sail", Any).SetValue(null, null);
            wheel.GetMethod("Open", Any).Invoke(null, null);
            yield return s.Seconds(0.3f);
            s.Require(Describe().StartsWith("Open"), "the wheel is open: " + Describe());
        }

        private IEnumerator Release()
        {
            wheel.GetField("HarnessHeld", Any).SetValue(null, false);
            yield return null;
            yield return null;
            wheel.GetField("HarnessHeld", Any).SetValue(null, null);
            wheel.GetField("HarnessCursor", Any).SetValue(null, null);
            s.Check(Describe().StartsWith("Idle"), "the wheel closed");
        }

        private void Cursor(Vector2 at) => wheel.GetField("HarnessCursor", Any).SetValue(null, (Vector2?)at);
        private string Describe() => (string)wheel.GetMethod("Describe", Any).Invoke(null, null);
        private static Vector2 Polar(float degrees, float radius) =>
            new Vector2(radius * Mathf.Sin(degrees * Mathf.Deg2Rad), radius * Mathf.Cos(degrees * Mathf.Deg2Rad));

        private static bool Command(string method, params object[] args)
        {
            Type commands = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.CrewCommands", true);
            MethodInfo m = commands.GetMethods(Any).First(x => x.Name == method && x.GetParameters().Length == args.Length);
            return (bool)m.Invoke(null, args);
        }
    }
}
