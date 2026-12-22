using System.Collections;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// Navigator maps (docs/NavigatorMaps.md): commissioning a chart in conversation, the chart in hand, set out
    /// aboard, kept current by an update, redrawn, a redraw dropped when the chart is picked up, the chart handed back;
    /// and the navigator's fix report.
    /// </summary>
    [Scenario("navigator.maps", "goldrock_dhow_crewed", Tags = "navigation,maps,chatter")]
    public sealed class NavigatorMapsScenario : Scenario
    {
        public override string Description => "Ask the navigator for a chart (answer the questions, frame it), get it in hand, set it out aboard; a new track day is inked by an update task, a redraw rebuilds it, a redraw is dropped (map unchanged) when the chart is picked up, and the chart is handed back. The navigator reports the last fix.";
        public override float TimeoutSec => 420f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("a navigator aboard, awake, with a body");
            yield return s.Cmd("crew", new { action = "wake", role = "Navigator", shift = "AdHoc" });
            if (mgr.Navigator == null)
                yield return s.Cmd("crew", new { action = "add", role = "Navigator", shift = "AdHoc" });
            var nav = mgr.Navigator;
            s.Require(nav != null, "a navigator");
            mgr.CancelBoardTasks<NavigateTask>("scenario setup");
            TaskKit.Internal("CrewChats", "RestByPlayer", nav.Id, 2.5f);
            yield return s.Seconds(4f);
            s.Note("status", NavigatorMapsHarness.Status());
            s.Require(NavigatorMapsHarness.KitAboard(), "a charting kit aboard");

            s.Step("commission a chart");
            string state = NavigatorMapsHarness.OpenDialog();
            s.Check(state.StartsWith("asking kind"), "the navigator asks what the Captain wants first (" + state + ")");
            yield return s.Seconds(1f);
            // A navigation chart, larger paper, islands yes, coastlines, all ports, track yes, all time, no reckoning,
            // keep current, every degree (and no pencil, when that's asked).
            foreach (int answer in new[] { 0, 1, 0, 0, 1, 0, 3, 0, 0, 1, 1 })
            {
                if (state.StartsWith("framing")) break;
                state = NavigatorMapsHarness.Answer(answer);
            }
            s.Check(state.StartsWith("framing"), "every question answered, then framing (" + state + ")");
            yield return s.Seconds(1f);
            yield return s.Screenshot("framing", new { ui = true });
            s.Require(NavigatorMapsHarness.LatestFix(out float lat, out float lon), "the voyage track has a fix");
            state = NavigatorMapsHarness.Frame(lat, lon, 3f, true);
            s.Check(state.StartsWith("asking name"), "framed, the navigator asks whether to name it (" + state + ")");
            yield return s.Seconds(1f);
            yield return s.Screenshot("naming", new { ui = true });
            NavigatorMapsHarness.NameChart("Home waters");
            yield return s.Seconds(1f);
            int id = NavigatorMapsHarness.HeldMapId();
            s.Require(id != 0, "the chart is in the Captain's hand");
            s.Note("map", id);
            s.Check(NavigatorMapsHarness.ChartName(id) == "Home waters", "it goes by its name (" + NavigatorMapsHarness.ChartName(id) + ")");
            s.Check(NavigatorMapsHarness.Fixes(id) > 0, "the chart shows track fixes (" + NavigatorMapsHarness.Fixes(id) + ")");
            s.Check(NavigatorMapsHarness.HasFace(id), "the chart has its drawn face");
            yield return s.Screenshot("in_hand");

            s.Step("set out aboard");
            s.Note("placed", NavigatorMapsHarness.PlaceHeldMap(1.2f, 0.4f));
            yield return s.WaitUntil(() => NavigatorMapsHarness.OnDisplay(id), 10f, "the chart is on display aboard");

            s.Step("an update inks a new day");
            int day = NavigatorMapsHarness.LatestTrackDay() + 1;
            NavigatorMapsHarness.AddTrackDay(day, lat + 0.2f, lon + 0.1f, NavigatorMapsHarness.GameHours());
            int before = NavigatorMapsHarness.Fixes(id);
            s.Check(NavigatorMapsHarness.QueueUpdates() == 1, "one update queued");
            yield return s.WaitUntil(() => NavigatorMapsHarness.Task(id) == null, 90f, "update done", timeScale: 2f);
            s.Note("updateOutcome", NavigatorMapsHarness.LastTaskOutcome(id));
            s.Check(NavigatorMapsHarness.Fixes(id) == before + 1, "the new day is on the chart (" + before + " -> " + NavigatorMapsHarness.Fixes(id) + ")");
            s.Check(NavigatorMapsHarness.HandledThroughDay(id) == day, "handled through the new day");

            s.Step("a redraw");
            s.Check(NavigatorMapsHarness.Redraw(id) == "redraw queued", "redraw queued");
            yield return s.WaitUntil(() => NavigatorMapsHarness.Task(id) == null, 150f, "redraw done", timeScale: 2f);
            s.Check((NavigatorMapsHarness.LastTaskOutcome(id) ?? "").StartsWith("Redraw Completed"), "redraw completed (" + NavigatorMapsHarness.LastTaskOutcome(id) + ")");

            s.Step("picked up mid-redraw: dropped, chart unchanged");
            NavigatorMapsHarness.AddTrackDay(day + 1, lat + 0.3f, lon + 0.2f, NavigatorMapsHarness.GameHours());
            int fixesBefore = NavigatorMapsHarness.Fixes(id);
            NavigatorMapsHarness.Redraw(id);
            yield return s.WaitUntil(() => (NavigatorMapsHarness.Task(id) ?? "").Contains(":Working:"), 60f, "redraw under way", timeScale: 2f);
            s.Check(NavigatorMapsHarness.PickUp(id), "picked the chart up");
            yield return s.WaitUntil(() => NavigatorMapsHarness.Task(id) == null, 10f, "redraw dropped");
            s.Check((NavigatorMapsHarness.LastTaskOutcome(id) ?? "").Contains("Failed"), "redraw failed (" + NavigatorMapsHarness.LastTaskOutcome(id) + ")");
            s.Check(NavigatorMapsHarness.Fixes(id) == fixesBefore, "the chart is as it was");

            s.Step("the navigator reports the last fix");
            yield return s.Seconds(2f);
            string said = NavigatorMapsHarness.SayFix();
            s.Note("fix", said);
            s.Check(said.StartsWith("said:") || said.StartsWith("blocked"), "a fix report (" + said + ")");

            s.Step("a scroll case");
            s.Check(NavigatorMapsHarness.GiveScrollCase() == 0, "none while a chart is in hand");
            NavigatorMapsHarness.PlaceHeldMap(1.2f, 0.4f);
            int box = NavigatorMapsHarness.AskForScrollCase();
            s.Require(box != 0, "a scroll case in hand, asked for in the Charts conversation");
            s.Check(NavigatorMapsHarness.DialogState().StartsWith("closed"), "the conversation ended with the case (" + NavigatorMapsHarness.DialogState() + ")");
            yield return s.Seconds(1f);
            yield return s.Screenshot("scroll_case");
            NavigatorMapsHarness.DropHeld();
            yield return s.Seconds(1f);
            s.Check(NavigatorMapsHarness.PickUp(id), "picked the chart up again");
            s.Check(NavigatorMapsHarness.StowHeld(box) == 0 && NavigatorMapsHarness.ChartsIn(box).Contains(id), "the chart went in the case");
            s.Check(!NavigatorMapsHarness.OnDisplay(id), "a chart in a case is not on display");
            yield return s.Seconds(0.5f);
            s.Check(NavigatorMapsHarness.TakeClosest(box) == id && NavigatorMapsHarness.ChartsIn(box).Length == 0, "the closest chart came out");

            s.Step("hand the chart back");
            s.Check(NavigatorMapsHarness.Return(id) == "returned", "returned");
            yield return s.Seconds(0.5f);
            s.Check(!NavigatorMapsHarness.MapIds().Contains(id), "its record is gone");
        }
    }
}
