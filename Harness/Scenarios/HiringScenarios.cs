using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // In-world hiring (PortRecruits): crew waiting for hire stand round the port trader, say what they are good at,
    // and are hired by looking at them and pressing the hire key; crew fired at a port walk back to the trader.

    internal static class Recruits
    {
        public static List<Crewman> All() =>
            ((IEnumerable)TaskKit.Internal("PortRecruits", "Recruits")).Cast<Crewman>().ToList();

        public static GameObject Body(Crewman c) => TaskKit.Internal("PortRecruits", "Body", c) as GameObject;
        public static bool IsWalking(Crewman c) => (bool)TaskKit.Internal("PortRecruits", "IsWalking", c);
        public static string Pitch(Crewman c) => TaskKit.Internal("PortRecruits", "Pitch", c) as string;
        public static string ActivePort() => TaskKit.Internal("PortRecruits", "ActivePort") as string;
        public static Transform Trader() => TaskKit.Internal("PortRecruits", "Trader") as Transform;
        public static string SpeechShown() => TaskKit.Internal("PortRecruits", "SpeechShown") as string;
        public static void CheckNow() => TaskKit.Internal("PortRecruits", "CheckNow");

        /// <summary>Feet-to-floor gap under a body, and whether a standing capsule there overlaps anything solid but itself.</summary>
        public static Dictionary<string, object> Footing(GameObject body)
        {
            Vector3 p = body.transform.position;
            var d = new Dictionary<string, object>();
            if (Physics.Raycast(p + Vector3.up * 1f, Vector3.down, out RaycastHit hit, 3f, ~0, QueryTriggerInteraction.Ignore))
                d["gapToFloor"] = p.y - hit.point.y;
            var overlaps = Physics.OverlapCapsule(p + Vector3.up * 0.45f, p + Vector3.up * 1.6f, 0.22f, ~0, QueryTriggerInteraction.Ignore)
                .Where(c => !c.transform.IsChildOf(body.transform))
                .Select(c => c.name).ToList();
            d["overlaps"] = overlaps;
            return d;
        }
    }

    [Scenario("hiring.recruits_at_trader", "beside_port_trader", Tags = "hiring,crew")]
    public sealed class RecruitsAtTraderScenario : Scenario
    {
        public override string Description => "The Gold Rock pool stands round the port trader on clear floor, each recruit's look text and speech describe their role's stats in words, and looking at one and hiring in person moves them to the roster.";

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("recruits come out");
            yield return s.WaitUntil(() => Recruits.ActivePort() != null, 10f, "recruits out at the nearest port");
            string port = Recruits.ActivePort();
            s.Note("port", port);
            s.Require(mgr.PortCrewPools.TryGetValue(port, out var pool) && pool.Count > 0, "the port has crew waiting for hire");
            yield return s.WaitUntil(() => Recruits.All().Count == pool.Count, 10f, "a body for everyone in the pool");
            Transform trader = Recruits.Trader();
            s.Require(trader != null, "the trader is known");

            s.Step("where they stand");
            var report = new List<string>();
            foreach (var c in Recruits.All())
            {
                GameObject body = Recruits.Body(c);
                s.Require(body != null, c.Name + " has a body");
                var footing = Recruits.Footing(body);
                float toTrader = Vector3.Distance(body.transform.position, trader.position);
                float gap = footing.TryGetValue("gapToFloor", out object g) ? (float)g : 99f;
                var overlaps = (List<string>)footing["overlaps"];
                report.Add(c.Name + " (" + c.Role + "): " + toTrader.ToString("F1") + " m from the trader, gap " + gap.ToString("F2")
                           + (overlaps.Count > 0 ? ", overlaps " + string.Join(",", overlaps.ToArray()) : ""));
                s.Check(toTrader <= 6f, c.Name + " stands within 6 m of the trader");
                s.Check(Mathf.Abs(gap) < 0.15f, c.Name + " stands on the floor");
                s.Check(overlaps.Count == 0, c.Name + " overlaps nothing");
                s.Check(!Recruits.IsWalking(c), c.Name + " is standing, not walking");
                string pitch = Recruits.Pitch(c);
                s.Check(!string.IsNullOrEmpty(pitch) && pitch.Contains(c.Name), c.Name + "'s pitch names them");
            }
            s.Note("recruits", report);
            GameObject anyPointer = H.Find(H.Path(Recruits.Body(Recruits.All()[0]).transform) + "/VC_RecruitPointer");
            s.Require(anyPointer != null, "recruits have a pointer collider");
            s.Check(Physics.GetIgnoreLayerCollision(Refs.charController.gameObject.layer, anyPointer.layer),
                "the player walks through recruits (pointer layer " + anyPointer.layer + "), so none can block a door");
            s.Note("pitches", Recruits.All().Select(Recruits.Pitch).ToList());
            Vector3 customer = trader.position + Flat(trader.forward).normalized * 2f;
            yield return s.Cmd("screenshot", new { name = "recruits-from-the-counter", position = trader.position + Flat(trader.forward).normalized * 4f + Vector3.up * 1.9f, lookAt = trader.position + Vector3.up * 1f, fov = 75f });

            s.Step("look at a recruit");
            Crewman pick = Recruits.All().FirstOrDefault(c => mgr.Roster.CanJoin(c.Role, out _));
            s.Require(pick != null, "a recruit whose role has room on the roster");
            GameObject pickBody = Recruits.Body(pick);
            // Stand 1.2 m from them towards where customers stand (clear floor); teleport places the body's centre.
            Vector3 toCustomer = Flat(customer - pickBody.transform.position);
            Vector3 stand = pickBody.transform.position + toCustomer.normalized * Mathf.Min(1.2f, toCustomer.magnitude) + Vector3.up * 1f;
            yield return s.Cmd("teleport", new { position = stand, lookAt = pickBody.transform.position + Vector3.up * 1.4f });
            yield return s.Seconds(0.5f);
            yield return s.Cmd("aim", new { target = H.Path(pickBody.transform) + "/VC_RecruitPointer" });
            var aim = (Dictionary<string, object>)s.Last;
            s.Note("pointer", aim);
            s.Check(aim["onTarget"] is bool on && on, "the pointer is on the recruit");
            s.Check((aim["lookText"] as string ?? "").Contains(pick.Name), "the look text names them");
            s.Check((aim["uiControls"] as string ?? "").Contains("hire"), "the controls line offers the hire key");
            yield return s.Frames(3);
            string speech = Recruits.SpeechShown();
            s.Note("speech", speech);
            s.Check(speech != null && speech.StartsWith(pick.Name + ":"), "the recruit looked at says their piece");
            yield return s.Screenshot("recruit-speech", new { ui = true });

            s.Step("hire " + pick.Name + " in person");
            int before = mgr.Crew.Count;
            long mark = s.TraceMark();
            s.Check((bool)TaskKit.Internal("PortRecruits", "TryHire", pick), "TryHire");
            s.Equal(before + 1, mgr.Crew.Count, "crew count after hiring");
            s.Check(mgr.Crew.Contains(pick), "hired crewman is on the roster");
            s.Check(!pool.Contains(pick), "hired crewman left the port pool");
            s.Check(s.TraceSince(mark).Any(t => (t["text"] as string ?? "").Contains("crew.hire")), "the hire is recorded as a command");
            Recruits.CheckNow();
            yield return s.WaitUntil(() => Recruits.Body(pick) == null, 3f, "the recruit's body by the trader is gone");

            // Walking round inside the trader's trigger can clear the current port (the roster's closeness check)
            // without an exit; leave the trigger so the next scenario on this fixture enters it afresh.
            s.Step("leave the trader");
            yield return s.Cmd("teleport", new { target = "island 1 A (gold rock)/port dude", offset = new Vector3(0f, 30f, 0f) });
            yield return s.Seconds(0.3f);
        }

        private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
    }

    [Scenario("hiring.fired_walks_to_trader", "goldrock_dhow_moored", Tags = "hiring,crew")]
    public sealed class FiredWalksToTraderScenario : Scenario
    {
        public override string Description => "A deckhand fired with the dhow moored at Gold Rock waits in the Gold Rock pool and walks from the deck, over to the dock and round to a spot by the trader, where they can be hired again.";
        public override float TimeoutSec => 240f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("a deckhand aboard");
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);
            // Idle crew aboard often have no body (only working or resting crew do); then they leave by the mooring.
            Crewman hand = mgr.Crew.FirstOrDefault(c => c.Role == ShipRole.Deckhand && s.Body(c) != null)
                           ?? mgr.Crew.FirstOrDefault(c => c.Role == ShipRole.Deckhand);
            s.Require(hand != null, "a deckhand aboard");
            bool hadBody = s.Body(hand) != null;
            s.Note("hadBodyAboard", hadBody);
            Transform boat = TaskKit.ActiveTopBoat();
            s.Require(boat != null, "the dhow");
            Vector3 aboard = hadBody ? s.Body(hand).transform.position : boat.position;
            PortDude dude = TaskKit.NearestPortDude(aboard, out float dudeDistance);
            s.Note("traderDistance", dudeDistance);
            s.Require(dude != null && dudeDistance <= 100f, "the Gold Rock trader within 100 m");
            string port = dude.GetPort().GetPortName();
            yield return s.WaitUntil(() => Recruits.ActivePort() == port, 10f, "recruits out at " + port);

            s.Step("fire " + hand.Name);
            s.Require(mgr.CurrentPort == null, "the player is not at the trader (the port comes from the boat's mooring)");
            mgr.FireCrew(hand);
            s.Check(!mgr.Crew.Contains(hand), "fired");
            s.Check(mgr.PortCrewPools.TryGetValue(port, out var pool) && pool.Contains(hand), "waits in the " + port + " pool");
            yield return s.WaitUntil(() => Recruits.Body(hand) != null, 3f, "a body by the trader's port");
            s.Check(Recruits.IsWalking(hand), "they walk there rather than appear");
            float startToTrader = Vector3.Distance(Recruits.Body(hand).transform.position, Recruits.Trader().position);
            s.Note("startToTrader", startToTrader);
            float fromAboard = Vector3.Distance(Recruits.Body(hand).transform.position, aboard);
            s.Check(hadBody ? fromAboard < 1.5f : fromAboard < 15f,
                hadBody ? "they set off from where they stood aboard" : "they set off from the boat (" + fromAboard.ToString("F1") + " m from it)");
            yield return s.Seconds(1f);
            s.Check(s.Body(hand) == null, "their body aboard is gone");
            yield return s.Orbit(H.Path(Recruits.Body(hand).transform), new { name = "fired-walking", distance = 4f, elevation = 30f, targetOffset = new Vector3(0f, 0.9f, 0f) });

            s.Step("walk to the trader");
            yield return s.WaitUntil(() => !Recruits.IsWalking(hand), 120f, hand.Name + " reaches the trader");
            GameObject body = Recruits.Body(hand);
            float toTrader = Vector3.Distance(body.transform.position, Recruits.Trader().position);
            var footing = Recruits.Footing(body);
            s.Note("arrived", footing);
            s.Check(toTrader <= 6f, "stands within 6 m of the trader (" + toTrader.ToString("F1") + " m)");
            s.Check(footing.TryGetValue("gapToFloor", out object g) && Mathf.Abs((float)g) < 0.15f, "stands on the floor");
            yield return s.Orbit(H.Path(body.transform), new { name = "fired-arrived", distance = 3f, elevation = 20f, targetOffset = new Vector3(0f, 1f, 0f) });
        }
    }

    [Scenario("hiring.hire_walks_aboard", "goldrock_dhow_moored", Tags = "hiring,crew", Dirties = true)]
    public sealed class HireWalksAboardScenario : Scenario
    {
        public override string Description => "A recruit hired by the Gold Rock trader picks a rest spot on the moored dhow, walks from the trader round to the dock, leaps aboard by the mooring and goes on to that spot, rather than vanishing.";
        public override float TimeoutSec => 300f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("a recruit waiting by the trader");
            // Make room on the roster and a recruit at the trader: fire a deckhand, who walks there.
            yield return TaskKit.ReadyRole(s, ShipRole.Deckhand, 1);
            Crewman hand = mgr.Crew.FirstOrDefault(c => c.Role == ShipRole.Deckhand);
            s.Require(hand != null, "a deckhand aboard");
            Transform boat = TaskKit.ActiveTopBoat();
            s.Require(boat != null, "the dhow");
            PortDude dude = TaskKit.NearestPortDude(boat.position, out float dudeDistance);
            s.Require(dude != null && dudeDistance <= 100f, "the Gold Rock trader within 100 m");
            string port = dude.GetPort().GetPortName();
            yield return s.WaitUntil(() => Recruits.ActivePort() == port, 10f, "recruits out at " + port);
            mgr.FireCrew(hand);
            mgr.ClearCrewRestLocation(hand); // so the hire has to pick a new one
            yield return s.WaitUntil(() => Recruits.Body(hand) != null, 3f, "a body by the trader");
            yield return s.WaitUntil(() => !Recruits.IsWalking(hand), 120f, hand.Name + " reaches the trader");
            Vector3 recruitSpot = Recruits.Body(hand).transform.position;

            s.Step("hire " + hand.Name);
            // In person: the Captain stands in front of them (speech only shows near the camera).
            Transform trader = Recruits.Trader();
            Vector3 away = recruitSpot - trader.position;
            away.y = 0f;
            Vector3 stand = recruitSpot + (away.sqrMagnitude > 0.01f ? away.normalized : Vector3.forward) * 2f + Vector3.up * 1f;
            yield return s.Cmd("teleport", new { position = stand, lookAt = recruitSpot + Vector3.up * 1.4f });
            yield return s.Seconds(0.5f);
            // Every bark said (no chance roll), so an extra one on hiring would show.
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", true);
            long hireMark = s.TraceMark();
            s.Check((bool)TaskKit.Internal("PortRecruits", "TryHire", hand), "TryHire");
            s.Require(mgr.Crew.Contains(hand), "on the roster again");
            s.Check(Recruits.Body(hand) == null, "the recruit's body by the trader is gone at once");
            s.Check(mgr.TryGetCrewRestLocation(hand, out var restLocal, out _), "a rest spot aboard was picked");
            s.Note("restLocal", restLocal.ToString("F2"));
            s.Check(hand.CurrentTask?.Label == "Come aboard", "boarding (" + (hand.CurrentTask?.Label ?? "no task") + ")");
            yield return s.Frames(2);
            GameObject aboardBody = s.Body(hand);
            s.Require(aboardBody != null, "a body that walks aboard");
            float fromSpot = Vector3.Distance(aboardBody.transform.position, recruitSpot);
            s.Note("startFromRecruitSpot", fromSpot);
            s.Check(fromSpot < 1.5f, "they set off from where they stood by the trader (" + fromSpot.ToString("F1") + " m)");

            s.Step("thank the Captain");
            yield return s.Seconds(0.8f);
            var bubbles = (List<string>)TaskKit.Internal("ChatterSystem", "Bubbles", hand.Id);
            s.Note("thanksBubbles", bubbles);
            s.Check(bubbles.Count > 0, "they say their thanks");
            yield return s.Seconds(1f);
            var said = s.TraceSince(hireMark).Where(r => Equals(r["type"], "CrewSpoke") && Equals(Spoke(r)["CrewId"], hand.Id))
                .Select(r => Spoke(r)["Reason"] + ": " + r["text"]).ToList();
            s.Note("hireSaid", said);
            s.Check(said.Count == 1 && said[0].StartsWith("react.crew_hired"), "their thanks is all they say on hiring");
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", false);
            float stillFor = Vector3.Distance(s.Body(hand).transform.position, recruitSpot);
            s.Check(stillFor < 0.2f, "they stand still while thanking (" + stillFor.ToString("F2") + " m moved)");
            // Speech follows the drawn body: the pose speech uses is the body ashore, not the agent waiting on deck.
            const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            Type navType = H.Type("SailwindVirtualCrew.CrewNavigationCoordinator");
            object nav = navType.GetProperty("Instance", Any).GetValue(null, null);
            var args = new object[] { hand, Vector3.zero, Quaternion.identity };
            bool pose = (bool)navType.GetMethod("TryGetCrewWorldPose", Any).Invoke(nav, args);
            float speechOff = pose ? Vector3.Distance((Vector3)args[1], s.Body(hand).transform.position) : 99f;
            s.Check(speechOff < 0.05f, "speech is placed at the body ashore (" + speechOff.ToString("F2") + " m off)");
            yield return s.Orbit(H.Path(aboardBody.transform), new { name = "hire-thanks", distance = 3f, elevation = 15f, targetOffset = new Vector3(0f, 1.2f, 0f) });
            yield return s.Seconds(2.5f);
            float walked = Vector3.Distance(s.Body(hand).transform.position, recruitSpot);
            s.Check(walked > 0.5f, "then they set off (" + walked.ToString("F1") + " m)");
            yield return s.Orbit(H.Path(aboardBody.transform), new { name = "hire-walking", distance = 4f, elevation = 30f, targetOffset = new Vector3(0f, 0.9f, 0f) });

            s.Step("come aboard");
            yield return s.WaitUntil(() => hand.CurrentTask?.Label != "Come aboard", 150f, hand.Name + " comes aboard");
            aboardBody = s.Body(hand);
            s.Require(aboardBody != null, "a body aboard");
            Transform worldBoat = TaskKit.Internal("CrewBoatContextResolver", "GetActiveWorldBoat") as Transform;
            s.Require(worldBoat != null, "the dhow's world boat");
            Vector3 landedLocal = worldBoat.InverseTransformPoint(aboardBody.transform.position);
            s.Note("landedLocal", landedLocal.ToString("F2"));
            s.Check(landedLocal.magnitude < 15f, "they landed on the dhow");
            yield return s.WaitUntil(() =>
            {
                var b = s.Body(hand);
                if (b == null) return false;
                Vector3 local = worldBoat.InverseTransformPoint(b.transform.position);
                return new Vector2(local.x - restLocal.x, local.z - restLocal.z).magnitude < 0.6f;
            }, 40f, hand.Name + " reaches their rest spot");
            yield return s.Orbit(H.Path(s.Body(hand).transform), new { name = "hire-at-rest", distance = 3f, elevation = 25f, targetOffset = new Vector3(0f, 1f, 0f) });
        }

        private static Dictionary<string, object> Spoke(Dictionary<string, object> r) => (Dictionary<string, object>)r["data"];
    }
}
