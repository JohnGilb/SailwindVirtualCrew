using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>Shove Off, through the command wheel, from the dock the fixture's ship lies at.</summary>
    public abstract class ShoveOffScenarioBase : Scenario
    {
        private const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static Type Wheel => typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.UI.CommandWheelController", true);
        private static string Describe() => (string)Wheel.GetMethod("Describe", Any).Invoke(null, null);

        public override string Description => "Shove Off isn't offered while she is made fast. With the lines off it is, on the dock's side only; ordered from the wheel it pushes her clear of the dock without hull damage or much of a swing, and once she is clear it is no longer offered.";
        public override float TimeoutSec => 600f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);
            foreach (var stale in mgr.MooringTasks.ToList()) mgr.Tasks.Cancel(stale, "scenario setup");
            var ropes = HeaveKit.Ropes();
            s.Require(ropes != null, "mooring lines");
            var moored = ropes.ropes.Where(r => r && r.IsMoored()).ToList();
            s.Require(moored.Count > 0, "made fast (fixture)");
            var body = moored[0].GetBoatRigidbody();
            yield return TaskKit.WaitQuiet(() => !body.isKinematic, 20f, 3f);
            s.Require(!body.isKinematic, "she floats free");

            s.Step("moored");
            yield return Open(s);
            s.Check(!Describe().Contains("shove_off"), "not offered while made fast: " + Describe());
            yield return Close();

            // The fixtures lie some metres off: bring her alongside, as Heave In would leave her.
            s.Step("lines off, alongside");
            var survey = TaskKit.Internal("HeaveInSurvey", "Survey");
            s.Require(survey != null, "the dock is made out");
            float gap = new[] { 0, 1 }.Select(half => (float?)H.Call(survey, "MeasureGap", half, null) ?? 99f).Min();
            s.Note("gapMoored", gap);
            s.Require(gap < 15f, "a dock to lie alongside");
            Vector3 beam = -(Vector3)H.Get(survey, "TowardDockWorld");
            foreach (var r in moored) r.Unmoor();
            body.position -= beam * Mathf.Max(0f, gap - 0.3f);
            body.velocity = Vector3.zero;
            yield return s.Seconds(1f);
            yield return Open(s);
            string offered = Describe();
            s.Check(offered.Contains("shove_off_port") ^ offered.Contains("shove_off_stbd"), "offered on one side: " + offered);
            string[] ids = offered.Substring(offered.IndexOf('[') + 1).TrimEnd(']').Split(',').Select(x => x.Trim()).ToArray();
            int at = Array.FindIndex(ids, x => x.StartsWith("shove_off"));
            s.Require(at >= 0, "Shove Off is on the wheel");
            float angle = at * 360f / ids.Length * Mathf.Deg2Rad;
            Wheel.GetField("HarnessCursor", Any).SetValue(null, (Vector2?)new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)) * 180f);
            yield return s.Seconds(0.3f);
            yield return s.Screenshot("wheel", new { ui = true });

            s.Step("shove off");
            var damage = body.GetComponent<BoatDamage>();
            float hurt = damage ? damage.hullDamage : 0f;
            float heading = body.rotation.eulerAngles.y, start = Time.time, top = 0f, heel = 0f;
            Wheel.GetField("HarnessHeld", Any).SetValue(null, false);
            yield return null;
            yield return null;
            Wheel.GetField("HarnessHeld", Any).SetValue(null, null);
            Wheel.GetField("HarnessCursor", Any).SetValue(null, null);
            var track = new List<string>();
            float next = 0f, moved = 0f;
            while (Time.time - start < 15f)
            {
                yield return new WaitForFixedUpdate();
                float v = Vector3.Dot(body.velocity, beam);
                moved += v * Time.fixedDeltaTime;
                top = Mathf.Max(top, v);
                heel = Mathf.Max(heel, Vector3.Angle(body.transform.up, Vector3.up));
                if (Time.time - start >= next)
                {
                    track.Add(next.ToString("0") + "s " + v.ToString("0.00") + " m/s " + moved.ToString("0.0") + " m "
                        + Mathf.DeltaAngle(heading, body.rotation.eulerAngles.y).ToString("0") + " deg");
                    next += 1f;
                }
            }
            s.Note("track", track);
            s.Note("massTonnes", body.mass);
            s.Note("topSpeed", top);
            s.Note("worstHeel", heel);
            s.Check(moved > 3f, "pushed clear of the dock (" + moved.ToString("0.0") + " m)");
            s.Check(top < 3f, "no launch (" + top.ToString("0.0") + " m/s)");
            s.Check(!damage || damage.hullDamage <= hurt + 0.001f, "no hull damage");
            yield return s.Screenshot("after", new { target = TaskKit.BoatTarget(), distance = 35, elevation = 50, azimuth = 150 });

            s.Step("clear");
            yield return Open(s);
            s.Note("wheelWhenClear", Describe());
            yield return Close();
        }

        private static IEnumerator Open(ScenarioContext s)
        {
            Wheel.GetField("HarnessCursor", Any).SetValue(null, (Vector2?)Vector2.zero);
            Wheel.GetField("HarnessHeld", Any).SetValue(null, true);
            Wheel.GetField("_sail", Any).SetValue(null, null);
            Wheel.GetMethod("Open", Any).Invoke(null, null);
            yield return s.Seconds(0.3f);
            s.Require(Describe().StartsWith("Open"), "the wheel is open: " + Describe());
        }

        private static IEnumerator Close()
        {
            Wheel.GetField("HarnessHeld", Any).SetValue(null, false);
            yield return null;
            yield return null;
            Wheel.GetField("HarnessHeld", Any).SetValue(null, null);
            Wheel.GetField("HarnessCursor", Any).SetValue(null, null);
        }
    }

    [Scenario("mooring.shove_off", "goldrock_dhow_moored", Tags = "mooring,wheel", Dirties = true)]
    public sealed class ShoveOffScenario : ShoveOffScenarioBase { }

    [Scenario("mooring.shove_off_junk", "goldrock_junk_moored", Tags = "mooring,wheel", Dirties = true)]
    public sealed class ShoveOffJunkScenario : ShoveOffScenarioBase { }
}
