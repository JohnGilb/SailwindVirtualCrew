using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// Speech balloons on screen: two crewmen talking at once each get a balloon above their head, drawn over the
    /// world; where they'd overlap they slide apart, and each tail still ends at its own speaker's head.
    /// </summary>
    [Scenario("speech.balloons", "at_sea_crewed", Tags = "chatter", Dirties = true)]
    public sealed class BalloonsScenario : Scenario
    {
        public override string Description => "Two speakers at once: two balloons, apart, each above and pointing at its own speaker; close together they slide apart.";
        public override float TimeoutSec => 120f;

        private struct Box
        {
            internal string Name;
            internal float X, Y, W, H, HeadX, HeadY, TipX, TipY;
            internal bool HasTip;
        }

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("set up");
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", true);
            yield return s.WaitUntil(() => (bool)TaskKit.Internal("AnimaleseBank", "IsReady", "light"), 15f, "voice samples loaded");
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            yield return s.Seconds(2f);
            var talkers = mgr.Crew.Where(c => Head(c) != null).ToList();
            // Few crew have a body in a fresh game; bring two idle ones aboard beside one who has.
            if (talkers.Count < 2 && talkers.Count > 0)
            {
                float metres = 1.6f;
                foreach (var c in mgr.Crew.Where(c => c.CurrentTask == null && Head(c) == null).Take(2).ToList())
                {
                    TaskKit.Internal("CrewChats", "RestNear", c.Id, talkers[0].Id, metres);
                    metres += 1.6f;
                }
            }
            yield return s.WaitUntil(() => mgr.Crew.Count(c => Head(c) != null) >= 2, 30f, "two crewmen aboard");

            s.Step("two at once, side by side");
            // The two closest together, seen from a few metres off so both are on screen.
            // (On one deck: a speaker on another deck from the player isn't heard, so shows no balloon.)
            var bodied = mgr.Crew.Where(c => Head(c) != null).ToList();
            var upper = bodied.Where(c => !(bool)TaskKit.Internal("ShipWatch", "OnLowestDeck", c)).ToList();
            var pair = Closest(upper.Count >= 2 ? upper : bodied);
            Vector3 a = Head(pair[0]).Value, b = Head(pair[1]).Value, mid = (a + b) / 2f;
            Vector3 side = Vector3.Cross(Vector3.up, (b - a).sqrMagnitude > 0.01f ? (b - a).normalized : Vector3.forward);
            float back = Mathf.Max(4f, (b - a).magnitude * 1.6f);
            yield return s.Cmd("teleport", new { position = mid + side * back - Vector3.up * 0.3f, lookAt = mid + Vector3.up * 0.3f });
            yield return s.Frames(3);
            s.Note("speakers", pair[0].Name + " and " + pair[1].Name + ", " + (b - a).magnitude.ToString("0.0") + " m apart");
            TaskKit.Internal("ChatterSystem", "ResetGate");
            TaskKit.Internal("ChatterSystem", "SayNow", pair[0].Id, "ack");
            TaskKit.Internal("ChatterSystem", "SayNow", pair[1].Id, "bark.swab");
            yield return s.WaitUntil(() => Boxes().Count(x => x.Name.EndsWith(Clean(pair[0].Name)) || x.Name.EndsWith(Clean(pair[1].Name))) >= 2, 5f, "both balloons show");
            yield return s.Seconds(1.2f);
            CheckBoxes(s, "side by side");
            yield return s.Screenshot("balloons-pair", new { ui = true });

            s.Step("one behind the other");
            // Line the two up from the camera so their heads nearly coincide: the balloons must still come apart.
            Vector3 along = (b - a).sqrMagnitude > 0.01f ? (b - a).normalized : Vector3.forward;
            yield return s.Cmd("teleport", new { position = a - along * 5f - Vector3.up * 1.2f, lookAt = b + Vector3.up * 0.3f });
            yield return s.Frames(3);
            TaskKit.Internal("ChatterSystem", "ResetGate");
            TaskKit.Internal("ChatterSystem", "SayNow", pair[0].Id, "ack");
            TaskKit.Internal("ChatterSystem", "SayNow", pair[1].Id, "ack");
            yield return s.Seconds(1.5f);
            CheckBoxes(s, "lined up");
            yield return s.Screenshot("balloons-lined-up", new { ui = true });
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", false);
        }

        private static void CheckBoxes(ScenarioContext s, string when)
        {
            var boxes = Boxes();
            s.Note("balloons " + when, TaskKit.Internal("ChatterSystem", "Balloons"));
            s.Check(boxes.Count >= 2, when + ": two balloons on screen (" + boxes.Count + ")");
            for (int i = 0; i < boxes.Count; i++)
            {
                var x = boxes[i];
                for (int j = i + 1; j < boxes.Count; j++)
                {
                    var y = boxes[j];
                    bool overlap = Mathf.Min(x.X + x.W / 2, y.X + y.W / 2) > Mathf.Max(x.X - x.W / 2, y.X - y.W / 2)
                                   && Mathf.Min(x.Y + x.H, y.Y + y.H) > Mathf.Max(x.Y, y.Y);
                    s.Check(!overlap, when + ": " + x.Name + " and " + y.Name + " don't overlap");
                }
                s.Check(x.HasTip && Vector2.Distance(new Vector2(x.TipX, x.TipY), new Vector2(x.HeadX, x.HeadY)) < 12f,
                    when + ": " + x.Name + "'s tail ends at its speaker's head");
                // Above the head, unless the head is off the top of the screen and the balloon is held just inside it.
                s.Check(x.Y >= x.HeadY || x.Y + x.H >= ScreenTop - 20f, when + ": " + x.Name + " sits above its speaker's head");
            }
        }

        // "VC_Speech_Ama: 812,540 230x58 head 805,514 tip 806,518"
        private static List<Box> Boxes()
        {
            var list = new List<Box>();
            foreach (var o in (IEnumerable)TaskKit.Internal("ChatterSystem", "Balloons"))
            {
                string line = o.ToString();
                int colon = line.IndexOf(": ");
                var p = line.Substring(colon + 2).Split(' ');
                if (p.Length < 6) continue;
                var xy = p[0].Split(',');
                var wh = p[1].Split('x');
                var head = p[3].Split(',');
                var box = new Box
                {
                    Name = line.Substring(0, colon),
                    X = F(xy[0]), Y = F(xy[1]), W = F(wh[0]), H = F(wh[1]), HeadX = F(head[0]), HeadY = F(head[1]),
                    HasTip = p[5] != "none",
                };
                if (box.HasTip)
                {
                    var tip = p[5].Split(',');
                    box.TipX = F(tip[0]);
                    box.TipY = F(tip[1]);
                }
                list.Add(box);
            }
            return list;
        }

        // The balloon canvas is scaled like a 1080p screen (matching height), so its top is always 1080.
        private const float ScreenTop = 1080f;

        private static float F(string v) => float.Parse(v, CultureInfo.InvariantCulture);

        private static string Clean(string name) => name;

        private static List<Crewman> Closest(List<Crewman> crew)
        {
            float best = float.MaxValue;
            List<Crewman> pick = crew.Take(2).ToList();
            for (int i = 0; i < crew.Count; i++)
                for (int j = i + 1; j < crew.Count; j++)
                {
                    Vector3 delta = Head(crew[i]).Value - Head(crew[j]).Value;
                    float d = delta.magnitude;
                    // Same height (one deck, so the player standing by them hears both), not on the same spot.
                    if (d < best && d > 0.3f && Mathf.Abs(delta.y) < 0.5f) { best = d; pick = new List<Crewman> { crew[i], crew[j] }; }
                }
            return pick;
        }

        private static Vector3? Head(Crewman c) => TaskKit.Internal("CrewChats", "Head", c.Id) as Vector3?;
    }
}
