using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // The NavMesh sits a few centimetres above the deck (more where it curves), and the crew were drawn standing on it.
    // ProxyLogicAgent now puts their feet on the deck. This walks a crewman about both ways and measures the gap.

    public abstract class FeetOnDeckScenario : Scenario
    {
        public override string Description => "Walks a deckhand about the deck with their feet on the NavMesh and then on the deck, and measures the gap between the drawn feet and the walk colliders each frame: it all but closes, and the body never jumps in height.";
        public override float TimeoutSec => 420f;

        private const string Switch = "SailwindVirtualCrew.ProxyLogicAgent.FeetOnNavMesh";

        public override IEnumerator Run(ScenarioContext s)
        {
            object nav = H.Get("SailwindVirtualCrew.CrewNavigationCoordinator.Instance");
            Crewman hand = null;
            yield return s.ReadyCrew(ShipRole.Deckhand, c => hand = c);

            var before = new List<float>();
            var after = new List<float>();
            var stepsBefore = new List<float>();
            var steps = new List<float>();
            int walksBefore = 0, walksAfter = 0;
            try
            {
                // Turn about, so both cover the same decks: some spots can't be walked to (the crewman is moved there),
                // and from a closed compartment nowhere else can.
                s.Step("walk about, feet on the NavMesh and on the deck by turns");
                for (int walk = 0; walk < 40 && (before.Count < 300 || after.Count < 300); walk++)
                {
                    bool onNavMesh = walk % 2 == 0;
                    H.Set(Switch, onNavMesh);
                    var gaps = onNavMesh ? before : after;
                    int had = gaps.Count;
                    yield return Walk(s, nav, hand, gaps, onNavMesh ? stepsBefore : steps);
                    if (gaps.Count - had < 20) continue;
                    if (onNavMesh) walksBefore++; else walksAfter++;
                }
                s.Note("walks", "NavMesh " + walksBefore + ", deck " + walksAfter);
            }
            finally
            {
                H.Set(Switch, false);
            }

            s.Require(before.Count > 100 && after.Count > 100, "measured both walks (" + before.Count + ", " + after.Count + " frames)");
            float was = At(before, 0.5f), now = At(after, 0.5f);
            s.Note("gapBefore", "p50 " + was.ToString("F3") + " p95 " + At(before, 0.95f).ToString("F3"));
            s.Note("gapAfter", "p50 " + now.ToString("F3") + " p95 " + At(after, 0.95f).ToString("F3"));
            s.Note("verticalSpeedBefore", "p95 " + At(stepsBefore, 0.95f).ToString("F2") + " max " + At(stepsBefore, 1f).ToString("F2"));
            s.Note("verticalSpeedAfter", "p95 " + At(steps, 0.95f).ToString("F2") + " max " + At(steps, 1f).ToString("F2"));
            s.Check(At(steps, 1f) < 5f, "the body never jumps in height");
            s.Check(now <= 0.015f, "the feet are within 1.5 cm of the deck half the time (" + now.ToString("F3") + ", was " + was.ToString("F3") + ")");
            s.Check(At(after, 0.95f) <= At(before, 0.95f) + 0.005f, "and the worst of it is no worse");
        }

        private static float At(List<float> values, float share) =>
            values.Count == 0 ? 0f : values.OrderBy(v => v).ElementAt((int)(share * (values.Count - 1)));

        private static IEnumerator Walk(ScenarioContext s, object nav, Crewman hand, List<float> gaps, List<float> speeds)
        {
            var owner = new object();
            s.Require((bool)H.Call(nav, "TryBeginRandomDeckMovement", owner, hand, "harness walk", false), "the deckhand sets off");
            yield return null;
            var body = s.Body(hand);
            s.Require(body != null, "the deckhand has a body");
            var root = ((GameObject)H.Get(nav, "_proxyBoat.Root")).transform;
            Vector3 last = body.transform.localPosition;
            float end = Time.realtimeSinceStartup + 10f, still = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup < end && Time.realtimeSinceStartup < still + 2f)
            {
                yield return new WaitForEndOfFrame();
                Vector3 local = body.transform.localPosition;
                Vector3 moved = local - last;
                last = local;
                float across = new Vector2(moved.x, moved.z).magnitude;
                if (across < 0.001f || across > 0.5f) continue;
                still = Time.realtimeSinceStartup;
                if (Time.deltaTime > 0f) speeds.Add(Mathf.Abs(moved.y) / Time.deltaTime);
                if (Physics.Raycast(root.TransformPoint(local) + Vector3.up * 0.35f, Vector3.down, out var hit, 0.8f, 1 << root.gameObject.layer, QueryTriggerInteraction.Ignore))
                    gaps.Add(Mathf.Abs(hit.distance - 0.35f));
            }
            H.Call(nav, "Cancel", owner);
            yield return null;
        }
    }

    [Scenario("movement.feet_on_deck_dhow", "at_sea_crewed", Tags = "movement")]
    public sealed class FeetOnDeckDhow : FeetOnDeckScenario { }

    [Scenario("movement.feet_on_deck_junk", "at_sea_junk", Tags = "movement")]
    public sealed class FeetOnDeckJunk : FeetOnDeckScenario { }
}
