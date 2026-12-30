using System.Collections;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// The map of sails and winches keeps up when a mod moves sails to other winches at sea (the Swan after a load), and
    /// a ship whose rigging is as mapped is never scanned again for it.
    /// </summary>
    [Scenario("sails.rig_watch", "at_sea_crewed", Tags = "quick,sails")]
    public sealed class RigWatchScenario : Scenario
    {
        public override string Description => "An order to a winch that has lost its sail's rope gets one rescan, after which orders work; ropes hung again on the same winches get none.";
        public override float TimeoutSec => 120f;

        private static int Count(string field) => (int)H.Get("SailwindVirtualCrew.RigWatch." + field);

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Step("as loaded");
            yield return s.Seconds(5f);
            s.Note("changes since the first scan", Count("Changes"));
            s.Note("checks", Count("Checks"));
            s.Check(Count("Rescans") == 0, "no rescan for an ordinary ship after a load (" + Count("Rescans") + ")");

            s.Step("the ropes hung again on the same winches");
            var sail = s.Mgr.AllSails.First(x => x.getRealSail() != null && x.getHalyardWinch()?.rope != null);
            var real = sail.getRealSail();
            int changes = Count("Changes"), checks = Count("Checks");
            var mast = real.GetComponentInParent<Mast>();
            for (int i = 0; i < 5; i++) mast.UpdateControllerAttachments();
            yield return s.Seconds(3f);
            s.Check(Count("Changes") == changes + 5, "every change is heard");
            s.Check(Count("Checks") == checks + 1, "and checked once (" + (Count("Checks") - checks) + ")");
            s.Check(Count("Rescans") == 0, "with no rescan");

            s.Step("the halyard mapped to a winch that is switched off");
            var winch = sail.getHalyardWinch();
            var off = new GameObject("rig watch test winch");
            off.SetActive(false);
            off.AddComponent<BoxCollider>();
            off.AddComponent<MeshRenderer>(); // the game's buttons need one first
            var dead = off.AddComponent<GPButtonRopeWinch>();
            var field = sail.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                .First(f => f.FieldType == typeof(GPButtonRopeWinch) && ReferenceEquals(f.GetValue(sail), winch));
            field.SetValue(sail, dead);
            H.Call(s.Mgr, "AddWorkRequest", new SailWorkTask(sail, "Rig Watch Halyard", new WinchTarget(dead, 0.5f)));
            yield return s.WaitUntil(() => Count("Rescans") == 1, 5f, "the ship is scanned again");
            Object.Destroy(off);
            var again = s.Mgr.AllSails.FirstOrDefault(x => ReferenceEquals(x.getRealSail(), real));
            s.Require(again != null && ReferenceEquals(again.getHalyardWinch(), winch), "the sail has its own halyard winch");

            s.Step("a halyard order");
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            float target = real.currentUnroll > 0.5f ? 0.25f : 0.75f;
            H.Call(s.Mgr, "AddWorkRequest", new SailWorkTask(again, "Rig Watch Halyard", new WinchTarget(winch, target)));
            yield return s.WaitUntil(() => Mathf.Abs(winch.rope.currentLength - target) < 0.05f, 60f, "the crew work it");
            s.Check(Count("Rescans") == 1, "only one rescan in all");
        }
    }
}
