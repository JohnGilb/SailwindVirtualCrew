using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // Lifecycle: teardown and hot reload (docs/ArchitectureReview.md, step 1).

    [Scenario("lifecycle.hot_reload", "at_sea_crewed", Tags = "quick,smoke,lifecycle", Dirties = true)]
    public sealed class HotReload : Scenario
    {
        public override string Description => "With crew at work at sea, hot-reload the staged build twice: teardown leaves no VC_ objects or old components, every patch class applies, and the mod's saved state is identical after each reload.";
        public override float TimeoutSec => 240f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("crew at work");
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            yield return s.Seconds(2f);
            Crewman pilot = mgr.Crew.FirstOrDefault(c => c.Role == ShipRole.Pilot);
            if (pilot != null) mgr.StartPilot(pilot);
            foreach (var sail in mgr.AllSails.Where(x => x.getRealSail() != null && x.getHalyardWinch() != null))
                mgr.AddWorkRequest(new SailWorkTask(sail, "Halyard raise", new WinchTarget(sail.getHalyardWinch(), 0.6f)));
            yield return s.Seconds(3f);
            s.Note("workRequestsBefore", mgr.SailWorkTasks.Count());

            // After the first reload the harness's compiled code (s.Mgr, commands) still points at generation 1,
            // which is torn down, so everything below reads the reload command's own report.
            for (int i = 1; i <= 2; i++)
            {
                s.Step("reload " + i);
                yield return s.Cmd("reload", new { settleSec = 3 });
                var r = (Dictionary<string, object>)s.Last;
                s.Note("reload" + i, r);
                s.Equal(i + 1, System.Convert.ToInt32(r["generation"]), "generation number");
                s.Equal(0, System.Convert.ToInt32(r["leftoverVcObjects"]), "no VC_ objects left by the old generation");
                s.Equal(0, System.Convert.ToInt32(r["leftoverOldComponents"]), "no components of the old generation left");
                var patchFailures = (IList)r["patchFailures"];
                s.Check(patchFailures.Count == 0, "every patch class applied");
                var diffs = ((IList)r["stateDiffs"]).Cast<object>().Select(o => o.ToString()).ToList();
                s.Check(diffs.Count == 0, "saved state identical after reload" + (diffs.Count > 0 ? ": " + string.Join("; ", diffs.Take(5).ToArray()) : ""));
            }
            yield return s.Cmd("screenshot", new { name = "after-reload", target = "BOAT dhow large (30)", distance = 45, elevation = 20, azimuth = 210 });
        }
    }
}
