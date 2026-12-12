using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>Shared pieces for the Heave In scenarios.</summary>
    internal static class HeaveKit
    {
        public static BoatMooringRopes Ropes()
        {
            var top = TaskKit.ActiveTopBoat();
            return top ? top.GetComponent<BoatMooringRopes>() ?? top.GetComponentInChildren<BoatMooringRopes>() : null;
        }

        public static float Length(PickupableBoatMooringRope r) => Mathf.Sqrt(Mathf.Max(0f, r.currentRopeLengthSquared));

        public static Vector3 Fairlead(PickupableBoatMooringRope r) =>
            (Vector3)H.CallStatic("SailwindVirtualCrew.MooringLocator", "GetRopeAnchorWorld", r);

        public static float Run(PickupableBoatMooringRope r) => Vector3.Distance(Fairlead(r), r.transform.position);

        public static void SetLength(PickupableBoatMooringRope r, float length)
        {
            float from = Length(r);
            float delta = length * length - from * from;
            r.ChangeRopeLength(Mathf.Sign(delta) * Mathf.Sqrt(Mathf.Abs(delta)));
        }

        public static string Describe(BoatMooringRopes ropes) =>
            string.Join("; ", ropes.ropes.Where(r => r && r.IsMoored())
                .Select(r => r.name + " L=" + Length(r).ToString("0.00") + " run=" + Run(r).ToString("0.00")
                    + " h=" + (r.transform.position.y - Fairlead(r).y).ToString("0.00")).ToArray());

        public static object Operation() => H.Get("SailwindVirtualCrew.HeaveInOperation.Current");

        public static float? Gap(object op, int half) => op == null ? null : (float?)H.Call(op, "Gap", half);

        public static int TendedCount() => (int)H.Get("SailwindVirtualCrew.MooringLineTender.Count");

        public static List<HeaveInTask> Tasks(VirtualCrewManager mgr) =>
            mgr.Tasks.Tasks.OfType<HeaveInTask>().ToList();

        /// <summary>
        /// Raises (or lowers) the sea by <paramref name="delta"/> metres over <paramref name="seconds"/> of game time, as
        /// a tide does: through Simple Tides' base level when that mod is loaded (it sets the ocean's height every
        /// physics step), else by moving the ocean itself.
        /// </summary>
        public static IEnumerator ShiftSea(float delta, float seconds)
        {
            var tides = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("SimpleTides.Tides", false)).FirstOrDefault(t => t != null);
            var field = tides?.GetField("defaultSeaLevel");
            // The ocean renderer is a Crest type the harness doesn't reference: reach it by reflection.
            var ocean = ((Component)H.Get(RefsDirectory.instance, "oceanRenderer")).transform;
            float start = Time.time, done = 0f;
            while (done < 1f)
            {
                yield return null;
                float next = Mathf.Clamp01((Time.time - start) / Mathf.Max(0.01f, seconds));
                float step = (next - done) * delta;
                done = next;
                if (field != null)
                    field.SetValue(null, (float)field.GetValue(null) + step);
                else
                    ocean.position += Vector3.up * step;
            }
        }

        public static bool SimpleTidesLoaded() =>
            AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetType("SimpleTides.Tides", false) != null);
    }

    [Scenario("mooring.heave_in", "goldrock_dhow_moored", Tags = "mooring,heave", Dirties = true)]
    public sealed class HeaveInScenario : Scenario
    {
        public override string Description => "Docked at Gold Rock with every line paid out 3 m and the dhow pushed 2.5 m off the dock: Heave In (mooring.heave_in) puts a deckhand on each line leading to the dock and the spare deckhands on the other lines, brings both ends of the hull within the target gap without touching, and leaves every line tended. A 1.2 m rise and a 2.4 m fall of the sea follow: the tended lines are lengthened and shortened so the hull floats with the water rather than hanging from the dock or being held down.";
        public override float TimeoutSec => 600f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("deckhands awake");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 4);
            foreach (var stale in mgr.MooringTasks.ToList()) mgr.Tasks.Cancel(stale, "scenario setup");

            var ropes = HeaveKit.Ropes();
            s.Require(ropes != null, "the dhow's mooring lines");
            var moored = ropes.ropes.Where(r => r && r.IsMoored()).ToList();
            s.Require(moored.Count >= 2, "at least two lines made fast (fixture)");
            var body = moored[0].GetBoatRigidbody();
            s.Note("simpleTides", HeaveKit.SimpleTidesLoaded());
            s.Note("linesAtStart", HeaveKit.Describe(ropes));
            s.Note("kinematicAtStart", body.isKinematic);
            yield return TaskKit.WaitQuiet(() => !body.isKinematic, 20f, 3f);
            s.Require(!body.isKinematic, "the dhow floats free");

            s.Step("lines paid out, dhow pushed off");
            foreach (var r in moored) HeaveKit.SetLength(r, HeaveKit.Length(r) + 3f);
            Vector3 cleats = moored.Aggregate(Vector3.zero, (a, r) => a + r.transform.position) / moored.Count;
            Vector3 away = body.position - cleats;
            away.y = 0f;
            away = away.normalized;
            body.position += away * 2.5f;
            body.velocity = Vector3.zero;
            yield return TaskKit.GameSeconds(s, 6f, 20f);
            s.Note("linesPaidOut", HeaveKit.Describe(ropes));
            yield return s.Screenshot("before", new { target = TaskKit.BoatTarget(), distance = 30, elevation = 40, azimuth = 150 });

            s.Step("heave in");
            bool accepted = (bool)TaskKit.Internal("CrewCommands", "HeaveIn", CommandSource.Harness);
            s.Require(accepted, "heave in command accepted");
            var op = HeaveKit.Operation();
            s.Require(op != null, "a heave is under way");
            s.Note("gapStart", new[] { HeaveKit.Gap(op, 0), HeaveKit.Gap(op, 1) });
            var lines = (System.Collections.IEnumerable)H.Get(op, "Lines");
            s.Note("roles", lines.Cast<object>().Select(l => ((PickupableBoatMooringRope)H.Get(l, "Rope")).name + "=" + H.Get(l, "Role")).ToList());
            var tasks = HeaveKit.Tasks(mgr);
            s.Require(tasks.Count > 0, "haul tasks on the board");
            s.Check(!(bool)TaskKit.Internal("CrewCommands", "HeaveIn", CommandSource.Harness), "a second heave in is refused while one is under way");

            yield return s.WaitUntil(() => tasks.All(t => t.AssignedCrewman != null || t.Status == CrewTaskStatus.Finished), 60f, "haul tasks manned", timeScale: 3f);
            var hands = tasks.Where(t => t.AssignedCrewman != null).Select(t => t.AssignedCrewman.Name).Distinct().ToList();
            s.Note("hands", hands);
            // Four deckhands: every moored line gets one, the springs and crossed lines included, not just the hauled ones.
            s.Check(hands.Count >= Math.Min(4, moored.Count), "a deckhand on every line (" + hands.Count + " hands, " + moored.Count + " lines)");
            yield return s.WaitUntil(() => HeaveKit.Tasks(mgr).All(t => t.Status == CrewTaskStatus.Finished) && HeaveKit.Operation() == null,
                260f, "heave finished", timeScale: 3f);

            string outcome = (string)H.Get(op, "Outcome");
            float target = (float)H.Get(op, "TargetGap");
            float? g0 = HeaveKit.Gap(op, 0), g1 = HeaveKit.Gap(op, 1);
            s.Note("outcome", outcome);
            s.Note("gapEnd", new[] { g0, g1 });
            s.Note("linesAfter", HeaveKit.Describe(ropes));
            s.Note("taskResults", tasks.Select(t => t.Label + ": " + t.Result).ToList());
            s.Check(outcome == "alongside", "she came alongside (" + outcome + ")");
            foreach (var g in new[] { g0, g1 })
                if (g.HasValue) s.Check(g.Value <= target + 0.15f, "gap " + g.Value.ToString("0.00") + " m within target " + target.ToString("0.00"));
            s.Check(moored.All(r => r.IsMoored()), "every line still made fast");
            s.Check(HeaveKit.TendedCount() == moored.Count, "every line tended (" + HeaveKit.TendedCount() + ")");
            yield return s.Screenshot("alongside", new { target = TaskKit.BoatTarget(), distance = 30, elevation = 40, azimuth = 150 });

            s.Step("rising tide");
            float y0 = body.position.y;
            var before = moored.ToDictionary(r => r, HeaveKit.Length);
            yield return HeaveKit.ShiftSea(1.2f, 20f);
            yield return TaskKit.GameSeconds(s, 25f, 30f);
            float rise = body.position.y - y0;
            s.Note("rise", rise);
            s.Note("linesHigh", HeaveKit.Describe(ropes));
            s.Check(rise > 0.8f, "she rose with the water (" + rise.ToString("0.00") + " m)");
            s.Check(moored.All(r => HeaveKit.Run(r) <= HeaveKit.Length(r) * 1.1f), "no line straining at high water");
            s.Check(moored.Any(r => Mathf.Abs(HeaveKit.Length(r) - before[r]) > 0.05f), "the lines were tended");

            s.Step("falling tide");
            y0 = body.position.y;
            yield return HeaveKit.ShiftSea(-2.4f, 30f);
            yield return TaskKit.GameSeconds(s, 25f, 30f);
            float fall = y0 - body.position.y;
            s.Note("fall", fall);
            s.Note("linesLow", HeaveKit.Describe(ropes));
            s.Check(fall > 2.0f, "she fell with the water, not hung from the dock (" + fall.ToString("0.00") + " m)");
            s.Check(moored.All(r => HeaveKit.Run(r) <= HeaveKit.Length(r) * 1.1f), "no line straining at low water");
            yield return s.Screenshot("low_water", new { target = TaskKit.BoatTarget(), distance = 30, elevation = 30, azimuth = 150 });

            yield return HeaveKit.ShiftSea(1.2f, 5f);
        }
    }

    [Scenario("mooring.heave_in_surged", "goldrock_dhow_moored", Tags = "mooring,heave", Dirties = true)]
    public sealed class HeaveInSurgedScenario : Scenario
    {
        public override string Description => "Every line paid out 12 m and the dhow moved 12 m along the dock away from her cleats and 2 m off it, so her lines all run along the dock to cleats past one end (as when she ranges on long lines): Heave In warps her back along the dock by those lines, hauls her in once they lead toward it, ends without contact, and leaves no line with loose slack.";
        public override float TimeoutSec => 600f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 4);
            foreach (var stale in mgr.MooringTasks.ToList()) mgr.Tasks.Cancel(stale, "scenario setup");
            var ropes = HeaveKit.Ropes();
            s.Require(ropes != null, "mooring lines");
            var moored = ropes.ropes.Where(r => r && r.IsMoored()).ToList();
            s.Require(moored.Count >= 2, "two lines made fast");
            var body = moored[0].GetBoatRigidbody();
            yield return TaskKit.WaitQuiet(() => !body.isKinematic, 20f, 3f);
            s.Require(!body.isKinematic, "the dhow floats free");

            s.Step("lines paid out, dhow surged along the dock");
            // The dock's axes as the survey sees them alongside.
            var survey = TaskKit.Internal("HeaveInSurvey", "Survey");
            s.Require(survey != null, "the hull surveyed");
            Vector3 along = (Vector3)H.Get(survey, "AlongDockWorld");
            Vector3 toward = (Vector3)H.Get(survey, "TowardDockWorld");
            Vector3 cleats = moored.Aggregate(Vector3.zero, (a, r) => a + r.transform.position) / moored.Count;
            Vector3 fromCleats = body.position - cleats;
            float sign = Mathf.Sign(Vector3.Dot(fromCleats, along));
            foreach (var r in moored) HeaveKit.SetLength(r, Mathf.Min(29f, HeaveKit.Length(r) + 12f));
            body.position += along * sign * 12f - toward * 2f;
            body.velocity = Vector3.zero;
            yield return TaskKit.GameSeconds(s, 6f, 20f);
            s.Note("linesSurged", HeaveKit.Describe(ropes));
            yield return s.Screenshot("surged", new { target = TaskKit.BoatTarget(), distance = 40, elevation = 50, azimuth = 150 });

            s.Step("heave in");
            bool accepted = (bool)TaskKit.Internal("CrewCommands", "HeaveIn", CommandSource.Harness);
            s.Require(accepted, "heave in command accepted");
            var op = HeaveKit.Operation();
            s.Require(op != null, "a heave is under way");
            var lines = ((System.Collections.IEnumerable)H.Get(op, "Lines")).Cast<object>().ToList();
            var roles = lines.Select(l => ((PickupableBoatMooringRope)H.Get(l, "Rope")).name + "=" + H.Get(l, "Role")).ToList();
            s.Note("roles", roles);
            s.Note("gapStart", new[] { HeaveKit.Gap(op, 0), HeaveKit.Gap(op, 1) });
            s.Check(roles.Any(r => r.EndsWith("=Warp")), "lines leading along the dock are warped");
            yield return s.WaitUntil(() => HeaveKit.Operation() == null, 380f, "heave finished", timeScale: 3f);

            string outcome = (string)H.Get(op, "Outcome");
            s.Note("outcome", outcome);
            s.Note("rolesEnd", lines.Select(l => ((PickupableBoatMooringRope)H.Get(l, "Rope")).name + "=" + H.Get(l, "Role") + " (" + H.Get(l, "DoneReason") + ")").ToList());
            s.Note("gapEnd", new[] { HeaveKit.Gap(op, 0), HeaveKit.Gap(op, 1) });
            s.Note("linesAfter", HeaveKit.Describe(ropes));
            s.Check(outcome == "alongside", "she came alongside (" + outcome + ")");
            s.Check(outcome == null || !outcome.StartsWith("she's touching"), "no contact (" + outcome + ")");
            s.Check(moored.All(r => r.IsMoored()), "every line still made fast");
            s.Check(moored.All(r => HeaveKit.Length(r) - HeaveKit.Run(r) <= 0.6f), "no line left with loose slack");
            s.Check(moored.All(r => HeaveKit.Run(r) <= HeaveKit.Length(r) * 1.1f), "no line left straining");
            yield return s.Screenshot("warped", new { target = TaskKit.BoatTarget(), distance = 40, elevation = 50, azimuth = 150 });
        }
    }

    [Scenario("mooring.heave_in_crossed", "goldrock_dhow_moored", Tags = "mooring,heave", Dirties = true)]
    public sealed class HeaveInCrossedScenario : Scenario
    {
        public override string Description => "The dhow's bow and stern lines swapped between cleats so they cross along the hull, paid out and the dhow pushed off: Heave In still sorts every line by its lead (springs held, not fought), ends without contact or error, and no line is left straining.";
        public override float TimeoutSec => 480f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 4);
            foreach (var stale in mgr.MooringTasks.ToList()) mgr.Tasks.Cancel(stale, "scenario setup");
            var ropes = HeaveKit.Ropes();
            s.Require(ropes != null, "mooring lines");
            var moored = ropes.ropes.Where(r => r && r.IsMoored()).ToList();
            s.Require(moored.Count >= 2, "two lines made fast");
            var body = moored[0].GetBoatRigidbody();
            yield return TaskKit.WaitQuiet(() => !body.isKinematic, 20f, 3f);

            s.Step("cross two lines");
            var local = moored.OrderBy(r => body.transform.InverseTransformPoint(HeaveKit.Fairlead(r)).x).ToList();
            var a = local.First();
            var b = local.Last();
            var cleatA = FindCleat(a);
            var cleatB = FindCleat(b);
            s.Require(cleatA && cleatB && cleatA != cleatB, "two distinct cleats");
            a.Unmoor();
            b.Unmoor();
            a.MoorTo(cleatB);
            b.MoorTo(cleatA);
            foreach (var r in moored) HeaveKit.SetLength(r, HeaveKit.Length(r) + 2f);
            Vector3 cleats = moored.Aggregate(Vector3.zero, (acc, r) => acc + r.transform.position) / moored.Count;
            Vector3 away = body.position - cleats;
            away.y = 0f;
            body.position += away.normalized * 2f;
            body.velocity = Vector3.zero;
            yield return TaskKit.GameSeconds(s, 6f, 20f);
            s.Note("linesCrossed", HeaveKit.Describe(ropes));

            s.Step("heave in");
            bool accepted = (bool)TaskKit.Internal("CrewCommands", "HeaveIn", CommandSource.Harness);
            s.Note("accepted", accepted);
            var op = HeaveKit.Operation();
            if (op != null)
            {
                var lines = (System.Collections.IEnumerable)H.Get(op, "Lines");
                s.Note("roles", lines.Cast<object>().Select(l => ((PickupableBoatMooringRope)H.Get(l, "Rope")).name + "=" + H.Get(l, "Role")).ToList());
                yield return s.WaitUntil(() => HeaveKit.Operation() == null, 260f, "heave finished", timeScale: 3f);
                s.Note("outcome", H.Get(op, "Outcome"));
                s.Note("gapEnd", new[] { HeaveKit.Gap(op, 0), HeaveKit.Gap(op, 1) });
                string outcome = (string)H.Get(op, "Outcome");
                s.Check(outcome == null || !outcome.StartsWith("she's touching"), "no contact with the dock (" + outcome + ")");
            }
            s.Note("linesAfter", HeaveKit.Describe(ropes));
            s.Check(moored.All(r => r.IsMoored()), "every line still made fast");
            s.Check(moored.All(r => HeaveKit.Run(r) <= HeaveKit.Length(r) * 1.1f), "no line left straining");
            yield return s.Screenshot("crossed", new { target = TaskKit.BoatTarget(), distance = 30, elevation = 45, azimuth = 150 });
        }

        private static GPButtonDockMooring FindCleat(PickupableBoatMooringRope rope) =>
            UnityEngine.Object.FindObjectsOfType<GPButtonDockMooring>()
                .Where(d => d.spring != null && d.spring.connectedBody == rope.GetBoatRigidbody())
                .OrderBy(d => Vector3.Distance(d.transform.position, rope.transform.position))
                .FirstOrDefault();
    }
}
