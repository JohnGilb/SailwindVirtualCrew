using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// News that used to be the game's banner (CrewAnnounce): a crewman the Captain can hear says it in a balloon and
    /// no banner shows; one who can't be heard (no body aboard) leaves it to the banner; news the crew react to on
    /// their own (the panic call, the crash after it) shows the banner only if nobody is heard to say it.
    /// </summary>
    [Scenario("speech.announcements", "at_sea_crewed", Tags = "chatter", Dirties = true)]
    public sealed class AnnouncementsScenario : Scenario
    {
        public override string Description => "Crew news is said by a crewman who can be heard, else shown as the game's banner; never both, never neither.";
        public override float TimeoutSec => 120f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("set up");
            yield return s.WaitUntil(() => (bool)TaskKit.Internal("AnimaleseBank", "IsReady", "light"), 15f, "voice samples loaded");
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            yield return s.Seconds(2f);
            System.Func<Crewman> onDeck = () => mgr.Crew.FirstOrDefault(c => Head(c) != null && !(bool)TaskKit.Internal("ShipWatch", "OnLowestDeck", c));
            // Few crew have a body in a fresh game: bring an idle one aboard beside one who has, if need be.
            yield return s.WaitUntil(() => mgr.Crew.Any(c => Head(c) != null), 20f, "crew bodies aboard");
            s.Note("bodies", mgr.Crew.Where(c => Head(c) != null).Select(c => c.Name + ((bool)TaskKit.Internal("ShipWatch", "OnLowestDeck", c) ? " (lowest deck)" : "")).ToList());
            if (onDeck() == null)
            {
                // Everyone with a body is below: bring an idle one aboard where the player stands.
                var idle = mgr.Crew.FirstOrDefault(c => c.CurrentTask == null && Head(c) == null);
                if (idle != null)
                    TaskKit.Internal("CrewChats", "RestByPlayer", idle.Id, 2f);
            }
            yield return s.WaitUntil(() => onDeck() != null, 25f, "a crewman aboard on deck");
            var heard = onDeck();
            // Stand by them, so they're in sight and on the player's deck.
            Vector3 head = Head(heard).Value;
            Vector3 away = Vector3.ProjectOnPlane(Camera.main.transform.position - head, Vector3.up);
            if (away.sqrMagnitude < 0.01f) away = Vector3.forward;
            yield return s.Cmd("teleport", new { position = head + away.normalized * 2.5f - Vector3.up * 0.2f, lookAt = head });
            yield return s.Frames(5);
            s.Note("can be heard", heard.Name + ": " + TaskKit.Internal("CrewAnnounce", "CanBeHeard", heard));
            var bodiless = mgr.Crew.FirstOrDefault(c => Head(c) == null);

            s.Step("someone who can be heard says it");
            Take();
            long mark = s.TraceMark();
            bool said = (bool)TaskKit.Internal("CrewAnnounce", "Say", heard, "bark.cargo.loaded", new LineContext().Set("count", 3), "Cargo loading finished");
            yield return s.Seconds(1f);
            var lines = Heard(s, mark, "bark.cargo.loaded");
            s.Check(said && lines.Count == 1, heard.Name + " says it (" + string.Join(" | ", lines.ToArray()) + ")");
            s.Check(Take().Count == 0, "no banner");

            s.Step("too far off to hear: yelled, the second line after the first");
            yield return s.Seconds(8f);
            Vector3 stood = Camera.main.transform.position;
            yield return s.Cmd("teleport", new { position = Head(heard).Value + away.normalized * 60f, lookAt = Head(heard).Value });
            yield return s.Frames(2);
            s.Check(!(bool)TaskKit.Internal("CrewAnnounce", "CanBeHeard", heard), "out of earshot");
            mark = s.TraceMark();
            said = (bool)TaskKit.Internal("CrewAnnounce", "Yell", heard, "bark.qm.water_refill", new LineContext().Set("count", 2), "water banner")
                && (bool)TaskKit.Internal("CrewAnnounce", "Yell", heard, "bark.qm.resupply.bought", new LineContext().Set("report", "Supplies came to 89 crowns."), "supplies banner");
            yield return s.Seconds(0.5f);
            s.Check(said && Heard(s, mark, "bark.qm.water_refill").Count == 1 && Heard(s, mark, "bark.qm.resupply.bought").Count == 0, "the first is said, the second waits");
            yield return s.WaitUntil(() => Heard(s, mark, "bark.qm.resupply.bought").Count == 1, 15f, "then the second");
            s.Check(Take().Count == 0, "no banner");
            yield return s.Cmd("teleport", new { position = stood, lookAt = Head(heard).Value });
            yield return s.Frames(5);

            s.Step("nobody to say it: the banner");
            if (bodiless == null)
                s.Note("bodiless", "everyone has a body; skipped");
            else
            {
                mark = s.TraceMark();
                said = (bool)TaskKit.Internal("CrewAnnounce", "Say", bodiless, "bark.qm.water_refill", new LineContext().Set("count", 2), bodiless.Name + " refilled 2 water barrels.");
                yield return s.Seconds(0.5f);
                var banners = Take();
                s.Check(!said && banners.Count == 1, bodiless.Name + " (no body) leaves it to the banner: " + string.Join(" | ", banners.ToArray()));
                s.Check(Heard(s, mark, "bark.qm.water_refill").Count == 0, "and says nothing heard");
            }

            s.Step("by role");
            mark = s.TraceMark();
            TaskKit.Internal("CargoLoadService", "Announce", "bark.cargo.no_dock_cargo", null, "No cargo on the dock to load.");
            yield return s.Seconds(1f);
            int spoken = Heard(s, mark, "bark.cargo.no_dock_cargo").Count, shown = Take().Count;
            s.Note("by role", spoken > 0 ? "said: " + Heard(s, mark, "bark.cargo.no_dock_cargo")[0] : "banner");
            s.Check(spoken + shown == 1, "said or shown, once (" + spoken + " said, " + shown + " banners)");

            s.Step("the panic call: the banner only if nobody's heard");
            TaskKit.Internal("ChatterSystem", "ResetGate");
            mark = s.TraceMark();
            mgr.ActivatePanic();
            yield return s.Seconds(4.5f);
            spoken = Heard(s, mark, "react.panic").Count;
            var panicBanners = Take();
            s.Note("panic", spoken > 0 ? "said: " + Heard(s, mark, "react.panic")[0] : "banner: " + string.Join(" | ", panicBanners.ToArray()));
            s.Check(spoken > 0 ^ panicBanners.Contains("All hands on deck!"), "said or shown, not both");

            mark = s.TraceMark();
            mgr.RestorePanic(0.05f);
            yield return s.Seconds(5.5f);
            spoken = Heard(s, mark, "status.crash").Count;
            var crashBanners = Take();
            s.Note("crash", spoken > 0 ? spoken + " said it" : "banner: " + string.Join(" | ", crashBanners.ToArray()));
            s.Check(spoken > 0 ^ crashBanners.Contains("The crew's adrenaline wears off."), "said or shown, not both");
            foreach (var c in mgr.Crew) { c.AdrenalineCrash = false; c.SetStaminaToMax(); }
        }

        private static List<string> Take() =>
            ((IEnumerable)TaskKit.Internal("CrewAnnounce", "TakeBanners")).Cast<object>().Select(o => o.ToString()).ToList();

        // Lines from a section the Captain heard (on his deck), since the mark.
        private static List<string> Heard(ScenarioContext s, long mark, string reason) =>
            s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke") && Equals(Data(r)["Reason"], reason) && !Equals(Data(r)["Heard"], false))
                .Select(r => Data(r)["Name"] + ": " + r["text"]).ToList();

        private static Dictionary<string, object> Data(Dictionary<string, object> r) =>
            r.TryGetValue("data", out var d) ? d as Dictionary<string, object> ?? new Dictionary<string, object>() : new Dictionary<string, object>();

        private static Vector3? Head(Crewman c) => TaskKit.Internal("CrewChats", "Head", c.Id) as Vector3?;
    }
}
