using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// Downtime step D1 (docs/DowntimeApi.md): idle crew roll activities. With no places aboard, Relax walks somewhere
    /// near rest and stands, sits or lies on the deck, and Join walks over to another idle crewman, as before the
    /// rework. Major actions are forced every few seconds, so a couple of minutes shows each of them.
    /// </summary>
    [Scenario("downtime.baseline", "at_sea_crewed", Tags = "downtime", Dirties = true)]
    public sealed class DowntimeBaselineScenario : Scenario
    {
        public override string Description => "Idle crew forced into major downtime roll Relax and Join: they walk, sit or lie on the deck, and pair up; Browse never starts with no places aboard.";
        public override float TimeoutSec => 200f;

        private const float WatchSeconds = 75f;
        private const float RollEverySeconds = 25f;
        // Apart enough that the one before has walked and settled: a partner still walking can't be joined.
        private const float StaggerSeconds = 8f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var watched = new List<Crewman>();
            yield return Gather(s, watched);

            s.Step("forced major downtime");
            var activities = new HashSet<string>();
            var poses = new HashSet<string>();
            var pairs = new HashSet<string>();
            var rolled = new HashSet<string>();
            float start = Time.unscaledTime, nextRoll = start;
            while (Time.unscaledTime - start < WatchSeconds)
            {
                if (Time.unscaledTime >= nextRoll)
                {
                    int forced = (int)TaskKit.Internal("CrewNavigationCoordinator", "ForceMajorDowntime", StaggerSeconds);
                    s.Note("forced at " + (Time.unscaledTime - start).ToString("0") + " s", forced);
                    nextRoll += RollEverySeconds;
                }
                foreach (var line in States())
                {
                    var name = line.Split(':')[0];
                    if (!watched.Any(c => c.Name == name))
                        continue;
                    var parts = line.Substring(name.Length + 1).Split(',').Select(p => p.Trim()).ToList();
                    if (parts.Count < 2)
                        continue;
                    if (parts[0].StartsWith("vc."))
                    {
                        activities.Add(parts[0]);
                        rolled.Add(name);
                    }
                    poses.Add(parts[1].Split(' ')[0]);
                }
                string together = TaskKit.Internal("CrewChats", "Pairs") as string;
                if (!string.IsNullOrEmpty(together))
                    pairs.Add(together);
                yield return s.Seconds(0.5f);
            }

            s.Note("activities seen", activities.ToList());
            s.Note("poses seen", poses.ToList());
            s.Note("pairs seen", pairs.ToList());
            s.Note("states at the end", States());
            s.Check(activities.Contains(DowntimeRules.Relax), "someone relaxes");
            s.Check(!activities.Contains(DowntimeRules.Browse), "nobody browses: there are no places aboard");
            s.Check(poses.Contains("sitting") || poses.Contains("lying"), "someone sits or lies on the deck");
            s.Check(watched.All(c => rolled.Contains(c.Name)), "every watched crewman rolled an activity ("
                + string.Join(", ", watched.Where(c => !rolled.Contains(c.Name)).Select(c => c.Name).ToArray()) + " didn't)");
            s.Note("hips on the deck", TaskKit.Internal("CrewNavigationCoordinator", "DowntimeHips"));
            s.Note("join rolled", activities.Contains(DowntimeRules.Join));

            // Join is a quarter of rolls and needs a partner who has settled: force it once, the way a roll starts it.
            s.Step("join");
            yield return s.WaitUntil(() => States().Where(l => watched.Any(c => l.StartsWith(c.Name + ":"))).All(l => !l.Contains("walking")),
                30f, "everyone has settled");
            Crewman joiner = null;
            foreach (var c in watched)
                if ((bool)TaskKit.Internal("CrewNavigationCoordinator", "ForceDowntimeActivity", c.Id, DowntimeRules.Join))
                {
                    joiner = c;
                    break;
                }
            s.Check(joiner != null, "Join starts for someone with a settled crewmate in reach");
            if (joiner != null)
            {
                s.Note("joiner", joiner.Name);
                yield return s.WaitUntil(() => ((TaskKit.Internal("CrewChats", "Pairs") as string) ?? "").StartsWith(joiner.Name + "+")
                    || ((TaskKit.Internal("CrewChats", "Pairs") as string) ?? "").Contains(", " + joiner.Name + "+"), 30f, joiner.Name + " gets together with their partner");
                s.Note("pairs", TaskKit.Internal("CrewChats", "Pairs"));
            }
        }

        /// <summary>
        /// Downtime needs a rest location, and only crew with one (or work) have a body: brings two or three idle crew
        /// (not the first officer) aboard, resting a few steps apart on one deck so a pair has a way to each other.
        /// </summary>
        internal static IEnumerator Gather(ScenarioContext s, List<Crewman> watched)
        {
            var mgr = s.Mgr;
            s.Step("set up");
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            yield return s.Seconds(3f);
            var idle = mgr.Crew.Where(c => c.CurrentTask == null && c.Role != ShipRole.ChiefOfficer).ToList();
            s.Require(idle.Count >= 2, "two idle crew who aren't the first officer");
            // On the deck most of them are on: from a cabin roof or a raised stern the others may not be able to walk over.
            Vector3 up = Api.CrewStations.CrewBoat ? Api.CrewStations.CrewBoat.up : Vector3.up;
            var bodied = idle.Where(c => Head(c) != null).ToList();
            var anchor = bodied.OrderByDescending(c => bodied.Count(o => Mathf.Abs(Vector3.Dot(Head(o).Value - Head(c).Value, up)) < 0.7f)).FirstOrDefault();
            s.Require(anchor != null, "an idle crewman aboard");
            TaskKit.Internal("CrewChats", "RestHere", anchor.Id);
            var others = idle.Where(c => c != anchor).Take(2).ToList();
            foreach (var c in others)
                s.Note("rests near " + anchor.Name, c.Name + ": " + TaskKit.Internal("CrewChats", "RestNear", c.Id, anchor.Id, 2.5f));
            watched.Add(anchor);
            watched.AddRange(others);
            yield return s.WaitUntil(() => watched.All(c => Head(c) != null && Vector3.Distance(Head(c).Value, Head(anchor).Value) < 4f),
                30f, "the idle crew gather by their rest spots");
            // Settled at the rest spot before anything is forced.
            yield return s.Seconds(2f);
        }

        internal static List<string> States() =>
            ((TaskKit.Internal("CrewNavigationCoordinator", "DowntimeStates") as string) ?? "")
                .Split('\n').Where(l => l.Length > 0).ToList();

        internal static Vector3? Head(Crewman c) => TaskKit.Internal("CrewChats", "Head", c.Id) as Vector3?;
    }
}

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// Downtime step D2 (docs/DowntimeApi.md): the wander radius caps every downtime walk, measured from the rest stand
    /// point. Relax is forced again and again at 2 m and at 0 m, and how far each crewman gets is sampled throughout.
    /// </summary>
    [Scenario("downtime.radius", "at_sea_crewed", Tags = "downtime", Dirties = true)]
    public sealed class DowntimeRadiusScenario : Scenario
    {
        public override string Description => "With a 2 m wander radius, forced Relax walks stay within 2 m of the rest spot (and a path's slack); at 0 m they don't walk at all; back to No Limit they roam further.";
        public override float TimeoutSec => 200f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var watched = new List<Crewman>();
            yield return DowntimeBaselineScenario.Gather(s, watched);
            var who = watched[0];

            foreach (float radius in new[] { 2f, 0f, -1f })
            {
                string label = radius < 0 ? "no limit" : radius.ToString("0") + " m";
                s.Step(label);
                s.Note("radius set", TaskKit.Internal("CrewNavigationCoordinator", "SetWanderRadius", who.Id, radius));
                // Beyond a smaller radius they go back to rest first: measure from there.
                if (radius >= 0f)
                    yield return s.WaitUntil(() => Distance(who) <= radius + DowntimeRules.AtRestTolerance + 0.3f, 20f, "back within " + label);
                float most = 0f;
                for (int roll = 0; roll < 6; roll++)
                {
                    bool started = (bool)TaskKit.Internal("CrewNavigationCoordinator", "ForceDowntimeActivity", who.Id, DowntimeRules.Relax);
                    if (!started)
                        s.Note("relax " + roll, "didn't start");
                    float until = Time.unscaledTime + 7f;
                    while (Time.unscaledTime < until)
                    {
                        most = Mathf.Max(most, Distance(who));
                        yield return s.Seconds(0.25f);
                    }
                }
                s.Note("farthest from rest at " + label, most.ToString("0.00") + " m");
                s.Note("state", DowntimeBaselineScenario.States().FirstOrDefault(l => l.StartsWith(who.Name + ":")));
                // The walking agent may overshoot a step and the NavMesh snap adds a little: 0.3 m of play.
                if (radius >= 2f)
                    s.Check(most <= radius + DowntimeRules.PathSlack + 0.3f, "stays within " + label + " (" + most.ToString("0.00") + " m)");
                else if (radius >= 0f)
                    s.Check(most <= DowntimeRules.AtRestTolerance + 0.3f, "doesn't walk at 0 m (" + most.ToString("0.00") + " m)");
                else
                    s.Check(most > 2.5f, "roams further with no limit (" + most.ToString("0.00") + " m)");
            }
        }

        private static float Distance(Crewman c)
        {
            foreach (var line in ((TaskKit.Internal("CrewNavigationCoordinator", "DistancesFromRest") as string) ?? "").Split('\n'))
                if (line.StartsWith(c.Name + ":") && float.TryParse(line.Substring(c.Name.Length + 1).Trim(),
                        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float d))
                    return d;
            return 0f;
        }
    }
}
