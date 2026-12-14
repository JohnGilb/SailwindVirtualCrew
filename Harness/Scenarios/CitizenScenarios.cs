using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // A port's citizens (docs/Citizens.md). Internal to the mod, so reached by reflection through CitizenKit.

    internal static class CitizenKit
    {
        public static IDictionary<string, object> Describe() => (IDictionary<string, object>)TaskKit.Internal("Citizens", "Describe");

        public static int Count => (int)Describe()["out"];
        public static int Wanted => (int)Describe()["wanted"];

        public static List<object> People() => ((IEnumerable)H.Get("SailwindVirtualCrew.Citizens.Out")).Cast<object>().ToList();

        public static string Activity(object c) => H.Get(c, "Activity").ToString();
        public static string Doing(object c) => H.Get(c, "Doing").ToString();
        public static float Distance(object c) => (float)H.Get(c, "Distance");
        public static Transform Root(object c) => (Transform)H.Get(H.Get(c, "Body"), "Root");

        /// <summary>Mean and worst milliseconds a frame in Citizens.Tick, from the runtime's own timing.</summary>
        public static IDictionary<string, object> Timing()
        {
            object runtime = H.Get("SailwindVirtualCrew.CrewRuntime.Current");
            foreach (object system in (IEnumerable)H.Get(runtime, "Systems"))
                if (Equals(H.Get(system, "Name"), "Citizens.Tick"))
                    return new Dictionary<string, object> { ["meanMs"] = H.Get(system, "MeanMs"), ["maxMs"] = H.Get(system, "MaxMs") };
            return null;
        }

        public static IEnumerator WaitOut(ScenarioContext s, float hour)
        {
            yield return s.Cmd("time", new { hour = hour, rate = 1f });
            yield return s.WaitUntil(() => Wanted > 0 && Count >= Wanted, 120f, "the port's people out", 1f);
            s.Note("citizens", Describe());
        }
    }

    [Scenario("citizens.town", "goldrock_dhow_moored", Tags = "citizens,quick")]
    public sealed class CitizensTownScenario : Scenario
    {
        public override string Description => "Moored at Gold Rock by day, a dozen or so citizens come out (made from the port's own people, one mesh each, no colliders), and within two minutes they walk, shop, carry crates and talk, at a small cost a frame.";
        public override float TimeoutSec => 420f;

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return CitizenKit.WaitOut(s, 10f);
            var people = CitizenKit.People();
            s.Check(people.Count >= 8, people.Count + " citizens in a busy town");
            s.Check(people.All(c => CitizenKit.Root(c).GetComponentsInChildren<Collider>(true).Length == 0), "nobody has a collider");
            s.Check(people.All(c => CitizenKit.Root(c).GetComponentsInChildren<SkinnedMeshRenderer>().Length == 1), "each is one skinned mesh");
            s.Check(people.Select(c => CitizenKit.Root(c).GetComponentInChildren<SkinnedMeshRenderer>().sharedMesh).Distinct().Count() == people.Count, "no two look the same");

            s.Step("two minutes of a working day");
            var seen = new HashSet<string>();
            var lastAt = new Dictionary<object, Vector3>();
            float worstStep = 0f;
            bool sharedSeat = false;
            float until = Time.unscaledTime + 120f;
            while (Time.unscaledTime < until)
            {
                var now = CitizenKit.People();
                var seated = now.Where(c => (bool)H.Get(H.Get(c, "Body"), "Sitting")).Select(c => (Vector3)H.Get(c, "Position")).ToList();
                if (seated.Where((p, i) => seated.Skip(i + 1).Any(q => (p - q).magnitude < 0.5f)).Any()) sharedSeat = true;
                foreach (var c in now)
                {
                    if (CitizenKit.Doing(c) == "Idle") continue;
                    seen.Add(CitizenKit.Activity(c) + "/" + CitizenKit.Doing(c));
                    var at = (Vector3)H.Get(c, "Position");
                    if (lastAt.TryGetValue(c, out var before)) worstStep = Mathf.Max(worstStep, (at - before).magnitude / Mathf.Max(Time.deltaTime, 0.01f));
                    lastAt[c] = at;
                }
                yield return null;
            }
            s.Note("seen", seen.OrderBy(x => x).ToList());
            foreach (var want in new[] { "Stroll/Walking", "Shop/Busy", "Haul/Lifting", "Chat/Busy" })
                s.Check(seen.Contains(want), want);
            s.Check(worstStep < 6f, "nobody jumps (fastest " + worstStep.ToString("0.0") + " m/s)");
            s.Check(!sharedSeat, "nobody sits in somebody's lap");
            var timing = CitizenKit.Timing();
            s.Note("timing", timing);
            s.Check(timing != null && Convert.ToDouble(timing["meanMs"]) < 0.5, "Citizens.Tick under 0.5 ms a frame");
            s.Note("after", CitizenKit.Describe());
        }
    }

    [Scenario("citizens.leave_and_return", "goldrock_dhow_moored", Tags = "citizens", Dirties = true)]
    public sealed class CitizensLeaveScenario : Scenario
    {
        public override string Description => "Switched off, the citizens and everything of theirs are gone; switched on again they come back, and at night there are fewer of them and nobody shops.";
        public override float TimeoutSec => 420f;

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return CitizenKit.WaitOut(s, 11f);
            int byDay = CitizenKit.Count;
            var enabled = (BepInEx.Configuration.ConfigEntry<bool>)H.Get("SailwindVirtualCrew.Plugin.CitizensEnabled");
            enabled.Value = false;
            yield return s.Seconds(2.5f);
            s.Equal(0, CitizenKit.Count, "citizens when switched off");
            var left = Resources.FindObjectsOfTypeAll<GameObject>().Where(g => g && g.name.StartsWith("VC_Citizen", StringComparison.Ordinal)).Select(g => g.name).Distinct().ToList();
            s.Check(left.Count == 0, "nothing of theirs left" + (left.Count > 0 ? " (" + string.Join(", ", left.ToArray()) + ")" : ""));
            enabled.Value = true;

            yield return CitizenKit.WaitOut(s, 23f);
            yield return s.Seconds(20f);
            s.Check(CitizenKit.Count < byDay, "fewer at night (" + CitizenKit.Count + " against " + byDay + ")");
            s.Check(CitizenKit.People().All(c => CitizenKit.Activity(c) != "Shop"), "nobody at a closed stall");
        }
    }

    [Scenario("citizens.remarks", "goldrock_dhow_moored", Tags = "citizens,speech")]
    public sealed class CitizensRemarksScenario : Scenario
    {
        public override string Description => "Put beside a citizen who is standing about, the player is greeted or remarked upon within half a minute.";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return CitizenKit.WaitOut(s, 10f);
            int before = (int)CitizenKit.Describe()["said"];
            object who = null;
            yield return s.WaitUntil(() => (who = CitizenKit.People().FirstOrDefault(c => CitizenKit.Doing(c) == "Busy" && H.Get(c, "Partner") == null
                && (float)H.Get(c, "Until") > Time.unscaledTime + 8f)) != null, 60f, "someone standing about");
            var root = CitizenKit.Root(who);
            Vector3 at = root.position + root.forward * 2f + Vector3.up * 0.2f;
            yield return s.Cmd("teleport", new { position = new[] { at.x, at.y, at.z }, lookAt = new[] { root.position.x, root.position.y + 1.5f, root.position.z } });
            yield return s.WaitUntil(() => (int)CitizenKit.Describe()["said"] > before, 40f, "someone speaks");
            s.Note("said", CitizenKit.Describe()["lastSaid"]);
            yield return s.Screenshot("remark", new { ui = true });
        }
    }
}
