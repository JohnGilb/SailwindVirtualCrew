using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>Crew speech, phase 8: the Captain's look and idle conversations (docs/CrewLinesCatalogue.md section 13).</summary>
    [Scenario("speech.conversations", "at_sea_crewed", Tags = "chatter", Dirties = true)]
    public sealed class ConversationsScenario : Scenario
    {
        public override string Description => "Looking at a crewman for 2 s makes them say how they are (once, then a cooldown); two idle crewmen brought together hold a short conversation, taking turns.";
        public override float TimeoutSec => 180f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("set up");
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", true);
            TaskKit.Internal("ChatterSystem", "ResetGate");
            yield return s.WaitUntil(() => (bool)TaskKit.Internal("AnimaleseBank", "IsReady", "light"), 15f, "voice samples loaded");
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            yield return s.Seconds(3f);

            // ------------------------------------------------------------ the look
            s.Step("the Captain's look");
            var talkers = mgr.Crew.Where(c => (bool)TaskKit.Internal("ChatterSystem", "CanTalk", c) && Head(c) != null).ToList();
            s.Require(talkers.Count > 0, "someone can talk");
            Crewman seen = null;
            // From where the player stands, else from a step in front of each crewman.
            foreach (var c in talkers)
            {
                yield return s.Cmd("look", new { at = Head(c).Value });
                yield return s.Seconds(0.3f);
                if (LookedAt() == c.Name) { seen = c; break; }
            }
            if (seen == null)
                foreach (var c in talkers)
                {
                    Vector3 head = Head(c).Value;
                    Vector3 away = Camera.main.transform.position - head;
                    away.y = 0f;
                    Vector3 stand = head + (away.sqrMagnitude > 0.01f ? away.normalized : Vector3.forward) * 2.2f + Vector3.down * 0.2f;
                    yield return s.Cmd("teleport", new { position = stand, lookAt = head });
                    yield return s.Seconds(0.3f);
                    if (LookedAt() == c.Name) { seen = c; break; }
                }
            s.Require(seen != null, "the player can look at a crewman");
            s.Note("looking at", seen.Name + " (" + (seen.CurrentTask?.Label ?? "no task") + ")");

            // The gaze has lasted ~0.3 s; the line comes at 2 s.
            TaskKit.Internal("ChatterSystem", "ResetGate");
            long mark = s.TraceMark();
            float start = Time.unscaledTime - 0.3f, saidAfter = -1f;
            while (Time.unscaledTime - start < 5f)
            {
                if (Spoke(s, mark, "look.status").Any()) { saidAfter = Time.unscaledTime - start; break; }
                yield return s.Seconds(0.1f);
            }
            var look = Spoke(s, mark, "look.status").FirstOrDefault();
            s.Check(look != null, "a look.status line");
            if (look != null)
            {
                s.Note("look", look["text"] + " after " + saidAfter.ToString("0.0") + " s");
                s.Equal(seen.Name, Data(look)["Name"] as string, "the crewman looked at answers");
                s.Check(saidAfter >= 1.8f && saidAfter <= 3.2f, "after about 2 s of looking (" + saidAfter.ToString("0.0") + " s)");
            }

            // Look away and back: the crewman's cooldown holds.
            yield return s.Cmd("look", new { at = Head(seen).Value + Vector3.up * 40f });
            yield return s.Seconds(1f);
            mark = s.TraceMark();
            yield return s.Cmd("look", new { at = Head(seen).Value });
            yield return s.Seconds(3f);
            s.Check(!Spoke(s, mark, "look.status").Any(), "not again so soon");
            yield return s.Cmd("look", new { at = Head(seen).Value + Vector3.up * 40f });

            // ------------------------------------------------------------ a conversation
            s.Step("a conversation");
            yield return s.Seconds(6f);
            TaskKit.Internal("ChatterSystem", "ResetGate");
            s.Note("crew", mgr.Crew.Select(c => c.Name + ": " + (c.CurrentTask?.Label ?? "no task")
                + ((bool)TaskKit.Internal("ChatterSystem", "CanTalk", c) ? "" : Head(c) == null ? " (no body)" : " (busy talking)")).ToList());
            // Only crew with work or a rest location have a body. Run on its own (not after the other scenarios on this
            // fixture), few do: give two idle ones a rest spot by the crewman looked at, which brings them aboard.
            if (mgr.Crew.Count(c => (bool)TaskKit.Internal("ChatterSystem", "CanTalk", c)) < 2)
                foreach (var c in mgr.Crew.Where(c => c.CurrentTask == null && c.Role != ShipRole.ChiefOfficer && Head(c) == null).Take(2).ToList())
                    s.Note("brought aboard " + c.Name, TaskKit.Internal("CrewChats", "RestNear", c.Id, seen.Id, 2f));
            yield return s.WaitUntil(() => mgr.Crew.Count(c => (bool)TaskKit.Internal("ChatterSystem", "CanTalk", c)) >= 2, 30f, "two crewmen free to talk");
            s.Note("free to talk", mgr.Crew.Where(c => (bool)TaskKit.Internal("ChatterSystem", "CanTalk", c)).Select(c => c.Name).ToList());
            // Not a first officer: on watch they stand at their rest location and join nobody.
            var idle = mgr.Crew.Where(c => c.CurrentTask == null && c.Role != ShipRole.ChiefOfficer && (bool)TaskKit.Internal("ChatterSystem", "CanTalk", c)).ToList();
            s.Note("idle crew", idle.Select(c => c.Name).ToList());
            // Downtime needs a rest location: where each stands now (as the roster's button would set it). Wherever
            // they are (maybe different decks), anyone sent over to another must get there, not stall part way.
            foreach (var c in idle)
                TaskKit.Internal("CrewChats", "RestHere", c.Id);
            yield return s.Seconds(1f);
            s.Note("sent over", "nobody: no pair has a full path to each other where they stand");
            for (int i = 0; i < idle.Count; i++)
                for (int j = 0; j < idle.Count; j++)
                {
                    if (i == j || !(bool)TaskKit.Internal("CrewChats", "ForceSocial", idle[i].Id, idle[j].Id))
                        continue;
                    Crewman wi = idle[i], wj = idle[j];
                    s.Note("sent over", wi.Name + " to " + wj.Name);
                    yield return s.WaitUntil(() => ((string)TaskKit.Internal("CrewChats", "Pairs")).Contains(wi.Name + "+" + wj.Name), 30f,
                        wi.Name + " reaches " + wj.Name);
                    i = j = idle.Count;
                }
            yield return s.Seconds(8f); // any talk they start there ends

            // Now the others rest a few steps from the first, so a pair surely has a way to each other.
            if (idle.Count > 0)
                TaskKit.Internal("CrewChats", "RestHere", idle[0].Id);
            foreach (var c in idle.Skip(1))
                TaskKit.Internal("CrewChats", "RestNear", c.Id, idle[0].Id, 2.5f);
            if (idle.Count > 1)
                yield return s.WaitUntil(() => idle.Skip(1).All(c => Head(c) != null && Vector3.Distance(Head(c).Value, Head(idle[0]).Value) < 3.5f),
                    25f, "the idle crew gather on one deck");
            yield return s.Seconds(1f);
            Crewman a = null, b = null;
            for (int i = 0; i < idle.Count && a == null; i++)
                for (int j = 0; j < idle.Count && a == null; j++)
                    if (i != j && (bool)TaskKit.Internal("CrewChats", "ForceSocial", idle[i].Id, idle[j].Id))
                    {
                        a = idle[i];
                        b = idle[j];
                    }
            mark = s.TraceMark();
            if (a != null)
            {
                s.Note("together", a.Name + " walks over to " + b.Name);
                yield return s.WaitUntil(() => ((string)TaskKit.Internal("CrewChats", "Pairs")).Contains(a.Name + "+" + b.Name), 30f, "they get together");
                yield return s.WaitUntil(() => Chat(s, mark).Count >= 2, 12f, "they talk");
            }
            else
            {
                // Nobody can be walked over (no rest locations, or no room): start the talk directly.
                var pair = mgr.Crew.Where(c => (bool)TaskKit.Internal("ChatterSystem", "CanTalk", c)).Take(2).ToList();
                s.Require(pair.Count == 2, "two crewmen free to talk");
                a = pair[0];
                b = pair[1];
                s.Note("together", "no joint pose possible; " + a.Name + " talks to " + b.Name + " directly");
                s.Note("planned", TaskKit.Internal("CrewChats", "StartById", a.Id, b.Id, "chat.weather"));
                yield return s.WaitUntil(() => Chat(s, mark).Count >= 2, 15f, "they talk");
            }
            yield return s.Seconds(6f);
            var chat = Chat(s, mark);
            s.Note("conversation", chat.Select(r => Data(r)["Name"] + ": " + r["text"]).ToList());
            s.Check(chat.Count >= 2, "an opener and an answer");
            if (chat.Count >= 2)
            {
                string opener = Data(chat[0])["Reason"] as string;
                s.Check(opener.StartsWith("chat.") && !opener.EndsWith(".reply"), "opens with a topic (" + opener + ")");
                s.Equal(a.Name, Data(chat[0])["Name"] as string, "the one who walked over opens");
                s.Equal(b.Name, Data(chat[1])["Name"] as string, "the other answers");
                s.Equal(opener + ".reply", Data(chat[1])["Reason"] as string, "from the topic's replies");
                for (int i = 2; i < chat.Count; i++)
                    s.Equal(i % 2 == 0 ? a.Name : b.Name, Data(chat[i])["Name"] as string, "turn " + (i + 1) + " alternates");
            }
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", false);
        }

        private static Vector3? Head(Crewman c) => TaskKit.Internal("CrewChats", "Head", c.Id) as Vector3?;

        private static string LookedAt() => TaskKit.Internal("CrewChats", "LookedAtName") as string;

        private static List<Dictionary<string, object>> Chat(ScenarioContext s, long mark) =>
            s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke") && ((Data(r)["Reason"] as string) ?? "").StartsWith("chat.")).ToList();

        private static IEnumerable<Dictionary<string, object>> Spoke(ScenarioContext s, long mark, string reason) =>
            s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke") && Equals(Data(r)["Reason"], reason));

        private static Dictionary<string, object> Data(Dictionary<string, object> r) =>
            r.TryGetValue("data", out var d) ? d as Dictionary<string, object> ?? new Dictionary<string, object>() : new Dictionary<string, object>();
    }
}
