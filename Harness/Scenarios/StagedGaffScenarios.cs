using System;
using System.Collections;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// MoreSailwindSails' Topsail Gaffs (sails whose one reef line sheds a ringtail, then a topsail): fitted in place of the
    /// brig's own gaff, read while furled, and the force and lever arm planned at every quarter step against the game's.
    /// </summary>
    [Scenario("trim.staged_gaffs", "at_sea_brig", Tags = "trim,sails,trimlab", Dirties = true)]
    public sealed class StagedGaffScenario : Scenario
    {
        public override string Description => "With MoreSailwindSails: a Topsail Gaff Mk.A and Mk.AR on the brig can be planned from furled, make the force planned at each quarter step, and have halyard pictures of their own.";
        public override float TimeoutSec => 300f;

        private const float WindSpeed = 12f;

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Require(BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("com.august.moresailwindsails"), "MoreSailwindSails is installed");
            var mgr = s.Mgr;
            mgr.SetFirstOfficerAutoTrimEnabled(false);
            mgr.SetFirstOfficerStandingOrdersEnabled(false);
            var rb = GameState.currentBoat.GetComponentInParent<Rigidbody>();
            bool kinematic = rb.isKinematic, forced = Debugger.debugForceKinematicBoat;
            float scale = Time.timeScale;
            try
            {
                rb.velocity = rb.angularVelocity = Vector3.zero;
                rb.isKinematic = true;
                Debugger.debugForceKinematicBoat = true;
                yield return s.Cmd("wind", new { from = rb.transform.eulerAngles.y + 90f, speed = WindSpeed });

                var old = mgr.AllSails.Select(x => x.getRealSail()).FirstOrDefault(x => x != null && x.category == SailCategory.gaff);
                s.Require(old != null, "a gaff aboard to replace");
                var mast = old.GetComponentInParent<Mast>();
                foreach (int prefab in new[] { 408, 409 })
                    yield return Try(s, rb, mast, prefab);
            }
            finally
            {
                Time.timeScale = scale;
                Debugger.debugForceKinematicBoat = forced;
                if (rb) rb.isKinematic = kinematic;
            }
        }

        private static IEnumerator Try(ScenarioContext s, Rigidbody rb, Mast mast, int prefab)
        {
            s.Step("fit sail " + prefab);
            var old = mast.sails.Select(x => x.GetComponent<Sail>()).First(x => x.category == SailCategory.gaff);
            var data = new SaveSailData
            {
                prefabIndex = prefab, mastIndex = mast.orderIndex, installHeight = old.GetCurrentInstallHeight(),
                minAngle = old.minAngle, maxAngle = old.maxAngle, health = 100f, sailColor = old.activeColor,
            };
            mast.DetachSailFromMast(old.gameObject);
            yield return s.Seconds(0.5f);
            mast.LoadSail(data);
            yield return s.Seconds(2f);
            // A scan makes every sail object anew, so the sail is looked up after it.
            var runtime = H.Get("SailwindVirtualCrew.CrewRuntime.Current");
            int scans = (int)H.Get(runtime, "VesselScanCount");
            H.Call(runtime, "RequestVesselScan");
            yield return s.WaitUntil(() => (int)H.Get(runtime, "VesselScanCount") > scans, 15f, "the ship is scanned");
            ICommonSailActions sail = null;
            yield return s.WaitUntil(() => (sail = s.Mgr.AllSails.FirstOrDefault(x => x.getRealSail() != null && x.getRealSail().prefabIndex == prefab)) != null,
                15f, "the crew know the new sail");
            var real = sail.getRealSail();
            string name = real.sailName;
            s.Check(sail.getHalyardWinch()?.rope != null, name + ": a halyard");
            s.Note(name + " stages", TaskKit.Internal("MoreSails", "GaffOf", real).ToString());
            s.Check(Equals(TaskKit.Internal("MoreSails", "GaffOf", real), prefab == 408 ? StagedGaff.Topsail : StagedGaff.Ringtail), name + ": its stages are read");

            s.Step(name + " furled");
            SailPlanDiagnostics.SetHoist(sail, 0f);
            yield return s.Seconds(3f);
            s.Check(real.currentUnroll < 0.01f && real.GetRealSailPower() <= 0f, name + ": furled, and the game's own power reads as none");
            float furled = Push(real, rb);
            var built = SailPlanDiagnostics.BuildNow(furledToo: true);
            var ps = built.Problem.Sails[built.Sails.FindIndex(x => x.getRealSail() == real)];
            s.Note(name + " plan from furled", built.Notes);
            s.Check(ps.Options.Count > 0, name + ": planned while furled (" + ps.Options.Count + " trims)");
            var best = ps.Options.OrderByDescending(o => o.Forward).FirstOrDefault();
            double fromFurled = best?.Forward ?? 0;

            s.Step(name + " set");
            SailPlanDiagnostics.SetHoist(sail, 1f);
            yield return s.Seconds(3f);
            float set = Push(real, rb);
            s.Check(furled > 0f && Math.Abs(furled / set - 1) < 0.1f, name + ": read for putting to sea alike furled and set (" + furled.ToString("F0") + " / " + set.ToString("F0") + ")");
            built = SailPlanDiagnostics.BuildNow();
            ps = built.Problem.Sails[built.Sails.FindIndex(x => x.getRealSail() == real)];
            s.Require(ps.Options.Count > 0, name + ": planned while set");
            best = ps.Options.OrderByDescending(o => o.Forward).First();
            s.Check(Math.Abs(fromFurled / best.Forward - 1) < 0.1, name + ": the same drive planned furled and set (" + fromFurled.ToString("F0") + " / " + best.Forward.ToString("F0") + ")");
            s.Check(best.Stages != null, name + ": planned by stages");
            SailPlanDiagnostics.ApplyTrim(sail, best);

            for (int step = SailPlanner.Steps; step >= 1; step--)
            {
                s.Step(name + " at " + step + "/4");
                float hoist = step / (float)SailPlanner.Steps;
                SailPlanDiagnostics.SetHoist(sail, hoist);
                Time.timeScale = 2f;
                yield return s.Seconds(3f);
                double f = 0, side = 0, arm = 0;
                int n = 0;
                float until = Time.realtimeSinceStartup + 2f;
                while (Time.realtimeSinceStartup < until)
                {
                    if (SailPlanDiagnostics.LiveForce(sail, out double fwd, out double sd, out double heel, out _, out _))
                    {
                        // Live force is per unit hoist.
                        f += fwd * real.currentUnroll; side += sd * real.currentUnroll; arm += heel;
                        n++;
                    }
                    yield return null;
                }
                Time.timeScale = 1f;
                if (!s.Check(n > 0, name + ": live force read")) continue;
                f /= n; side /= n; arm /= n;
                double share = best.ShareAt(step), planF = best.Forward * share, planS = best.Side * share, planArm = best.Stages[step].HeelArm;
                string at = name + " at " + step + "/4: ";
                s.Note(at, string.Format("share {0:F2}, drive {1:F0} planned {2:F0} live, side {3:F0}/{4:F0}, heel arm {5:F2}/{6:F2}", share, planF, f, planS, side, planArm, arm));
                double size = Math.Max(Math.Abs(best.Forward), Math.Abs(best.Side));
                s.Check(Math.Abs(planF - f) < SailPlanFidelityScenario.ForceTolerance * size, at + "drive as planned");
                s.Check(Math.Abs(planS - side) < SailPlanFidelityScenario.ForceTolerance * size, at + "side force as planned");
                s.Check(Math.Abs(planArm - arm) < SailPlanFidelityScenario.ArmTolerance, at + "pushed at the height planned");
                yield return s.Screenshot("sail" + prefab + "-" + step, new { target = TaskKit.BoatTarget(), distance = 40, elevation = 10, azimuth = 270 });
            }

            s.Step(name + " in the crew window");
            var window = UnityEngine.Object.FindObjectsOfType<MonoBehaviour>().First(x => x.GetType().Name == "CrewWindow");
            H.Set(window, "selectedSail", sail);
            EveryWindowOpen.SetModLayerVisible(true);
            H.Call(window, "SetVisible", true);
            yield return s.Seconds(1f);
            yield return s.Screenshot("window" + prefab, new { ui = true });
            H.Call(window, "SetVisible", false);
        }

        private static float Push(Sail sail, Rigidbody rb) =>
            ((Core.Docking.SailPush)TaskKit.Internal("ShipReader", "Alone", sail, rb)).Forward.Max();
    }
}
