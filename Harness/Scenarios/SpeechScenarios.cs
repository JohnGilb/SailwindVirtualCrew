using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;

using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>Crew speech (docs/AnimaleseIntegration.md): the voice samples, the lines files, and recruits speaking.</summary>
    [Scenario("speech.recruit_pitch_voiced", "beside_port_trader", Tags = "chatter,hiring")]
    public sealed class RecruitPitchVoicedScenario : Scenario
    {
        public override string Description => "The voice samples and lines files load; a recruit looked at says their pitch (from Lines/recruits.txt) aloud, letter by letter, publishing CrewSpoke; looking back at them soon after shows it without repeating it; a recruit close by but not looked at calls out once (recruit.hail).";

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Step("voices and lines load");
            yield return s.WaitUntil(() => (bool)TaskKit.Internal("AnimaleseBank", "IsReady", "light"), 15f, "the light voice's samples are loaded");
            s.Note("bank", TaskKit.Internal("AnimaleseBank", "Status"));
            // Read by reflection: after a hot reload the core assembly is a new generation, so no cast.
            object lines = TaskKit.Internal("CrewSpeech", "ReloadLines");
            s.Note("lines", lines.GetType().GetMethod("Summary").Invoke(lines, null));
            s.Check((int)lines.GetType().GetProperty("SectionCount").GetValue(lines, null) > 0, "the shipped lines files are read");
            var warnings = (ICollection)lines.GetType().GetProperty("Warnings").GetValue(lines, null);
            s.Check(warnings.Count == 0, "the shipped lines files have no warnings");

            s.Step("recruits come out");
            yield return s.WaitUntil(() => Recruits.ActivePort() != null && Recruits.All().Count > 0, 10f, "recruits out at the nearest port");
            Crewman pick = Recruits.All().First(c => !Recruits.IsWalking(c));
            GameObject body = Recruits.Body(pick);
            s.Require(body != null, pick.Name + " has a body");

            s.Step("look at " + pick.Name);
            long mark = s.TraceMark();
            Vector3 trader = Recruits.Trader().position;
            Vector3 toTrader = trader - body.transform.position;
            toTrader.y = 0f;
            Vector3 stand = body.transform.position + toTrader.normalized * Mathf.Min(1.2f, toTrader.magnitude) + Vector3.up * 1f;
            yield return s.Cmd("teleport", new { position = stand, lookAt = body.transform.position + Vector3.up * 1.4f });
            yield return s.Seconds(0.3f);
            yield return s.Cmd("aim", new { target = H.Path(body.transform) + "/VC_RecruitPointer" });

            yield return s.WaitUntil(() => Spoke(s, mark, pick, "recruit.pitch").Any(), 3f, pick.Name + " says their pitch (CrewSpoke, recruit.pitch)");
            var spoke = Spoke(s, mark, pick, "recruit.pitch").First();
            s.Note("spoke", spoke["text"]);
            string expected = TaskKit.Internal("PortRecruits", "Pitch", pick) as string;
            s.Check(Equals(Data(spoke)["Text"], expected), "the pitch is built from the lines files");
            s.Check(Equals(Data(spoke)["Voiced"], true), "a voice played");

            string early = Progress();
            s.Note("early", early);
            s.Check(early != null && early.Contains("speaking"), "the pitch is still being said a moment in");
            s.Check(early != null && Revealed(early) < Total(early), "only part of the pitch shows so far");
            yield return s.Seconds(0.3f);
            s.Check(Progress() != null && Progress().Contains("audio"), "the voice is playing");
            yield return s.Screenshot("recruit-speaking", new { ui = true });

            yield return s.WaitUntil(() => Progress() == null || !Progress().Contains("speaking"), 15f, "the pitch finishes");
            // Another recruit can wander into view meanwhile and take over the label; look at ours again. They spoke
            // moments ago, so their pitch shows in full straight away.
            yield return s.Cmd("aim", new { target = H.Path(body.transform) + "/VC_RecruitPointer" });
            yield return s.Frames(3);
            string done = Progress();
            s.Note("done", done);
            s.Check(Revealed(done) == Total(done), "the whole pitch shows once said");
            s.Check((Recruits.SpeechShown() ?? "").StartsWith(pick.Name + ":"), "SpeechShown still names the speaker");
            s.Check(pick.Voice != null, pick.Name + " has a voice now (" + pick.Voice?.Describe() + ")");
            // Look up at the label for a picture of it.
            yield return s.Cmd("teleport", new { position = stand, lookAt = body.transform.position + Vector3.up * 2.2f });
            yield return s.Frames(5);
            yield return s.Screenshot("recruit-label", new { ui = true });

            s.Step("look away and back");
            yield return s.Cmd("teleport", new { position = stand + Vector3.up * 30f });
            yield return s.Seconds(0.5f);
            s.Check(Recruits.SpeechShown() == null, "no speech while nobody is looked at");
            long again = s.TraceMark();
            yield return s.Cmd("teleport", new { position = stand, lookAt = body.transform.position + Vector3.up * 1.4f });
            yield return s.Cmd("aim", new { target = H.Path(body.transform) + "/VC_RecruitPointer" });
            yield return s.Seconds(0.5f);
            string back = Progress();
            s.Note("back", back);
            s.Check(back != null && Revealed(back) == Total(back), "the pitch shows in full straight away");
            s.Check(!Spoke(s, again, pick).Any(), "said once, not again so soon");

            s.Step("walk past a recruit without looking");
            // Someone who hasn't spoken yet this visit; stand beside them looking at the sky, so nobody is in view.
            // By id: two recruits can share a name.
            var spokenIds = new HashSet<object>(s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke")).Select(r => Data(r)["CrewId"]));
            // One with a spot 4.5-5.5 m off (pitch range is 4 m, hail range 6) that has a clear view of them; recruits
            // in the trader's office may have none.
            Crewman other = null;
            Vector3 off = Vector3.zero, hailFrom = Vector3.zero;
            foreach (var c in Recruits.All().Where(c => c != pick && !Recruits.IsWalking(c) && !spokenIds.Contains(c.Id)))
                if (TryFindVantage(Recruits.Body(c), Recruits.All().Where(o => o != c).Select(Recruits.Body).Where(b => b != null).ToList(), out off, out hailFrom)) { other = c; break; }
            if (other == null)
                s.Note("hail", "no recruit left who hasn't spoken and can be seen from 5 m; skipped");
            else
            {
                GameObject otherBody = Recruits.Body(other);
                Vector3 feet = otherBody.transform.position;
                Vector3 toward = trader - feet;
                toward.y = 0f;
                Vector3 beside = feet + toward.normalized * Mathf.Min(1.5f, toward.magnitude) + Vector3.up * 1f;

                // Out of view (looking at the sky beside them): they keep quiet.
                long quietMark = s.TraceMark();
                yield return s.Cmd("teleport", new { position = beside, lookAt = beside + Vector3.up * 20f });
                yield return s.Seconds(2f);
                s.Check(!s.TraceSince(quietMark).Any(r => Equals(r["type"], "CrewSpoke") && Equals(Data(r)["Reason"], "recruit.hail")),
                    "nobody calls out to a Captain who can't see them");

                // In view a little way off, but with a wall between: still quiet. Everyone else counts as having
                // called out already, so only they could.
                var hailed = (HashSet<string>)H.Type("SailwindVirtualCrew.PortRecruits")
                    .GetField("_hailed", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null);
                foreach (var o in Recruits.All())
                    if (o != other) hailed.Add(o.Id);
                hailed.Remove(other.Id);
                ((Dictionary<string, float>)H.Type("SailwindVirtualCrew.PortRecruits")
                    .GetField("_spokeAt", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null)).Remove(other.Id);
                Vector3 sideways = Vector3.Cross(Vector3.up, off) * 1.2f; // look a little past them, not at them
                var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                wall.name = "VC_Test_HailWall";
                wall.transform.position = feet + off * 2.5f + Vector3.up * 1.2f;
                wall.transform.rotation = Quaternion.LookRotation(off, Vector3.up);
                wall.transform.localScale = new Vector3(3f, 3f, 0.2f);
                long wallMark = s.TraceMark();
                yield return s.Cmd("teleport", new { position = hailFrom, lookAt = feet + Vector3.up * 1.2f + sideways });
                yield return s.Seconds(2f);
                float camDistance = Vector3.Distance(Camera.main.transform.position, feet + Vector3.up * 1.6f);
                s.Note("hailDistance", camDistance);
                s.Require(camDistance > 4f && camDistance < 6f, "the Captain stands between pitch and hail range (" + camDistance.ToString("F2") + " m)");
                s.Check(!s.TraceSince(wallMark).Any(r => Equals(r["type"], "CrewSpoke") && Equals(Data(r)["Reason"], "recruit.hail") && Equals(Data(r)["CrewId"], other.Id)),
                    other.Name + " doesn't call out through a wall");
                yield return s.Screenshot("hail-wall", new { ui = true });

                // The wall gone, in plain view: they call out.
                long hailMark = s.TraceMark();
                Object.Destroy(wall);
                yield return s.WaitUntil(() => s.TraceSince(hailMark).Any(r => Equals(r["type"], "CrewSpoke") && Equals(Data(r)["Reason"], "recruit.hail")), 3f, other.Name + " calls out once in plain view (recruit.hail)");
                var hail = s.TraceSince(hailMark).First(r => Equals(r["type"], "CrewSpoke") && Equals(Data(r)["Reason"], "recruit.hail"));
                s.Note("hail", hail["text"] + " (id " + Data(hail)["CrewId"] + ")");
                s.Check(!spokenIds.Contains(Data(hail)["CrewId"]), "the one who calls out hadn't spoken this visit");
                yield return s.Seconds(5f);
                s.Check(s.TraceSince(hailMark).Count(r => Equals(r["type"], "CrewSpoke") && Equals(Data(r)["CrewId"], Data(hail)["CrewId"])) == 1, "they call out once, not again");
            }

            s.Step("leave the trader");
            yield return s.Cmd("teleport", new { target = "island 1 A (gold rock)/port dude", offset = new Vector3(0f, 30f, 0f) });
            yield return s.Seconds(0.3f);
        }

        // A spot 4.5-5.5 m from the body, on the floor, with room to stand and nothing solid between it and them, and no
        // other recruit within pitch range (one in view there would say their pitch, which holds back any hail).
        private static bool TryFindVantage(GameObject body, List<GameObject> others, out Vector3 off, out Vector3 eye)
        {
            off = Vector3.zero;
            eye = Vector3.zero;
            if (body == null)
                return false;
            Vector3 feet = body.transform.position;
            var pointer = body.GetComponentInChildren<Collider>(true);
            int mask = pointer != null ? ~(1 << pointer.gameObject.layer) : ~0;
            foreach (float distance in new[] { 4.6f, 5f })
                for (int deg = 0; deg < 360; deg += 15)
                {
                    off = Quaternion.Euler(0f, deg, 0f) * Vector3.forward;
                    eye = feet + off * distance + Vector3.up * 1.6f;
                    if (!Physics.Raycast(eye, Vector3.down, out var floor, 2.5f, mask, QueryTriggerInteraction.Ignore)
                        || Mathf.Abs(floor.point.y - feet.y) > 0.6f)
                        continue;
                    if (Physics.CheckCapsule(floor.point + Vector3.up * 0.4f, floor.point + Vector3.up * 1.7f, 0.25f, mask, QueryTriggerInteraction.Ignore))
                        continue;
                    if (Physics.Linecast(eye, feet + Vector3.up * 1.4f, out var hit, mask, QueryTriggerInteraction.Ignore)
                        && !hit.collider.transform.IsChildOf(body.transform))
                        continue;
                    Vector3 standEye = floor.point + Vector3.up * 1.6f;
                    if (others.Any(o => (o.transform.position + Vector3.up * 1.6f - standEye).magnitude < 4.5f))
                        continue;
                    eye = standEye;
                    return true;
                }
            return false;
        }

        private static string Progress() => TaskKit.Internal("PortRecruits", "SpeechProgress") as string;
        private static int Revealed(string p) => int.Parse(p.Split('/')[0]);
        private static int Total(string p) => int.Parse(p.Split('/')[1].Split(' ')[0]);

        private static IEnumerable<Dictionary<string, object>> Spoke(ScenarioContext s, long mark, Crewman c, string reason = null) =>
            s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke") && Equals(Data(r)["Name"], c.Name) && (reason == null || Equals(Data(r)["Reason"], reason)));

        private static Dictionary<string, object> Data(Dictionary<string, object> r) =>
            r.TryGetValue("data", out var d) ? d as Dictionary<string, object> ?? new Dictionary<string, object>() : new Dictionary<string, object>();
    }
    [Scenario("speech.bark_on_work", "at_sea_crewed", Tags = "quick,chatter")]
    public sealed class BarkOnWorkScenario : Scenario
    {
        public override string Description => "A deckhand starting halyard work says a line from the matching section in a balloon over their head (CrewSpoke, voiced); further lines join it below the older ones, and as each fades the balloon shrinks round the rest until none are left.";
        public override float TimeoutSec => 120f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("set up");
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", true);
            // Earlier scenarios on this fixture may have barked (family cooldowns are 5 minutes): start clean.
            TaskKit.Internal("ChatterSystem", "ResetGate");
            yield return s.WaitUntil(() => (bool)TaskKit.Internal("AnimaleseBank", "IsReady", "light"), 15f, "voice samples loaded");
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            yield return s.Seconds(2f);
            var sail = mgr.AllSails.FirstOrDefault(x => x.getRealSail() != null && x.getHalyardWinch() != null && x.getHalyardWinch().rope != null);
            s.Require(sail != null, "a sail with a halyard");
            var halyard = sail.getHalyardWinch();
            float now = halyard.rope.currentLength;
            bool raise = now < 0.5f;
            string expected = raise ? "bark.sail.raise" : "bark.sail.reef";
            s.Note("halyard", sail.getSailName() + " at " + now.ToString("F2") + ", " + (raise ? "raising" : "reefing"));

            s.Step("issue the work");
            long mark = s.TraceMark();
            mgr.AddWorkRequest(new SailWorkTask(sail, raise ? "Halyard raise" : "Halyard reef", new WinchTarget(halyard, raise ? 0.9f : 0.1f)));
            yield return s.WaitUntil(() => Barks(s, mark).Any(), 45f, "a deckhand barks as the work starts");
            var bark = Barks(s, mark).First();
            var data = Data(bark);
            s.Note("bark", bark["text"]);
            s.Equal(expected, data["Reason"] as string, "the section matches the halyard's direction");
            s.Check(Equals(data["Voiced"], true), "a voice played");
            var working = s.TraceSince(mark).FirstOrDefault(r => Equals(r["type"], "TaskStatusChanged") && (r["text"] as string ?? "").EndsWith("-> Working"));
            s.Check(working != null && System.Convert.ToInt64(working["seq"]) < System.Convert.ToInt64(bark["seq"]), "the bark follows the task reaching Working");
            string crewId = data["CrewId"] as string;
            var bubbles = Bubbles(crewId);
            s.Note("bubbles", bubbles);
            s.Check(bubbles.Count == 1 && bubbles[0].StartsWith("saying"), "one bubble, still being said");

            s.Step("more lines join the balloon");
            s.Note("say1", TaskKit.Internal("ChatterSystem", "SayNow", crewId, "ack"));
            yield return s.Seconds(0.2f);
            s.Note("say2", TaskKit.Internal("ChatterSystem", "SayNow", crewId, "bark.swab"));
            yield return s.Seconds(1.5f);
            // Stand in front of the speaker, looking at their bubbles, for a picture of the stack.
            var headAt = TaskKit.Internal("CrewChats", "Head", crewId) as Vector3?;
            if (headAt.HasValue)
            {
                Vector3 head = headAt.Value + Vector3.up * 0.4f;
                Vector3 away = Vector3.ProjectOnPlane(Camera.main.transform.position - head, Vector3.up);
                if (away.sqrMagnitude < 0.01f) away = Vector3.forward;
                yield return s.Cmd("teleport", new { position = head + away.normalized * 2.5f - Vector3.up * 0.6f, lookAt = head + Vector3.up * 0.1f });
                yield return s.Frames(3);
                yield return s.Screenshot("bark-stack", new { ui = true });
            }
            yield return s.Seconds(2.5f);
            bubbles = Bubbles(crewId);
            s.Note("stacked", bubbles);
            s.Check(bubbles.Count >= 2, "lines stack (" + bubbles.Count + ")");
            var heights = bubbles.Select(Y).ToList();
            s.Check(heights.Zip(heights.Skip(1), (a, b) => b < a).All(x => x), "each newer line sits below the older ones (by the tail): " + string.Join(", ", heights.Select(h => h.ToString("F1")).ToArray()));
            string balloon = TaskKit.Internal("ChatterSystem", "Balloon", crewId) as string;
            s.Note("balloon", balloon);

            s.Step("fade and reflow");
            int before = bubbles.Count;
            float tallBefore = BalloonHeight(balloon);
            yield return s.WaitUntil(() => Bubbles(crewId).Count < before, 15f, "the oldest line fades and goes");
            yield return s.Seconds(1f);
            var after = Bubbles(crewId);
            s.Note("after", after);
            string shrunk = TaskKit.Internal("ChatterSystem", "Balloon", crewId) as string;
            s.Note("balloon after", shrunk);
            if (after.Count > 0)
                s.Check(BalloonHeight(shrunk) < tallBefore - 5f, "the balloon shrank round the lines left (" + tallBefore + " -> " + BalloonHeight(shrunk) + ")");
            yield return s.WaitUntil(() => Bubbles(crewId).Count == 0, 20f, "every line has faded");
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", false);
        }

        // "812,540 230x58 head ..." -> 58; 0 when hidden.
        private static float BalloonHeight(string balloon)
        {
            var parts = (balloon ?? "").Split(' ');
            if (parts.Length < 2 || !parts[1].Contains("x")) return 0f;
            return float.Parse(parts[1].Split('x')[1], System.Globalization.CultureInfo.InvariantCulture);
        }

        private static float Y(string bubble)
        {
            int at = bubble.IndexOf("y=") + 2;
            return float.Parse(bubble.Substring(at, bubble.IndexOf(' ', at) - at), System.Globalization.CultureInfo.InvariantCulture);
        }

        private static List<string> Bubbles(string crewId) =>
            ((IEnumerable)TaskKit.Internal("ChatterSystem", "Bubbles", crewId)).Cast<object>().Select(o => o.ToString()).ToList();

        private static IEnumerable<Dictionary<string, object>> Barks(ScenarioContext s, long mark) =>
            s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke") && ((Data(r)["Reason"] as string) ?? "").StartsWith("bark."));

        private static Dictionary<string, object> Data(Dictionary<string, object> r) =>
            r.TryGetValue("data", out var d) ? d as Dictionary<string, object> ?? new Dictionary<string, object>() : new Dictionary<string, object>();
    }
    [Scenario("speech.reactions", "at_sea_crewed", Tags = "quick,chatter", Dirties = true)]
    public sealed class ReactionsScenario : Scenario
    {
        public override string Description => "Ship events make the crew talk in turn: land sighted opens with the lookout and others answer after a pause, each once; a panic starting and the lookout identifying an island are noticed by the once-a-second check.";
        public override float TimeoutSec => 120f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("set up");
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", true);
            TaskKit.Internal("ChatterSystem", "ResetGate");
            yield return s.WaitUntil(() => (bool)TaskKit.Internal("AnimaleseBank", "IsReady", "light"), 15f, "voice samples loaded");
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            yield return s.Seconds(3f);
            s.Note("crew", mgr.Crew.Select(c => c.Name + " (" + c.Role + ")").ToList());

            s.Step("land sighted, played on request");
            long mark = s.TraceMark();
            string plan = TaskKit.Internal("CrewReactions", "FireNow", "react.land_sighted") as string;
            s.Note("plan", plan);
            yield return s.WaitUntil(() => Spoke(s, mark, "react.land_sighted.reply").Any(), 20f, "someone answers");
            var turns = s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke")).ToList();
            s.Note("said", turns.Select(r => r["text"]).ToList());
            // Only crew with a body aboard (on a job, or with a rest spot on this vessel) can speak. The lookout opens
            // when they have one; otherwise the others' replies are all there is.
            var opener = turns.FirstOrDefault();
            var lookout = mgr.Crew.FirstOrDefault(c => c.Role == ShipRole.Lookout && (bool)TaskKit.Internal("ChatterSystem", "CanTalk", c));
            s.Note("free to talk", mgr.Crew.Where(c => (bool)TaskKit.Internal("ChatterSystem", "CanTalk", c)).Select(c => c.Name).ToList());
            if (lookout != null)
            {
                s.Check(opener != null && Equals(Data(opener)["Reason"], "react.land_sighted"), "the reaction opens with [react.land_sighted]");
                s.Equal(lookout.Name, Data(opener)["Name"] as string, "the lookout calls it");
            }
            else
                s.Check(turns.All(r => Equals(Data(r)["Reason"], "react.land_sighted.reply")), "no lookout free to call it: replies only");
            var names = turns.Select(r => Data(r)["Name"] as string).ToList();
            s.Check(names.Distinct().Count() == names.Count, "nobody speaks twice");

            s.Step("panic noticed");
            yield return s.Seconds(10f);   // let the land reaction finish, so crew are free to talk
            mark = s.TraceMark();
            mgr.ActivatePanic();
            yield return s.WaitUntil(() => Spoke(s, mark, "react.panic").Any(), 5f, "someone calls all hands");
            s.Note("panic", Spoke(s, mark, "react.panic").Select(r => r["text"]).FirstOrDefault());
            mgr.RestorePanic(0f);

            s.Step("lookout identifies land");
            yield return s.Seconds(8f);   // let the panic lines finish
            mark = s.TraceMark();
            mgr.LookoutMemory.SetCertainty("harness-test-island", LookoutMemory.MaxCertainty);
            yield return s.WaitUntil(() => Spoke(s, mark, "react.land_sighted").Any() || Spoke(s, mark, "react.land_sighted.reply").Any(), 5f, "the crew notice the island");
            s.Note("land", s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke")).Select(r => r["text"]).ToList());
            mgr.LookoutMemory.SetCertainty("harness-test-island", 0f);
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", false);
        }

        private static IEnumerable<Dictionary<string, object>> Spoke(ScenarioContext s, long mark, string reason) =>
            s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke") && Equals(Data(r)["Reason"], reason));

        private static Dictionary<string, object> Data(Dictionary<string, object> r) =>
            r.TryGetValue("data", out var d) ? d as Dictionary<string, object> ?? new Dictionary<string, object>() : new Dictionary<string, object>();
    }
    [Scenario("speech.voice_editor", "at_sea_crewed", Tags = "chatter", Dirties = true)]
    public sealed class VoiceEditorScenario : Scenario
    {
        public override string Description => "The appearance window's voice section: a changed voice plays in Preview without a CrewSpoke event, Save keeps it on the crewman marked as hand-made, Cancel leaves it alone.";

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("open the window");
            yield return s.WaitUntil(() => (bool)TaskKit.Internal("AnimaleseBank", "IsReady", "light"), 15f, "voice samples loaded");
            var c = mgr.Crew.First();
            var window = Object.FindObjectOfType<CrewAppearanceWindow>();
            s.Require(window != null, "the appearance window exists");
            // Windows draw only while the mod's window layer is shown (the B key).
            H.Set("SailwindVirtualCrew.WindowLayoutUtility._modLayerVisible", true);
            window.Open(c);
            yield return s.Frames(5);
            var voice = (VoiceProfile)H.Get(window, "_voice");
            s.Require(voice != null, "the window holds a voice to edit");
            s.Note("before", voice.Describe());

            s.Step("change and preview");
            voice.Octave = voice.Octave >= 6 ? 3 : voice.Octave + 1;
            voice.Scale = "blues";
            voice.Custom = true;
            long mark = s.TraceMark();
            H.Call(window, "Preview");
            var line = H.Get(window, "_previewLine");
            s.Check(line != null && (bool)H.Get(line, "Voiced"), "the preview plays");
            yield return s.Seconds(1f);
            s.Check(!s.TraceSince(mark).Any(r => Equals(r["type"], "CrewSpoke")), "a preview is not speech: no CrewSpoke");
            // For the picture: only this window, on screen (its default spot is off the right edge at 1280 wide).
            foreach (var w in Object.FindObjectsOfType<SailwindVirtualCrew.UI.KitWindow>())
                if (w != window) H.Call(w, "SetVisible", false);
            window.SetPosition(360f, 20f, 0f);
            yield return s.Frames(3);
            yield return s.Screenshot("voice-editor", new { ui = true });
            if (H.Get(window, "_scroll") != null)
            {
                H.Set(window, "_scroll.verticalNormalizedPosition", 0f);
                H.Call(window, "Preview");
                yield return s.Seconds(1.2f);
                yield return s.Screenshot("voice-editor-voice", new { ui = true });
            }

            s.Step("save");
            int octave = voice.Octave;
            H.Call(window, "Close", true);
            s.Check(c.Voice != null && c.Voice.Scale == "blues" && c.Voice.Octave == octave, "Save keeps the voice: " + c.Voice?.Describe());
            s.Check(c.Voice != null && c.Voice.Custom, "marked as set by hand");

            s.Step("cancel");
            window.Open(c);
            yield return s.Frames(2);
            ((VoiceProfile)H.Get(window, "_voice")).Scale = "dorian";
            H.Call(window, "Close", false);
            s.Equal("blues", c.Voice.Scale, "Cancel leaves the saved voice alone");
            H.Set("SailwindVirtualCrew.WindowLayoutUtility._modLayerVisible", false);
        }
    }
}
