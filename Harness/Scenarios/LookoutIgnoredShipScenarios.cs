using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>The Captain's own ships the lookout is told to ignore (Lookout window, Show Ignored Ships).</summary>
    [Scenario("lookout.ignored_ships", "at_sea_crewed", Tags = "lookout,flotilla", Dirties = true)]
    public sealed class LookoutIgnoredShipsScenario : Scenario
    {
        public override string Description => "One of the Captain's own ships, marked as ignored, is neither reported, called nor rung for, while another ship still is; unmarked in sight she is reported again but not called as new; the mark is saved; and the window lists every owned ship and follows a new name.";
        public override float TimeoutSec => 300f;

        private const string Sail = "bark.lookout.sail";

        private sealed class StandIn : MonoBehaviour
        {
            private void Update() => transform.position += transform.forward * 3f * Time.deltaTime;
        }

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            object ships = Services.Get("LookoutShips");
            SecondShip own = null;
            StandIn trader = null;

            s.Step("a second ship of the Captain's");
            yield return s.Cmd("time", new { hour = 11f });
            yield return SecondShip.Bring(s, "BOAT dhow medium (20)", new Vector3(250f, 0f, 250f), 90f, x => own = x);
            Crewman lookout = null;
            yield return s.ReadyCrew(ShipRole.Lookout, c => lookout = c);
            if (mgr.ActiveLookoutTask != null) mgr.StopLookout();
            yield return null;
            mgr.StartLookout(lookout);
            mgr.Settings.Lookout.RingBellForShips = false;
            TaskKit.Internal("LookoutShips", "ResetForHarness");
            yield return s.Seconds(13f);
            Func<Transform, object> seen = t => Services.Call(ships, "Find", t.GetInstanceID());
            string name = mgr.Vessels.DisplayName(own.Key);
            string given = mgr.Vessels.GetOrCreate(own.Key).friendlyName;
            try
            {
                s.Check(seen(own.Top) != null, "she is in sight (" + name + ")");

                s.Step("ignored");
                mgr.Vessels.SetLookoutIgnored(own.Key, true);
                yield return s.Seconds(3f);
                s.Check(seen(own.Top) == null, "within a sweep the lookout leaves her out");
                s.Check((bool)Services.Call(Services.Read(ships, "_contacts"), "InSight", own.Top.GetInstanceID()), "but keeps track of her");
                long mark = s.TraceMark();
                trader = Trader(200f, 350f);
                yield return s.WaitUntil(() => seen(trader.transform) != null, 8f, "another ship is still sighted");
                yield return s.WaitUntil(() => Said(s, mark, Sail).Any(), 40f, "and called");

                s.Step("the bell");
                mgr.Settings.Lookout.RingBellForShips = true;
                Vector3 home = TaskKit.ActiveTopBoat().position;
                own.Put(home + new Vector3(0f, own.Top.position.y - home.y, 15000f), 90f);
                trader.gameObject.SetActive(false);
                yield return s.Seconds(8f);
                s.Check(!(bool)Services.Call(Services.Read(ships, "_contacts"), "InSight", own.Top.GetInstanceID()), "she is out of sight");
                float rang = BellSound;
                mark = s.TraceMark();
                home = TaskKit.ActiveTopBoat().position;
                own.Put(home + new Vector3(300f, own.Top.position.y - home.y, 200f), 90f);
                float until = Time.time + 15f;
                while (Time.time < until)
                {
                    if (!own.Body.isKinematic) own.Body.velocity = own.Top.forward * 3f;
                    yield return null;
                }
                s.Check((bool)Services.Call(Services.Read(ships, "_contacts"), "InSight", own.Top.GetInstanceID()), "she is back");
                s.Equal(rang, BellSound, "no bell for her");
                s.Equal(0, Said(s, mark, Sail).Count(), "and no call");

                s.Step("unmarked while in sight");
                mark = s.TraceMark();
                mgr.Vessels.SetLookoutIgnored(own.Key, false);
                yield return s.Seconds(6f);
                s.Check(seen(own.Top) != null, "she is reported again");
                s.Equal(rang, BellSound, "with no bell");
                s.Equal(0, Said(s, mark, Sail).Count(), "and not called as new");

                s.Step("saved");
                mgr.Vessels.SetLookoutIgnored(own.Key, true);
                yield return s.Cmd("save");
                yield return s.Seconds(1f);
                string text = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(SandboxRedirect.SandboxPath, "slot" + SaveSlots.currentSlot, "com.zorkinian.virtualcrew.save")));
                int start = text.IndexOf("{\"format\":\"SailwindVirtualCrew\"", StringComparison.Ordinal), end = text.LastIndexOf('}');
                s.Require(start >= 0 && end > start, "the JSON envelope");
                var data = (VirtualCrewSaveData)TaskKit.Internal("ModSaveIO", "FromJson", text.Substring(start, end - start + 1));
                s.Check(data.vessels.TryGetValue(own.Key, out var vessel) && vessel.lookoutIgnored, "her mark is in the save");
                s.Equal(1, data.vessels.Values.Count(v => v.lookoutIgnored), "and nobody else's");

                s.Step("the window");
                var window = Window("LookoutWindow");
                window.GetType().GetField("showIgnoredShipsWindow", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(window, true);
                EveryWindowOpen.SetModLayerVisible(true);
                Services.Call(window, "SetVisible", true);
                yield return s.Seconds(1f);
                var ignored = Window("LookoutIgnoredShipsWindow");
                s.Check(Visible(ignored), "opens with the Lookout window");
                var names = (List<string>)Services.Read(ignored, "_names");
                s.Note("rows", names);
                s.Check(names.Contains(name) && names.Contains(mgr.Vessels.DisplayName(mgr.CurrentVesselKey)), "every ship owned, the one aboard too");
                mgr.Vessels.GetOrCreate(own.Key).friendlyName = "Second Thoughts";
                yield return s.Seconds(2.5f);
                s.Check(((List<string>)Services.Read(ignored, "_names")).Contains("Second Thoughts"), "a new name shows");
                yield return s.Screenshot("window", new { ui = true });
                mgr.StopLookout();
                yield return s.Seconds(1f);
                s.Check(Visible(ignored), "it stays with no lookout posted");
                Services.Call(ignored, "SetVisible", false);
                yield return s.Seconds(0.5f);
                s.Check(!Visible(ignored) && !(bool)Services.Read(window, "showIgnoredShipsWindow"), "its own close button closes it for good");
                Services.Call(window, "SetVisible", false);
            }
            finally
            {
                mgr.Settings.Lookout.RingBellForShips = false;
                mgr.Vessels.SetLookoutIgnored(own.Key, false);
                mgr.Vessels.GetOrCreate(own.Key).friendlyName = given;
                if (trader) UnityEngine.Object.Destroy(trader.gameObject);
            }
        }

        private static MonoBehaviour Window(string type) => Resources.FindObjectsOfTypeAll<MonoBehaviour>().First(b => b.GetType().Name == type && b.GetType().Assembly == typeof(VirtualCrewManager).Assembly);
        private static bool Visible(MonoBehaviour window) => (bool)window.GetType().GetProperty("IsVisible").GetValue(window, null);

        // As Economy Overhaul's traders are: a name, and something to see.
        private static StandIn Trader(float bearing, float metres)
        {
            var go = new GameObject("BOAT medi medium (50) (trader)");
            go.transform.SetParent(Refs.shiftingWorld, false);
            var mast = GameObject.CreatePrimitive(PrimitiveType.Cube);
            UnityEngine.Object.Destroy(mast.GetComponent<Collider>());
            mast.transform.SetParent(go.transform, false);
            mast.transform.localScale = new Vector3(2f, 20f, 12f);
            mast.transform.localPosition = new Vector3(0f, 10f, 0f);
            var at = TaskKit.ActiveTopBoat().position + Quaternion.Euler(0f, bearing, 0f) * Vector3.forward * metres;
            at.y = (float)TaskKit.Internal("DockingSurvey", "SeaNow");
            go.transform.SetPositionAndRotation(at, Quaternion.Euler(0f, 90f, 0f));
            return go.AddComponent<StandIn>();
        }

        private static float BellSound => (float)Services.Read(typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.CrewNavigationCoordinator")
            .GetProperty("Instance", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).GetValue(null, null), "_lastBellSound");

        private static IEnumerable<Dictionary<string, object>> Said(ScenarioContext s, long mark, string reason) =>
            s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke") && r.TryGetValue("data", out var d) && d is Dictionary<string, object> data
                && data.TryGetValue("Reason", out var why) && Equals(why, reason));
    }
}
