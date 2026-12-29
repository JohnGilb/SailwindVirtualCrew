using System.Collections;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>The navigator talks a reading through (SightNarration): the lines come first, then what the reading gave.</summary>
    [Scenario("speech.navigator_narrates", "at_sea_crewed", Tags = "chatter,navigation", Dirties = true)]
    public sealed class NavigatorNarratesScenario : Scenario
    {
        public override string Description => "With every bark said, a chronocompass and a chip log reading are talked through in lines of their own, from the section for the navigator's Intelligence as it is now (1 when exhausted), and the fix is said after them, not lost.";
        public override float TimeoutSec => 120f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            TaskKit.Internal("ChatterSystem", "SetAlwaysBark", true);
            try
            {
                yield return s.Cmd("crew", new { action = "wake", role = "Navigator", shift = "AdHoc" });
                var nav = mgr.Navigator;
                s.Require(nav != null, "a navigator");
                foreach (var instrument in new[] { Instruments.Chronocompass, Instruments.ChipLog })
                {
                    s.Step(instrument.Label);
                    mgr.CancelBoardTasks<NavigateTask>("scenario");
                    ((IDictionary)H.Get(mgr.NavigatorLog, "_toolCooldownEnd")).Clear();
                    yield return s.Seconds(9f);   // done with whatever they said last
                    TaskKit.Internal("ChatterSystem", "ResetGate");
                    string key = BarkKeys.ByWits(BarkKeys.Narrate(instrument.Id), nav.Intelligence)[0];
                    string result = instrument.MeasuresSpeed ? "bark.nav.log" : "bark.nav.fix";
                    long mark = s.TraceMark();
                    s.Require(mgr.TryAddNavigateRequest(instrument, out string why, requireTimeWindow: false), "ordered (" + why + ")");
                    yield return s.WaitUntil(() => SpeechKit.Spoke(s, mark, r => r == result).Count > 0, 30f, "[" + result + "] is said");
                    var said = SpeechKit.Spoke(s, mark, r => r == result || r.StartsWith("bark.nav."));
                    s.Note(instrument.Label, string.Join(" | ", said.Select(SpeechKit.Describe).ToArray()));
                    var reasons = said.Select(l => (string)SpeechKit.Data(l)["Reason"]).ToList();
                    s.Check(reasons.Count(r => r == key) >= 2, "talked through in two lines or more from [" + key + "]");
                    s.Check(reasons.Last() == result, "and what it gave comes last");
                }
            }
            finally
            {
                TaskKit.Internal("ChatterSystem", "SetAlwaysBark", false);
            }
        }
    }
}
