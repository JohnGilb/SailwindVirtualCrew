using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    [Scenario("flotilla.cargo", "goldrock_dhow_moored", Tags = "flotilla,cargo", Dirties = true)]
    internal sealed class FlotillaCargo : DockScenario
    {
        public override string Description => "Short: a sanbuq at a Gold Rock quay, her Supercargo aboard, is told to load: the crates on the dock are stowed in her painted area and not in the flagship's; talked to in person, her Supercargo sells them.";
        public override float TimeoutSec => 400f;

        private bool Command(string name, out string why)
        {
            var args = new object[] { CommandSource.Harness, Ship.Key, null };
            bool done = (bool)TaskKit.Internal("CrewCommands", name, args);
            why = args[2] as string;
            return done;
        }

        private static void Weigh(ShipItem crate, float times)
        {
            crate.mass *= times;
            crate.GetItemRigidbody().UpdateMass();
        }

        private string Working => TaskKit.Internal("RemoteCargo", "Doing", Ship.Key) as string;

        private static string Dialog(int? answer = null) =>
            (string)(answer.HasValue ? TaskKit.Internal("SupercargoTradeDialog", "HarnessAnswer", answer.Value) : TaskKit.Internal("SupercargoTradeDialog", "State"));

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return Bring(s, new Vector3(250f, 0f, -250f), 315f);
            string flagship = s.Mgr.CurrentVesselKey;
            if (!Ship.Order(s, "GoTo", 0f, 30, place: "scene:1")) yield break;
            yield return s.Seconds(1f);

            s.Step("alongside");
            // As a ship that came in while the Captain was away.
            foreach (string flag in new[] { "arrived", "atPort", "moored" }) H.Set(Order, flag, true);
            yield return Until(() => Fast >= 2, 90f);
            s.Require(Fast >= 2, "she is made fast: " + State());
            s.Check(!Command("FlotillaLoad", out string why) && why.Contains("Supercargo"), "refused without a Supercargo: " + why);
            var supercargo = new Crewman("Afar Supercargo", ShipRole.Supercargo, new System.Random(99));
            s.Mgr.Vessels.PostCrew(supercargo.Id, Ship.Key);
            s.Mgr.Roster.Add(supercargo);
            Ship.Crew.Add(supercargo);

            s.Step("no cargo area");
            var top = Ship.Top;
            object boat = TaskKit.Internal("CrewBoatContextResolver", "ResolveFor", top);
            var world = (Transform)H.Get(boat, "WorldBoat");
            object area = TaskKit.Internal("CargoAreaPainter", "GetArea", boat);
            s.Require(Convert.ToInt32(H.Get(area, "RunCount")) > 0, "the save has one painted aboard her: " + H.Get(area, "RunCount") + " runs");
            var areas = (IDictionary)H.Get("SailwindVirtualCrew.CargoAreaPainter.Areas");
            areas[Ship.Key] = Activator.CreateInstance(area.GetType(), true);
            s.Check(!Command("FlotillaLoad", out why) && why.Contains("cargo area"), "refused without it: " + why);
            areas[Ship.Key] = area;
            yield return Until(() => (bool)TaskKit.Internal("RemoteCrew", "IsAbout", supercargo), 30f);

            s.Step("load");
            PortDude dude = TaskKit.NearestPortDude(top.position, out float off);
            s.Require(dude != null && off < 150f, "the trader is " + off.ToString("F0") + " m off");
            int prefab = TaskKit.FindTradeCratePrefab();
            var crates = new List<ShipItem>();
            for (int i = 0; i < 4; i++)
            {
                Vector3 spot = dude.transform.position + dude.transform.rotation * new Vector3(1f + 1.1f * i, 1.2f, 2.5f);
                yield return s.Cmd("spawnItem", new { item = prefab.ToString(), position = spot });
                var crate = TaskKit.FindSpawned(prefab, spot, 1f);
                s.Require(crate != null, "crate " + i);
                if (crate.GetComponent<Good>()) crate.GetComponent<Good>().RegisterAsMissionless();
                crates.Add(crate);
            }
            yield return s.Seconds(2f);
            foreach (var extra in Ship.Crew.Where(c => c.Role == ShipRole.Deckhand).Skip(1).ToList())
            {
                s.Mgr.RemoveFromRoster(extra);
                Ship.Crew.Remove(extra);
            }
            s.Mgr.Settings.Supercargo.HireDockhands = true;
            var hull = top.GetComponent<Rigidbody>();
            float light = hull.mass, high = 0f;
            int waves = 0;
            // The sea lies at 0; the swell is averaged out.
            for (float until = Time.time + 10f; Time.time < until; waves++)
            {
                high += top.position.y;
                yield return null;
            }
            high /= waves;
            for (int i = 0; i < PlayerGold.currency.Length; i++) PlayerGold.currency[i] = 100000;
            string helped = null;
            s.Check(Command("FlotillaLoad", out why), "she loads: " + why);
            s.Check(!Command("FlotillaSell", out why), "and can't sell meanwhile: " + why);
            s.Equal(0, s.Mgr.HaulLoadTasks.Count(), "nothing for the flagship's crew");
            yield return Until(() => { if (Working != null && Working.Contains("dockhand")) helped = Working; return Working == null; }, 90f);
            s.Check(Working == null, "done: " + Working);
            s.Check(helped != null, "dockhands helped: " + helped);
            s.Check(PlayerGold.currency.Any(c => c < 100000), "and were paid: " + string.Join(", ", PlayerGold.currency.Select(c => (100000 - c).ToString()).ToArray()));
            s.Mgr.Settings.Supercargo.HireDockhands = false; // The sale's takings are looked at alone.
            int aboard = crates.Count(c => c && c.currentActualBoat == world);
            s.Check(aboard >= 1, aboard + " of 4 aboard her");
            s.Check(crates.All(c => c && (c.currentActualBoat == null || c.currentActualBoat == world)), "none aboard the flagship");
            var at = crates.Where(c => c.currentActualBoat == world).ToDictionary(c => c, c => world.InverseTransformPoint(c.transform.position));
            yield return s.Seconds(8f);
            s.Check(at.All(k => k.Key && k.Key.currentActualBoat == world && Vector3.Distance(world.InverseTransformPoint(k.Key.transform.position), k.Value) < 0.4f), "they lie where they were stowed: "
                + string.Join(", ", at.Select(k => k.Key ? Vector3.Distance(world.InverseTransformPoint(k.Key.transform.position), k.Value).ToString("F2") : "gone").ToArray()));
            float cargo0 = at.Keys.Sum(c => c.GetItemRigidbody().GetBody().mass);
            s.Check(Mathf.Abs(hull.mass - light - cargo0) < 0.1f * cargo0 + 5f, "she weighs what was loaded: " + light.ToString("F0") + " to " + hull.mass.ToString("F0") + ", crates " + cargo0.ToString("F0"));

            s.Step("heavy");
            // Lead for goods: the draught and heel are what is looked at.
            foreach (var crate in at.Keys) Weigh(crate, 100f);
            float low = 0f, heel = 0f;
            int seen0 = 0;
            yield return s.Seconds(12f);
            for (float until = Time.time + 10f; Time.time < until; seen0++)
            {
                low += top.position.y;
                heel = Mathf.Max(heel, Vector3.Angle(top.up, Vector3.up));
                yield return null;
            }
            s.Check(low / seen0 < high - 0.05f, "she lies lower: " + high.ToString("F2") + " to " + (low / seen0).ToString("F2") + " m, weighing " + hull.mass.ToString("F0"));
            s.Check(heel < 30f, "and heels no more than " + heel.ToString("F0") + " degrees");
            s.Check(hull.mass > light + 1500f, "by two tons: " + hull.mass.ToString("F0"));
            foreach (var crate in at.Keys) Weigh(crate, 0.01f);
            yield return s.Screenshot("loaded", new { target = H.Path(top.gameObject), distance = 18, elevation = 50, azimuth = 220 });

            s.Step("sell, in person");
            int currency = GameState.currentCurrency, before = PlayerGold.currency[currency];
            s.Equal("asking", (string)TaskKit.Internal("SupercargoTradeDialog", "AskAboutCargo", supercargo), "asked");
            string cargo = Dialog();
            s.Check(cargo.Contains("Plan") && cargo.Contains("Sell"), "about her cargo: " + cargo);
            s.Note("sell what", Dialog(1));
            string share = Dialog(0);
            s.Check(share.Contains("All of it  (" + aboard + ")"), "what is aboard her: " + share);
            Dialog(3);
            yield return Until(() => Working == null, 90f);
            s.Check(at.Keys.All(c => !c), "sold and gone");
            s.Check(PlayerGold.currency[currency] > before, "for " + (PlayerGold.currency[currency] - before));
            s.Check(Fast >= 2 && s.Mgr.CurrentVesselKey == flagship, "she lies where she was, and the Captain is where they were");

            s.Step("in view");
            var head = new object[] { supercargo, null, null };
            if ((bool)TaskKit.Internal("RemoteCrew", "TryGetPose", head))
            {
                Vector3 feet = (Vector3)head[1], from = feet + (Quaternion)head[2] * new Vector3(0f, 1.7f, 2.2f);
                yield return s.Cmd("teleport", new { position = new[] { from.x, from.y, from.z }, lookAt = new[] { feet.x, feet.y + 1.2f, feet.z } });
                string seen = null;
                for (float until = Time.realtimeSinceStartup + 2f; Time.realtimeSinceStartup < until && seen == null;)
                {
                    seen = (string)TaskKit.Internal("CrewChats", "LookedAtName");
                    yield return null;
                }
                s.Equal(supercargo.Name, seen, "looked at");
            }
            Finish(s);
        }
    }
}
