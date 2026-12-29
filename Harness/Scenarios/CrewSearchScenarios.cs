using System.Collections;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    [Scenario("hiring.crew_search", "goldrock_dhow_moored", Tags = "hiring,crew", Dirties = true)]
    public sealed class CrewSearchScenario : Scenario
    {
        private const string Talk = "CrewSearchDialog";
        public override string Description => "The rumor man at the Gold Rock tavern tells of a crewman of the trade asked for, or remembers one for coin; the trader sends for one, who walks up. All are held through the weekly draw.";
        public override float TimeoutSec => 300f;

        private static string Answer(int choice) => (string)TaskKit.Internal(Talk, "HarnessAnswer", choice);
        private static string State() => (string)TaskKit.Internal(Talk, "State");
        private static string Hint() => TaskKit.Internal("CrewLookHint", "Showing") as string;

        private static int Row(string role) => ((IEnumerable)TaskKit.Internal("CrewSearch", "Roles")).Cast<RoleDefinition>().ToList().FindIndex(r => r.Id == role);

        private static IEnumerator Face(ScenarioContext s, Vector3 feet, Vector3 forward, float off)
        {
            Vector3 from = feet + new Vector3(forward.x, 0f, forward.z).normalized * off + Vector3.up;
            yield return s.Cmd("teleport", new { position = new[] { from.x, from.y, from.z }, lookAt = new[] { feet.x, feet.y + 1.3f, feet.z } });
            yield return s.Seconds(1.5f);
        }

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            var pools = mgr.PortPools;
            for (int i = 0; i < PlayerGold.currency.Length; i++) PlayerGold.currency[i] = 5000;

            s.Step("the rumor man");
            Port port = TaskKit.NearestPortDude(Camera.main.transform.position, out _).GetPort();
            var man = Object.FindObjectsOfType<TavernRumorsDude>().FirstOrDefault(d => Port.ports[d.portIndex] == port);
            s.Require(man != null, "a rumor man at " + port.GetPortName());
            var feet = (Vector3)TaskKit.Internal(Talk, "Feet", man);
            s.Note("rumorMan", H.Path(man.transform) + " at " + man.transform.position + ", feet " + feet);
            var area = man.GetComponent<Collider>();
            s.Note("area", area ? area.bounds.ToString() : "none");
            string hint = null;
            for (int turn = 0; turn < 8 && hint == null; turn++)
            {
                yield return Face(s, feet, Quaternion.Euler(0f, 45f * turn, 0f) * man.transform.forward, 1.6f);
                hint = Hint();
            }
            s.Check(hint != null && hint.Contains("ask about crew"), "looking at him offers it: " + hint);
            yield return s.Screenshot("rumor_hint", new { ui = true });

            s.Step("one waiting nearby");
            var near = ((IEnumerable)TaskKit.Internal("TradeDesk", "Neighbours", port)).Cast<Port>().ToList();
            s.Note("neighbours", near.Select(p => p.GetPortName()).ToList());
            s.Require(near.Count > 0, "Gold Rock has neighbours");
            foreach (var pool in pools.Pools.Values) pool.RemoveAll(c => c.Role == ShipRole.Quartermaster || c.Role == ShipRole.ChiefOfficer);
            foreach (var p in near.Concat(new[] { port }))
                pools.PoolAt(p.GetPortName(), p.hubPort).RemoveAll(c => c.Role == ShipRole.Quartermaster || c.Role == ShipRole.ChiefOfficer);
            var waiting = mgr.CreateRandomCrewman(ShipRole.Quartermaster);
            pools.PoolAt(near[0].GetPortName(), near[0].hubPort).Add(waiting);
            s.Equal("asking", (string)TaskKit.Internal(Talk, "HarnessAsk", false), "asked");
            s.Note("trades", State());
            yield return s.Seconds(0.5f);
            yield return s.Screenshot("trades", new { ui = true });
            string told = Answer(Row("Quartermaster"));
            s.Check(told.StartsWith("Told") && told.Contains(near[0].GetPortName()) && told.Contains("Quartermaster"), told);
            s.Check(pools.Holds.ContainsKey(waiting.Id), "and is held");
            Answer(0);
            s.Equal("closed", State(), "done");

            s.Step("one to be remembered");
            int coin = (int)port.region, before = PlayerGold.currency[coin];
            TaskKit.Internal(Talk, "HarnessAsk", false);
            string forgot = Answer(Row("ChiefOfficer"));
            s.Check(forgot.StartsWith("Forgotten") && !near.Any(p => forgot.Contains(p.GetPortName())), forgot);
            yield return s.Seconds(0.5f);
            yield return s.Screenshot("forgotten", new { ui = true });
            string clear = Answer(0);
            s.Check(clear.StartsWith("Told"), clear);
            s.Check(PlayerGold.currency[coin] < before, "paid " + (before - PlayerGold.currency[coin]));
            var found = pools.Pools.SelectMany(p => p.Value.Select(c => new { Port = p.Key, Crew = c })).Where(x => x.Crew.Role == ShipRole.ChiefOfficer && pools.Holds.ContainsKey(x.Crew.Id)).ToList();
            s.Check(found.Count == 1 && clear.Contains(found[0].Port), "they are where he said: " + string.Join(", ", found.Select(f => f.Port).ToArray()));
            Answer(0);
            PlayerGold.currency[coin] = 0;
            foreach (var f in found) pools.Pools[f.Port].Remove(f.Crew);
            TaskKit.Internal(Talk, "HarnessAsk", false);
            Answer(Row("ChiefOfficer"));
            s.Check(Answer(0).StartsWith("Forgotten"), "no coin, no memory");
            s.Equal("closed", Answer(1), "let it lie");
            PlayerGold.currency[coin] = 5000;

            s.Step("the trader");
            var trader = TaskKit.NearestPortDude(Camera.main.transform.position, out _).transform;
            yield return Face(s, trader.position, trader.forward, 2f);
            yield return s.WaitUntil(() => Recruits.Trader() != null, 15f, "recruits out");
            yield return s.WaitUntil(() => (bool)H.Get("SailwindVirtualCrew.ShoreNavMesh.IsReady"), 90f, "the town is surveyed");
            yield return s.Seconds(1f);
            s.Check((Hint() ?? "").Contains("commission crew"), "looking at him offers it: " + Hint());
            s.Equal("asking", (string)TaskKit.Internal(Talk, "HarnessAsk", true), "asked");
            string offer = Answer(Row("Navigator"));
            s.Check(offer.StartsWith("Price"), offer);
            yield return s.Seconds(0.5f);
            yield return s.Screenshot("commission", new { ui = true });
            var old = pools.PoolAt(port.GetPortName(), port.hubPort).ToList();
            before = PlayerGold.currency[coin];
            string sent = Answer(0);
            s.Check(sent.StartsWith("Told"), sent);
            s.Check(PlayerGold.currency[coin] < before, "paid " + (before - PlayerGold.currency[coin]));
            Answer(0);
            var hand = pools.PoolAt(port.GetPortName(), port.hubPort).Except(old).Single();
            s.Check(hand.Role == ShipRole.Navigator && hand.BaseDexterity >= 3 && hand.BaseIntelligence >= 3, "one who knows the trade");
            yield return s.WaitUntil(() => Recruits.Body(hand) != null, 5f, "they are about");
            float off = Vector3.Distance(Recruits.Body(hand).transform.position, trader.position);
            s.Check(Recruits.IsWalking(hand) && off > 8f, "walking, " + off.ToString("F0") + " m off");
            yield return s.WaitUntil(() => !Recruits.IsWalking(hand), 90f, "they arrive");
            off = Vector3.Distance(Recruits.Body(hand).transform.position, trader.position);
            s.Check(off < 6f, "and stand by the trader, " + off.ToString("F1") + " m off");
            yield return s.Screenshot("arrived");

            s.Step("the weekly draw");
            mgr.RefreshPortCrewPools();
            s.Check(pools.PoolAt(port.GetPortName(), port.hubPort).Contains(hand), "the one sent for stays");
            s.Check(pools.PoolAt(near[0].GetPortName(), near[0].hubPort).Contains(waiting), "and the one heard of");
        }
    }
}
