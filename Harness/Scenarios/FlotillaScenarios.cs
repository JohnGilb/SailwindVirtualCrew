using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    // The flotilla (docs/Flotilla.md): the Captain's other ships, crewed and worked while the Captain is elsewhere.

    [Scenario("flotilla.groundwork", "beside_port_trader", Tags = "flotilla,hiring,crew", Dirties = true)]
    public sealed class FlotillaGroundwork : Scenario
    {
        public override string Description => "Phase 0: with a second ship in Gold Rock bought, a recruit asks where they'll work and is posted to her, away from the flagship; posting brings them back; a ship out of reach can't be chosen; a rig is read without touching the manager's, an unattended ship's halyard is worked from afar, and a furled sail can be scored as if hoisted.";
        public override float TimeoutSec => 240f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            s.Step("a second ship");
            yield return s.WaitUntil(() => Recruits.ActivePort() != null && Recruits.All().Count > 1, 15f, "recruits out at the trader");
            yield return s.WaitUntil(() => mgr.CurrentVesselKey != null && mgr.AllSails.Count > 0, 15f, "the flagship is scanned");
            string flagship = mgr.CurrentVesselKey;
            Transform home = TaskKit.ActiveTopBoat();
            var boats = Object.FindObjectsOfType<BoatRefs>().Where(b => b && b.boatModel && b.GetComponent<SaveableObject>()).ToList();
            s.Note("hulls", boats.Select(b => b.name + ": " + (b.GetComponent<Rigidbody>() ? b.GetComponent<Rigidbody>().mass.ToString("F0") : "?") + " kg").Distinct().ToList());
            s.Note("near", boats.OrderBy(b => Vector3.Distance(b.transform.position, Camera.main.transform.position)).Take(8)
                .Select(b => b.name + " " + Vector3.Distance(b.transform.position, Camera.main.transform.position).ToString("F0") + " m, sails "
                    + b.GetComponentsInChildren<Sail>().Length + (b.GetComponent<PurchasableBoat>() ? ", for sale" : "") + (b.transform == home ? ", flagship" : "")).ToList());
            BoatRefs other = boats.Where(b => b.transform != home && b.GetComponent<PurchasableBoat>())
                .OrderBy(b => Vector3.Distance(b.transform.position, home.position)).FirstOrDefault();
            s.Require(other != null && Vector3.Distance(other.transform.position, Camera.main.transform.position) < 1800f, "another ship within reach");
            var saveable = other.GetComponent<SaveableObject>();
            bool wasOwned = saveable.extraSetting; // this fixture's Captain owns her already
            saveable.extraSetting = false;
            TaskKit.Internal("VesselIdentity", "InvalidateOwned");
            s.Check(!(bool)H.Get("SailwindVirtualCrew.FlotillaShips.AsksWhere"), "with one ship a recruit doesn't ask where");
            saveable.extraSetting = true;
            TaskKit.Internal("VesselIdentity", "InvalidateOwned");
            string second = (string)TaskKit.Internal("VesselIdentity", "KeyFor", other.transform);
            s.Note("ships", flagship + " and " + second + " (" + other.name + ", " + TaskKit.Internal("FlotillaShips", "SizeOf", second) + ", needs " + TaskKit.Internal("FlotillaShips", "Needs", second) + ")");
            s.Check((bool)H.Get("SailwindVirtualCrew.FlotillaShips.AsksWhere"), "with two in reach they do");

            s.Step("where will I be working?");
            Crewman pick = Recruits.All().First(c => c.Role != ShipRole.ChiefOfficer);
            s.Check((bool)TaskKit.Internal("HiringDialog", "Ask", pick), "the recruit asks");
            yield return s.Seconds(1f);
            string state = (string)TaskKit.Internal("HiringDialog", "State");
            s.Note("asked", state);
            s.Check(state.Contains("asking (choice 0)") && state.Contains("(this ship)"), "the flagship is first and chosen");
            yield return s.Screenshot("where-will-i-be-working", new { ui = true });
            var choices = ((IEnumerable)TaskKit.Internal("FlotillaShips", "HireChoices", pick.Role)).Cast<object>().ToList();
            int at = choices.FindIndex(c => (string)H.Get(c, "Key") == second);
            s.Require(at > 0, "the second ship is among the answers");
            int aboard = mgr.Crew.Count;
            TaskKit.Internal("HiringDialog", "HarnessAnswer", at);
            s.Check(mgr.Roster.All.Contains(pick), pick.Name + " is on the roster");
            s.Check(!mgr.Crew.Contains(pick) && mgr.Crew.Count == aboard, "but not aboard the flagship");
            s.Equal(second, mgr.Vessels.PostedVessel(pick.Id), "posted to the second ship");
            yield return s.Seconds(1f);
            s.Equal("closed", (string)TaskKit.Internal("HiringDialog", "State"), "the question is over");

            s.Step("posting");
            s.Check(mgr.PostCrew(pick, null, out string why), "called back to the Captain (" + why + ")");
            s.Check(mgr.Crew.Contains(pick), "and aboard");
            s.Check(mgr.PostCrew(pick, second, out why) && !mgr.Crew.Contains(pick), "posted again, and gone (" + why + ")");
            s.Check(!mgr.PostCrew(pick, "vessel#999999", out why), "no posting to a ship that isn't there (" + why + ")");
            var window = Object.FindObjectOfType<ShipManagementWindow>();
            if (window)
            {
                foreach (var w in Object.FindObjectsOfType<SailwindVirtualCrew.UI.KitWindow>())
                    if (w != window) H.Call(w, "SetVisible", false);
                H.Call(window, "SetVisible", true);
                H.Set("SailwindVirtualCrew.WindowLayoutUtility._modLayerVisible", true);
                window.SetPosition(300f, 60f, 0f);
                yield return s.Seconds(1f);
                yield return s.Screenshot("ship-management", new { ui = true });
                H.Set("SailwindVirtualCrew.WindowLayoutUtility._modLayerVisible", false);
                H.Call(window, "SetVisible", false);
            }

            // The flagship lies unattended while the Captain is at the trader, and is read and worked as a remote vessel is.
            s.Step("a rig read and worked from afar");
            var before = mgr.AllSails.ToList();
            object rig = TaskKit.Internal("VesselScanner", "Read", home, home.GetComponent<BoatRefs>().boatModel);
            s.Require(rig != null, "her rig is read");
            var sails = ((IEnumerable)H.Get(rig, "Sails")).Cast<ICommonSailActions>().ToList();
            s.Note("herSails", sails.Select(x => x.getDefaultIdentifier()).ToList());
            s.Check(sails.Count > 0 && sails.All(x => x.getRealSail().transform.IsChildOf(home)), "her own sails");
            s.Check(mgr.AllSails.SequenceEqual(before) && mgr.CurrentVesselKey == flagship, "the manager's own sails are untouched");
            s.Check(sails.Select(x => x.getDefaultIdentifier()).SequenceEqual(before.Where(x => x.getRealSail() != null).Select(x => x.getDefaultIdentifier())), "the same sails the scan gave the manager");

            var sail = sails.FirstOrDefault(x => x.getHalyardWinch() && x.getHalyardWinch().rope && (x is SimpleSail || x is DualSheetSail));
            s.Require(sail != null, "a sail with a halyard");
            var asIs = SailTrimSolver.PlanIdeal(sail);
            var hoisted = SailTrimSolver.PlanIdeal(sail, 1f);
            s.Note("score", "unrolled " + sail.getRealSail().currentUnroll.ToString("F2") + ": as it is " + asIs.TargetScore.ToString("F1")
                + ", at full hoist " + hoisted.TargetScore.ToString("F1") + " " + hoisted.Reason);
            s.Check(hoisted.Valid, "a furled sail can be scored as if hoisted");
            s.Check(sail.getRealSail().currentUnroll > 0.05f || Mathf.Abs(hoisted.TargetScore) > Mathf.Abs(asIs.TargetScore) + 0.1f, "and scores differently for it");

            var winch = sail.getHalyardWinch();
            float length = winch.rope.currentLength;
            var target = new WinchTarget(winch, length < 0.5f ? 0.6f : 0.3f);
            TaskKit.Internal("RemoteWinches", "Work", target);
            yield return s.WaitUntil(() => Mathf.Abs(winch.rope.currentLength - target.TargetLength) < 0.05f, 40f, "her halyard is worked with nobody near", timeScale: 3f);
            s.Note("halyard", length.ToString("F2") + " -> " + winch.rope.currentLength.ToString("F2"));
            TaskKit.Internal("RemoteWinches", "Release", winch);
            s.Check(!mgr.crewWinchInstructions.ContainsKey(winch), "nothing of hers among the flagship's winches");

            mgr.RemoveFromRoster(pick);
            s.Check(mgr.Vessels.PostedVessel(pick.Id) == null, "off the roster, the posting is forgotten");
            saveable.extraSetting = wasOwned;
            TaskKit.Internal("VesselIdentity", "InvalidateOwned");
        }
    }

    /// <summary>A second ship in open water near the flagship, crewed, for the flotilla scenarios.</summary>
    internal sealed class SecondShip
    {
        internal Transform Top;
        internal Rigidbody Body;
        internal string Key;
        internal BoatDamage Damage;
        internal List<Crewman> Crew;
        internal object Captain => TaskKit.Internal("FlotillaService", "CaptainOf", Key);
        internal float Heading => Top.eulerAngles.y;
        internal float Speed => Vector3.Dot(Body.velocity, Top.forward);
        internal float Heel => Mathf.Asin(Mathf.Clamp(Top.right.y, -1f, 1f)) * Mathf.Rad2Deg;
        internal string Doing => (string)H.Get(Captain, "Doing");
        internal object Sails => H.Get(Captain, "Sails");

        internal string State(float from) => (Time.time - from).ToString("F0") + " s: heading " + Heading.ToString("F0") + ", " + Speed.ToString("F2") + " m/s, heel " + Heel.ToString("F1")
            + (Captain == null ? ", no captain" : ", for " + ((float)H.Get(Captain, "SteeringFor")).ToString("F0") + ", push " + ((float)H.Get(Captain, "PushAhead")).ToString("F2") + " turn "
                + ((float)H.Get(Captain, "PushTurn")).ToString("F2") + ", sails " + H.Get(Sails, "SailsSet") + ", jobs " + H.Get(Sails, "JobsLeft") + ", " + Doing);

        internal static IEnumerator Bring(ScenarioContext s, string boat, Vector3 off, float heading, System.Action<SecondShip> got)
        {
            var mgr = s.Mgr;
            yield return s.WaitUntil(() => mgr.CurrentVesselKey != null && mgr.AllSails.Count > 0, 15f, "the flagship is scanned");
            var found = Resources.FindObjectsOfTypeAll<PurchasableBoat>().FirstOrDefault(b => b.gameObject.scene.IsValid() && b.name == boat);
            s.Require(found != null, boat + " is in the world");
            found.GetComponent<SaveableObject>().extraSetting = true;
            found.gameObject.SetActive(true);
            TaskKit.Internal("VesselIdentity", "InvalidateOwned");
            yield return s.Seconds(12f);
            var ship = new SecondShip
            {
                Top = found.transform, Body = found.GetComponent<Rigidbody>(), Damage = found.GetComponent<BoatDamage>(),
                Key = (string)TaskKit.Internal("VesselIdentity", "KeyFor", found.transform),
            };
            found.GetComponent<BoatMooringRopes>().UnmoorAllRopes();
            Vector3 at = TaskKit.ActiveTopBoat().position + off;
            at.y = ship.Top.position.y;
            ship.Put(at, heading);
            yield return s.WaitUntil(() => !ship.Body.isKinematic, 20f, "the game sails her there");
            yield return s.Seconds(5f);
            ship.Damage.waterLevel = 0f;
            ship.Damage.hullDamage = 0f;
            ship.Crew = new List<Crewman>();
            var roles = new[] { ShipRole.Pilot, ShipRole.Navigator, ShipRole.Lookout, ShipRole.Quartermaster, ShipRole.ChiefOfficer, ShipRole.Deckhand, ShipRole.Deckhand, ShipRole.Deckhand };
            for (int i = 0; i < roles.Length; i++)
            {
                var c = new Crewman("Afar " + (char)('A' + i), roles[i], new System.Random(i + 1));
                mgr.Vessels.PostCrew(c.Id, ship.Key);
                mgr.Roster.Add(c);
                ship.Crew.Add(c);
            }
            got(ship);
        }

        // Hull and anchor together, or the anchor is left behind.
        internal void Put(Vector3 at, float heading)
        {
            var anchor = Top.GetComponent<BoatMooringRopes>().GetAnchorController()?.joint;
            Vector3 hung = anchor ? Top.InverseTransformPoint(anchor.transform.position) : Vector3.zero;
            var turn = Quaternion.Euler(0f, heading, 0f);
            Top.SetPositionAndRotation(at, turn);
            Body.position = at;
            Body.rotation = turn;
            if (!Body.isKinematic) Body.velocity = Body.angularVelocity = Vector3.zero;
            SafetyMonitor.Moved(Body);
            if (!anchor) return;
            var weight = anchor.GetComponent<Rigidbody>();
            anchor.transform.position = weight.position = Top.TransformPoint(hung);
            if (!weight.isKinematic) weight.velocity = Vector3.zero;
            SafetyMonitor.Moved(weight);
        }

        internal bool Order(ScenarioContext s, string kind, float heading, int days, bool expected = true)
        {
            var args = new object[] { CommandSource.Harness, Key, System.Enum.Parse(typeof(FlotillaOrderKind), kind), heading, days, null };
            bool given = (bool)TaskKit.Internal("CrewCommands", "FlotillaOrder", args);
            s.Check(given == expected, (expected ? "ordered " : "refused ") + kind + " " + heading.ToString("F0") + (given ? "" : ": " + ReasonNow()));
            return given;
        }

        internal string ReasonNow()
        {
            var m = typeof(VirtualCrewManager).Assembly.GetType("SailwindVirtualCrew.FlotillaService").GetMethod("Answers", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var args = new object[] { Key, null };
            m.Invoke(null, args);
            return args[1] as string;
        }
    }

    [Scenario("flotilla.sails_alone", "at_sea_crewed", Tags = "flotilla,sailing", Dirties = true)]
    public sealed class FlotillaSailsAlone : Scenario
    {
        public override string Description => "Phase 1: a sanbuq near the flagship holds four headings under her own crew, one of them too close to the wind; lies to and keeps her place; gets out of irons; stays under 30 degrees of heel in a storm, taking on no water; and when her time is up, waits.";
        public override float TimeoutSec => 1500f;

        private const float Wind = 45f;

        public override IEnumerator Run(ScenarioContext s)
        {
            SecondShip ship = null;
            yield return SecondShip.Bring(s, "BOAT dhow medium (20)", new Vector3(250f, 0f, 350f), 135f, x => ship = x);
            s.Note("ship", ship.Key + ", " + ship.Body.mass.ToString("F0") + " kg, " + ship.Top.GetComponentsInChildren<Sail>().Length + " sails");
            var trace = new List<string>();
            float start = Time.time;

            s.Step("what she refuses");
            s.Mgr.Vessels.PostCrew(ship.Crew[0].Id, null);
            ship.Order(s, "HoldHeading", 135f, 30, expected: false);
            s.Note("short of a pilot", ship.ReasonNow());
            s.Mgr.Vessels.PostCrew(ship.Crew[0].Id, ship.Key);

            // Across the wind, down it, across it on the other side, and one too close to it.
            foreach (var leg in new[] { new { Order = 135f, Steer = 135f }, new { Order = 225f, Steer = 225f }, new { Order = 330f, Steer = 330f }, new { Order = 30f, Steer = -1f } })
            {
                s.Step("hold " + leg.Order.ToString("F0"));
                if (!ship.Order(s, "HoldHeading", leg.Order, 30)) yield break;
                trace.Add("--- hold " + leg.Order.ToString("F0"));
                float begun = Time.time, speeds = 0f, worst = 0f, heel = 0f;
                int n = 0;
                float next = 0f;
                while (Time.time - begun < 85f)
                {
                    yield return null;
                    if (Time.time < next) continue;
                    next = Time.time + 1f;
                    heel = Mathf.Max(heel, Mathf.Abs(ship.Heel));
                    if (Mathf.RoundToInt(Time.time - begun) % 10 == 0) trace.Add(ship.State(start));
                    if (Time.time - begun < 55f) continue;
                    speeds += ship.Speed;
                    n++;
                    worst = Mathf.Max(worst, Mathf.Abs(Mathf.DeltaAngle(ship.Heading, (float)H.Get(ship.Captain, "SteeringFor"))));
                }
                float steer = (float)H.Get(ship.Captain, "SteeringFor");
                s.Note("held " + leg.Order.ToString("F0"), "steering " + steer.ToString("F0") + ", furthest off " + worst.ToString("F1") + ", " + (speeds / n).ToString("F2") + " m/s, most heel " + heel.ToString("F1")
                    + ", " + H.Get(ship.Sails, "SailsSet") + " sails; plan: " + H.Get(ship.Sails, "LastPlan"));
                System.IO.File.WriteAllLines(System.IO.Path.Combine(s.Dir, "trace.txt"), trace.ToArray());
                if (leg.Steer >= 0f) s.Near(leg.Steer, steer, 1f, "she steers as ordered");
                else s.Check((bool)H.Get(ship.Captain, "CloseHauled") && Mathf.Abs(Mathf.DeltaAngle(steer, Wind)) > 30f, "she sails close-hauled, as near as she can");
                s.Check(worst < 10f, "she holds it within 10 degrees (" + worst.ToString("F1") + ")");
                s.Check(speeds / n > 0.8f, "and sails (" + (speeds / n).ToString("F2") + " m/s)");
                s.Check((int)H.Get(ship.Sails, "SailsSet") > 0, "under sail");
                s.Check(heel < 25f, "without heeling far (" + heel.ToString("F1") + ")");
            }
            yield return s.Screenshot("under-way", new { target = H.Path(ship.Top.gameObject), distance = 45, elevation = 15, azimuth = 220 });

            s.Step("stop");
            ship.Order(s, "Stop", 0f, 30);
            trace.Add("--- stop");
            yield return s.WaitUntil(() => (int)H.Get(ship.Sails, "SailsSet") == 0 && ship.Body.velocity.magnitude < 0.7f, 120f, "her sails are in and her way is off");
            yield return s.Seconds(20f);
            Vector3 place = Real(ship);
            for (int i = 0; i < 6; i++) { yield return s.Seconds(10f); trace.Add(ship.State(start) + ", " + Flat(Real(ship) - place).ToString("F1") + " m off"); }
            System.IO.File.WriteAllLines(System.IO.Path.Combine(s.Dir, "trace.txt"), trace.ToArray());
            s.Check(Flat(Real(ship) - place) < 10f, "she keeps her place in 8 m/s of wind (" + Flat(Real(ship) - place).ToString("F1") + " m in a minute)");
            s.Equal("lying to", ship.Doing, "and says so");

            s.Step("out of irons");
            ship.Put(ship.Top.position, Wind);
            yield return s.Seconds(2f);
            ship.Order(s, "HoldHeading", Wind, 30);
            trace.Add("--- irons");
            float irons = Time.time;
            while (Time.time - irons < 90f && (Mathf.Abs(Mathf.DeltaAngle(ship.Heading, Wind)) < 30f || ship.Speed < 0.8f))
            {
                yield return s.Seconds(3f);
                trace.Add(ship.State(start));
            }
            System.IO.File.WriteAllLines(System.IO.Path.Combine(s.Dir, "trace.txt"), trace.ToArray());
            s.Check(Time.time - irons < 90f, "she is sailing again from head to wind in " + (Time.time - irons).ToString("F0") + " s");

            s.Step("a storm");
            ship.Order(s, "HoldHeading", 135f, 30);
            yield return s.Seconds(60f);
            trace.Add("--- storm");
            ship.Damage.waterLevel = 0.05f;
            yield return s.Seconds(1f);
            float water = ship.Damage.waterLevel;
            yield return s.Cmd("wind", new { from = Wind, speed = 30f, freeze = true });
            float most = 0f, at = 0f, rose = 0f, t0 = Time.time, log = 0f;
            while (Time.time - t0 < 180f)
            {
                yield return new WaitForFixedUpdate();
                float h = Mathf.Abs(ship.Heel);
                if (h > most) { most = h; at = Time.time - t0; }
                rose = Mathf.Max(rose, ship.Damage.waterLevel - water);
                if (Time.time > log) { log = Time.time + 5f; trace.Add(ship.State(start) + ", water " + ship.Damage.waterLevel.ToString("F3")); }
            }
            System.IO.File.WriteAllLines(System.IO.Path.Combine(s.Dir, "trace.txt"), trace.ToArray());
            s.Note("storm", "most heel " + most.ToString("F1") + " after " + at.ToString("F0") + " s; plan: " + H.Get(ship.Sails, "LastPlan"));
            s.Check(most < 30f, "she never heels past 30 degrees in 30 m/s (" + most.ToString("F1") + ")");
            s.Check(Mathf.Abs(ship.Heel) < 25f, "and sail comes off until she stands up (" + ship.Heel.ToString("F1") + ")");
            s.Check(rose <= 1e-4f, "no water comes aboard (" + rose.ToString("F4") + ")");
            yield return s.Screenshot("storm", new { target = H.Path(ship.Top.gameObject), distance = 45, elevation = 15, azimuth = 220 });
            yield return s.Cmd("wind", new { from = Wind, speed = 8f, freeze = true });

            s.Step("her time is up");
            H.Set(H.Get(ship.Captain, "Order"), "endsAtHours", 0.001);
            yield return s.WaitUntil(() => (bool)H.Get(H.Get(ship.Captain, "Order"), "finished"), 5f, "the order ends");
            yield return s.WaitUntil(() => (int)H.Get(ship.Sails, "SailsSet") == 0, 120f, "she takes in her sails and waits");
            foreach (var c in ship.Crew) s.Mgr.RemoveFromRoster(c);
        }

        private static Vector3 Real(SecondShip ship) => FloatingOriginManager.instance.ShiftingPosToRealPos(ship.Top.position);
        private static float Flat(Vector3 v) => new Vector2(v.x, v.z).magnitude;
    }

    [Scenario("flotilla.boarding", "at_sea_crewed", Tags = "flotilla,sailing", Dirties = true)]
    public sealed class FlotillaBoarding : Scenario
    {
        public override string Description => "Phase 1: the Flotilla window gives an order; a ship under way can't lose the crew she needs; her order outlives a save; boarded, she is handed over with her heading to her own pilot; left again, she lies to. A ship moored or with too few crew is left alone.";
        public override float TimeoutSec => 420f;

        public override IEnumerator Run(ScenarioContext s)
        {
            var mgr = s.Mgr;
            string home = null;
            Transform homeTop = TaskKit.ActiveTopBoat();
            SecondShip ship = null;
            yield return SecondShip.Bring(s, "BOAT dhow medium (20)", new Vector3(120f, 0f, 120f), 135f, x => ship = x);
            home = mgr.CurrentVesselKey;

            s.Step("the window");
            var window = Object.FindObjectOfType<FlotillaWindow>();
            s.Require(window, "there is a Flotilla window");
            foreach (var w in Object.FindObjectsOfType<SailwindVirtualCrew.UI.KitWindow>())
                if (w != window) H.Call(w, "SetVisible", false);
            H.Call(window, "SetVisible", true);
            H.Set("SailwindVirtualCrew.WindowLayoutUtility._modLayerVisible", true);
            window.SetPosition(300f, 60f, 0f);
            yield return s.Seconds(1.5f);
            var rows = ((IEnumerable)H.Get(window, "_rows")).Cast<object>().ToList();
            s.Note("ships listed", rows.Select(r => (string)H.Get(r, "Key")).ToList());
            s.Check(rows.Any(r => (string)H.Get(r, "Key") == ship.Key), "she is listed");
            s.Check(rows.All(r => (string)H.Get(r, "Key") != home), "the flagship isn't");
            H.Set(window, "_heading", 135f);
            H.Call(window, "Order", ship.Key, FlotillaOrderKind.HoldHeading);
            yield return s.WaitUntil(() => ship.Captain != null && (bool)H.Get(ship.Captain, "Live"), 5f, "her captain takes the order");
            yield return s.Seconds(25f);
            yield return s.Screenshot("window", new { ui = true });
            H.Set("SailwindVirtualCrew.WindowLayoutUtility._modLayerVisible", false);
            H.Call(window, "SetVisible", false);

            s.Step("crew she can't spare");
            s.Check(!(bool)TaskKit.Internal("CrewCommands", "PostCrew", CommandSource.Harness, ship.Crew[0], null, null), "her only pilot can't be called away under way");
            s.Equal(ship.Key, mgr.Vessels.PostedVessel(ship.Crew[0].Id), "and stays posted");

            s.Step("the order is saved");
            string json = (string)TaskKit.Internal("ModSaveIO", "ToJson", TaskKit.Internal("ModSaveIO", "Capture"));
            int at = json.IndexOf("flotillaOrder\":{", System.StringComparison.Ordinal);
            if (at < 0) at = json.IndexOf("flotillaOrder\": {", System.StringComparison.Ordinal);
            s.Check(at > 0, "it is in the save");
            s.Note("saved", at > 0 ? json.Substring(at, System.Math.Min(160, json.Length - at)) : "not found");

            s.Step("boarding her under way");
            var wheel = ship.Top.GetComponentsInChildren<GPButtonSteeringWheel>().First(w => w.attachedRudder && w.attachedRudder.GetComponent<Rudder>());
            s.Check((bool)H.Get(wheel, "locked") && wheel.attachedRudder.spring.spring > 1000f, "her wheel is held");
            s.Require(SwitchBoats.TryDeckPoint(ship.Top.GetComponent<BoatRefs>(), out Vector3 deck), "a place on her deck");
            yield return s.Cmd("teleport", new { position = deck });
            yield return s.WaitUntil(() => GameState.currentBoat && GameState.currentBoat.IsChildOf(ship.Top), 20f, "aboard");
            yield return s.WaitUntil(() => mgr.CurrentVesselKey == ship.Key, 15f, "she is the flagship");
            s.Check(TaskKit.Internal("FlotillaService", "OrderOf", ship.Key) == null && ship.Captain == null, "her order is over");
            yield return s.WaitUntil(() => mgr.ActivePilotTask != null, 15f, "her pilot has the helm");
            yield return s.Seconds(20f);
            s.Note("after boarding", "heading " + ship.Heading.ToString("F0") + ", " + ship.Speed.ToString("F1") + " m/s, sails " + mgr.AllSails.Count);
            s.Near(0f, Mathf.DeltaAngle(ship.Heading, 135f), 8f, "and goes on as she was ordered");
            s.Check(TaskKit.Internal("FlotillaService", "OrderOf", home) == null, "the ship left behind has no crew of her own, so no order");

            s.Step("leaving her");
            s.Require(SwitchBoats.TryDeckPoint(homeTop.GetComponent<BoatRefs>(), out deck), "a place on the first ship's deck");
            yield return s.Cmd("teleport", new { position = deck });
            yield return s.WaitUntil(() => mgr.CurrentVesselKey == home, 25f, "back on the first ship");
            yield return s.WaitUntil(() => ship.Captain != null, 10f, "she has her captain again");
            s.Equal("Stop", H.Get(H.Get(ship.Captain, "Order"), "kind").ToString(), "and lies to");
            yield return s.WaitUntil(() => (int)H.Get(ship.Sails, "SailsSet") == 0, 120f, "her sails come in");

            s.Step("too few to sail her");
            ship.Order(s, "HoldHeading", 200f, 30);
            yield return s.Seconds(5f);
            string Helm() => "locked " + H.Get(wheel, "locked") + ", spring " + wheel.attachedRudder.spring.spring.ToString("F0");
            string held = Helm();
            TaskKit.Internal("FlotillaService", "Reset");
            s.Note("helm", held + "; let go: " + Helm());
            s.Check(!(bool)H.Get(wheel, "locked") && wheel.attachedRudder.spring.spring < 1000f, "let go, her wheel and rudder are the game's again");
            foreach (var c in ship.Crew) mgr.RemoveFromRoster(c);
            s.Check(ship.ReasonNow() != null, "with no crew she takes no orders: " + ship.ReasonNow());
        }
    }

    [Scenario("flotilla.follow", "at_sea_crewed", Tags = "flotilla,sailing", Dirties = true)]
    public sealed class FlotillaFollow : Scenario
    {
        public override string Description => "Phase 2, short: a sanbuq ordered to follow takes station on the flagship's track, follows her round a right-angled turn, and lies to abeam when she stops, never within 40 m. The flagship is moved along by the scenario at a set speed, so every run is alike.";
        public override float TimeoutSec => 600f;

        private Transform _flag;
        private Rigidbody _body;
        private SecondShip _ship;
        private float _heading, _speed, _going, _least, _half, _log, _start;
        private readonly List<string> _trace = new List<string>();

        public override IEnumerator Run(ScenarioContext s)
        {
            _flag = TaskKit.ActiveTopBoat();
            _body = _flag.GetComponent<Rigidbody>();
            yield return SecondShip.Bring(s, "BOAT dhow medium (20)", Quaternion.Euler(0f, 135f, 0f) * new Vector3(40f, 0f, -190f), 135f, x => _ship = x);
            _heading = _flag.eulerAngles.y;
            _least = float.MaxValue;
            _start = Time.time;

            s.Step("taking station");
            if (!_ship.Order(s, "Follow", 0f, 30)) yield break;
            yield return s.WaitUntil(() => _ship.Captain != null, 10f, "her captain takes over");
            yield return Sail(135f, 2.5f, 180f);
            Save(s);
            s.Note("on station", State());
            s.Check(new[] { "Track", "Cut" }.Contains(H.Get(_ship.Captain, "Following").ToString()), "she is on the flagship's track");
            s.Near(0f, (float)H.Get(_ship.Captain, "Behind"), 35f, "and near her station");
            s.Check(_ship.Speed > 2f, "under way (" + _ship.Speed.ToString("F1") + " m/s)");
            yield return s.Screenshot("station", new { target = H.Path(_ship.Top.gameObject), distance = 60, elevation = 25, azimuth = 220 });

            s.Step("a right-angled turn");
            yield return Sail(225f, 2.5f, 110f);
            Save(s);
            s.Note("after the turn", State());
            s.Near(0f, Mathf.DeltaAngle(_ship.Heading, 225f), 30f, "she is round after her");
            s.Check((float)H.Get(_ship.Captain, "Behind") < 80f, "and not left behind");

            s.Step("the flagship stops");
            yield return Sail(225f, 0f, 150f);
            Save(s);
            s.Note("stopped", State());
            s.Equal("Stopped", H.Get(_ship.Captain, "Following").ToString(), "she sees it");
            // Raw, the swell counts too.
            float drift = ((Vector3)H.Get(_ship.Captain, "_drift")).magnitude;
            s.Check((bool)H.Get(_ship.Captain, "Lying") && drift < 0.8f, "and lies to (drifts " + drift.ToString("F2") + " m/s; raw " + _ship.Body.velocity.ToString("F2") + ")");
            yield return s.Screenshot("stopped", new { target = H.Path(_ship.Top.gameObject), distance = 60, elevation = 25, azimuth = 220 });

            s.Step("under way again");
            yield return Sail(225f, 2.5f, 70f);
            Save(s);
            s.Note("again", State());
            s.Check(!(bool)H.Get(_ship.Captain, "Lying") && (int)H.Get(_ship.Sails, "SailsSet") > 0, "she makes sail again");
            s.Check(_least > 40f, "never within 40 m, hull to hull (" + _least.ToString("F0") + " m)");
            Time.timeScale = 1f;
            foreach (var c in _ship.Crew) s.Mgr.RemoveFromRoster(c);
        }

        // Moves the flagship as a ship under way would go, and watches the room between them.
        private IEnumerator Sail(float heading, float speed, float seconds)
        {
            Time.timeScale = 3f;
            float until = Time.time + seconds;
            while (Time.time < until)
            {
                yield return new WaitForFixedUpdate();
                float dt = Time.fixedDeltaTime;
                _heading = Mathf.MoveTowardsAngle(_heading, heading, 4f * dt);
                _going = Mathf.MoveTowards(_going, speed, 0.15f * dt);
                Vector3 v = Quaternion.Euler(0f, _heading, 0f) * Vector3.forward * _going;
                _body.velocity = new Vector3(v.x, _body.velocity.y, v.z);
                Vector3 spin = _body.angularVelocity;
                spin.y = Mathf.Clamp(Mathf.DeltaAngle(_flag.eulerAngles.y, _heading) * 0.5f, -6f, 6f) * Mathf.Deg2Rad;
                _body.angularVelocity = spin;
                _least = Mathf.Min(_least, Room());
                if (Time.time < _log) continue;
                _log = Time.time + 5f;
                _trace.Add(State());
            }
            Time.timeScale = 1f;
        }

        private float Room()
        {
            if (_half <= 0f)
                foreach (var ship in new[] { _flag, _ship.Top })
                {
                    object contact = TaskKit.Internal("FlotillaSea", "Find", ship);
                    if (contact == null) { _half = 0f; break; }
                    _half += ((SeaShip)H.Get(contact, "Ship")).HalfLength;
                }
            Vector3 d = _flag.position - _ship.Top.position;
            return new Vector2(d.x, d.z).magnitude - (_half > 0f ? _half : 30f);
        }

        private string State() => _ship.State(_start) + " | flagship " + _flag.eulerAngles.y.ToString("F0") + " at " + _going.ToString("F1") + ", room " + Room().ToString("F0")
            + " m, " + H.Get(_ship.Captain, "Following") + ", behind " + ((float)H.Get(_ship.Captain, "Behind")).ToString("F0") + ", wants "
            + ((float)H.Get(_ship.Captain, "SpeedWanted")).ToString("F1") + "; " + H.Get(_ship.Sails, "LastPlan");

        private void Save(ScenarioContext s) => System.IO.File.WriteAllLines(System.IO.Path.Combine(s.Dir, "trace.txt"), _trace.ToArray());
    }

    [Scenario("flotilla.shoal", "at_sea_crewed", Tags = "flotilla,sailing", Dirties = true)]
    public sealed class FlotillaShoal : Scenario
    {
        public override string Description => "Phase 2, short: a sanbuq ordered to hold a heading straight for Gold Rock bears off with water to spare; ordered at the flagship lying still, she goes round her.";
        public override float TimeoutSec => 400f;

        public override IEnumerator Run(ScenarioContext s)
        {
            Transform flag = TaskKit.ActiveTopBoat();
            var island = Object.FindObjectsOfType<IslandHorizon>().OrderBy(i => Vector3.Distance(i.transform.position, flag.position)).First();
            Vector3 to = island.transform.position - flag.position;
            to.y = 0f;
            float heading = Mathf.Repeat(Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg, 360f);
            SecondShip ship = null;
            yield return SecondShip.Bring(s, "BOAT dhow medium (20)", to.normalized * 350f, heading, x => ship = x);
            s.Note("island", island.name + ", " + to.magnitude.ToString("F0") + " m on " + heading.ToString("F0"));
            var trace = new List<string>();

            s.Step("straight for the island");
            if (!ship.Order(s, "HoldHeading", heading, 30)) yield break;
            yield return s.WaitUntil(() => ship.Captain != null, 10f, "her captain takes over");
            float start = Time.time, least = float.MaxValue, log = 0f;
            var frames = new List<float>();
            string seen = "";
            Time.timeScale = 3f;
            while (Time.time - start < 240f && Vector3.Distance(ship.Top.position, flag.position) < 950f)
            {
                yield return null;
                frames.Add(Time.unscaledDeltaTime * 1000f);
                if (Time.time < log) continue;
                log = Time.time + 3f;
                float depth = (float)TaskKit.Internal("SeaBed", "Depth", ship.Top.position.x, ship.Top.position.z);
                least = Mathf.Min(least, depth);
                if (H.Get(ship.Captain, "Avoiding") is string what && !seen.Contains(what)) seen += what + "; ";
                Vector3 off = island.transform.position - ship.Top.position;
                trace.Add(ship.State(start) + ", water " + depth.ToString("F1") + " m, island " + new Vector2(off.x, off.z).magnitude.ToString("F0") + " m");
            }
            Time.timeScale = 1f;
            System.IO.File.WriteAllLines(System.IO.Path.Combine(s.Dir, "trace.txt"), trace.ToArray());
            float draught = (float)H.Get(ship.Captain, "Draught");
            s.Note("draught", draught.ToString("F2") + " m; least water " + least.ToString("F1") + " m; avoiding: " + seen + " now " + ship.Doing);
            frames.Sort();
            s.Note("frames", frames.Count + ": median " + frames[frames.Count / 2].ToString("F0") + " ms, 99% " + frames[frames.Count * 99 / 100].ToString("F0") + ", worst " + frames[frames.Count - 1].ToString("F0"));
            s.Check(draught > 0.5f, "her draught is known");
            s.Check(least > draught + 0.5f, "she always has water under her");
            s.Check(seen.Contains("shoal") || ship.Doing.Contains("no clear water") || ship.Doing.Contains("waiting") || (bool)H.Get(H.Get(ship.Captain, "Order"), "finished"), "she saw the land");
            yield return s.Screenshot("off-the-island", new { target = H.Path(ship.Top.gameObject), distance = 60, elevation = 25, azimuth = 45 });

            s.Step("a ship in the way");
            Vector3 upwind = Quaternion.Euler(0f, 315f, 0f) * Vector3.forward;
            Vector3 at = flag.position - upwind * 350f;
            at.y = ship.Top.position.y;
            ship.Put(at, 315f);
            ship.Order(s, "HoldHeading", 315f, 30);
            trace.Add("--- a ship in the way");
            start = Time.time;
            float room = float.MaxValue;
            seen = "";
            Time.timeScale = 3f;
            while (Time.time - start < 190f)
            {
                yield return null;
                Vector3 d = ship.Top.position - flag.position;
                room = Mathf.Min(room, new Vector2(d.x, d.z).magnitude);
                if (Time.time < log) continue;
                log = Time.time + 3f;
                if (H.Get(ship.Captain, "Avoiding") is string what && !seen.Contains(what)) seen += what + "; ";
                trace.Add(ship.State(start) + ", " + d.magnitude.ToString("F0") + " m from the flagship");
            }
            Time.timeScale = 1f;
            System.IO.File.WriteAllLines(System.IO.Path.Combine(s.Dir, "trace.txt"), trace.ToArray());
            s.Note("passed", "at " + room.ToString("F0") + " m between their middles; " + seen);
            s.Check(room > 65f, "she goes round the ship lying in her way (" + room.ToString("F0") + " m between their middles)");
            s.Check(seen.Contains("another ship"), "and says so");
            foreach (var c in ship.Crew) s.Mgr.RemoveFromRoster(c);
        }
    }
}
