using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // Commands and events (architecture step 3): player intents go through CrewCommands, and the core's trace
    // records each command with its source, the events it caused, and refusals with their reasons.

    [Scenario("commands.traced", "at_sea_crewed", Tags = "quick,smoke,commands,piloting")]
    public sealed class CommandsAreTraced : Scenario
    {
        public override string Description => "Posting a lookout and a pilot, ordering and engaging the autopilot, a refused firing and standing the pilot down all appear in the trace as commands with their source, followed by the events they caused.";
        public override float TimeoutSec => 120f;

        private static bool Invoke(string method, params object[] args)
        {
            Type commands = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.CrewCommands", true);
            MethodInfo m = commands.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).First(x => x.Name == method && x.GetParameters().Length == args.Length);
            return (bool)m.Invoke(null, args);
        }

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            var source = CommandSource.Harness;
            if (mgr.ActivePilotTask != null) mgr.StopPilot();
            if (mgr.ActiveLookoutTask != null) mgr.StopLookout();
            Crewman pilot = null, lookout = null;
            yield return s.ReadyCrew(ShipRole.Pilot, c => pilot = c);
            yield return s.ReadyCrew(ShipRole.Lookout, c => lookout = c);
            yield return s.Seconds(1f);

            long mark = s.TraceMark();
            s.Step("issue commands");
            s.Check(Invoke("PostLookout", source, lookout), "lookout.post succeeded");
            s.Check(Invoke("PostPilot", source, pilot), "pilot.post succeeded");
            yield return s.Seconds(1f); // the autopilot notices the new pilot and resets the order (by design)
            object ap = Services.Get("Autopilot");
            float heading = (float)Services.Call(ap, "GetCurrentHeading");
            s.Check(Invoke("SetHeading", source, heading), "autopilot.heading succeeded");
            yield return s.WaitUntil(() => Services.Read(ap, "steeringWheel") as UnityEngine.Object != null, 20f, "helm found");
            s.Check(Invoke("EngageAutopilot", source), "autopilot.engage succeeded");
            s.Check(!Invoke("FireCrew", source, (Crewman)null), "crew.fire with nobody is refused");
            yield return s.Seconds(1f);
            s.Check(Invoke("StandDownPilot", source), "pilot.stand_down succeeded");
            yield return s.Seconds(1f);
            s.Check(Invoke("StandDownLookout", source), "lookout.stand_down succeeded");

            s.Step("read the trace");
            var records = s.TraceSince(mark);
            s.Note("trace", records.Select(r => r["seq"] + " " + r["type"] + ": " + r["text"] + (r.ContainsKey("cmd") ? " (cmd " + r["cmd"] + ")" : "")).ToList());

            var all = records.Where(r => Equals(r["type"], "CommandIssued")).ToList();
            var issued = all.Where(r => Equals(Data(r)["Source"], "Harness")).ToList();
            var names = issued.Select(r => (string)Data(r)["Name"]).ToList();
            s.Check(names.SequenceEqual(new[] { "lookout.post", "pilot.post", "autopilot.heading", "autopilot.engage", "crew.fire", "pilot.stand_down", "lookout.stand_down" }),
                "commands in order: " + string.Join(", ", names.ToArray()));
            // With a first officer aboard, the helm is re-manned at once, as a command of its own.
            bool hasFirstOfficer = mgr.Crew.Any(c => c.Role == ShipRole.ChiefOfficer);
            var automatic = all.Where(r => !Equals(Data(r)["Source"], "Harness")).Select(r => Data(r)["Name"] + " [" + Data(r)["Source"] + "]").ToList();
            s.Note("automaticCommands", automatic);
            if (hasFirstOfficer)
                s.Check(automatic.Contains("pilot.post [Crew:first officer]"), "the first officer re-manned the helm, recorded as a Crew:first officer command");

            long Id(string name) => Convert.ToInt64(Data(issued.First(r => Equals(Data(r)["Name"], name)))["CommandId"]);
            bool CausedBy(Dictionary<string, object> r, string name) => r.ContainsKey("cmd") && Convert.ToInt64(r["cmd"]) == Id(name);

            var posts = records.Where(r => Equals(r["type"], "PostChanged")).ToList();
            s.Check(posts.Any(r => CausedBy(r, "lookout.post") && Equals(Data(r)["Post"], "lookout") && Equals(Data(r)["Name"], lookout.Name)),
                "lookout.post caused PostChanged(lookout, " + lookout.Name + ")");
            s.Check(posts.Any(r => CausedBy(r, "pilot.post") && Equals(Data(r)["Post"], "pilot") && Equals(Data(r)["Name"], pilot.Name)),
                "pilot.post caused PostChanged(pilot, " + pilot.Name + ")");
            s.Check(posts.Any(r => CausedBy(r, "pilot.stand_down") && Equals(Data(r)["Post"], "pilot") && Data(r)["CrewId"] == null),
                "pilot.stand_down vacated the helm");

            var orders = records.Where(r => Equals(r["type"], "AutopilotOrderChanged")).ToList();
            s.Check(orders.Any(r => CausedBy(r, "autopilot.heading") && Equals(Data(r)["Mode"], "heading")), "autopilot.heading changed the order to a heading");
            s.Check(orders.Any(r => CausedBy(r, "autopilot.engage") && Equals(Data(r)["Engaged"], true)), "autopilot.engage engaged it");
            // Losing the pilot drops the order on the autopilot's own tick, outside any command.
            s.Check(orders.Any(r => !r.ContainsKey("cmd") && Equals(Data(r)["Engaged"], false)), "the autopilot disengaged by itself once the pilot stood down");

            var rejected = records.Where(r => Equals(r["type"], "CommandRejected")).ToList();
            s.Check(rejected.Count == 1 && Equals(Data(rejected[0])["Name"], "crew.fire") && Equals(Data(rejected[0])["Reason"], "not in the crew"),
                "the refused firing is recorded with its reason");
        }

        private static Dictionary<string, object> Data(Dictionary<string, object> record) => (Dictionary<string, object>)record["data"];
    }
}
