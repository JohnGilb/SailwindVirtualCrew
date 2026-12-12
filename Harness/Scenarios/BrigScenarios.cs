using System.Collections;
using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // The brig (BOAT medi medium) has two helm options in the shipyard (part 13): helm 1 on the main deck
    // (helm_base__bottom) and helm 2 on the quarterdeck (helm_base__top). Only the installed one is active.

    [Scenario("piloting.brig_helm_refit", "goldrock_brig_crewed", Tags = "piloting,brig")]
    public sealed class BrigHelmRefit : Scenario
    {
        private const int HelmPart = 13;
        private const float AtWheel = 2.5f;

        public override string Description =>
            "Issue #69: on the brig, swapping the helm between the main deck and the quarterdeck mid-game moves the pilot to the installed wheel and the autopilot steers it.";
        public override float TimeoutSec => 200f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("pilot on the helm");
            if (mgr.ActivePilotTask == null)
            {
                Crewman chosen = null;
                yield return s.ReadyCrew(ShipRole.Pilot, c => chosen = c);
                mgr.StartPilot(chosen);
            }
            s.Require(mgr.ActivePilotTask != null, "a pilot is on duty");

            yield return CheckAtHelm(s, "helm_base__bottom");

            s.Step("refit to helm 2 (quarterdeck)");
            SetHelm(1);
            yield return CheckAtHelm(s, "helm_base__top");

            s.Step("refit back to helm 1 (main deck)");
            SetHelm(0);
            yield return CheckAtHelm(s, "helm_base__bottom");
        }

        private static void SetHelm(int option)
        {
            var parts = GameState.currentBoat.GetComponentInParent<BoatCustomParts>();
            parts.availableParts[HelmPart].activeOption = option;
            parts.RefreshParts();
        }

        private static GPButtonSteeringWheel ActiveWheel() =>
            GameState.currentBoat.GetComponentsInChildren<GPButtonSteeringWheel>().FirstOrDefault();

        private static IEnumerator CheckAtHelm(ScenarioContext s, string helmOption)
        {
            var mgr = s.Mgr;
            var wheel = ActiveWheel();
            s.Require(wheel && wheel.transform.parent.name == helmOption, "installed wheel is " + helmOption);

            // Shift changes may hand the helm to another pilot meanwhile, so ask for the pilot each frame.
            yield return s.WaitUntil(() =>
            {
                var body = s.Body(mgr.ActivePilotTask?.AssignedCrewman);
                return body && Vector3.Distance(body.transform.position, wheel.transform.position) < AtWheel;
            }, 60f, "pilot at the " + helmOption + " wheel");

            // Autopilot is internal to the mod: read it by reflection path.
            yield return s.WaitUntil(() => ReferenceEquals(H.Get("SailwindVirtualCrew.Autopilot.Instance.steeringWheel"), wheel),
                10f, "autopilot steers the " + helmOption + " wheel");
            s.Note("pilotAt_" + helmOption, s.Body(mgr.ActivePilotTask.AssignedCrewman).transform.position - wheel.transform.position);
        }
    }
}
