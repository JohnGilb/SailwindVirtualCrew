using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew.Harness.Scenarios
{
    /// <summary>
    /// Man overboard (ManOverboardRescue): a deckhand throws the nearest line on the Captain's side, the loop floats
    /// near the Captain, a line all out with the Captain out of reach stops the ship, and holding the loop gets the
    /// Captain hauled in and over the rail.
    /// </summary>
    [Scenario("rescue.overboard", "at_sea_crewed", Tags = "rescue,tasks,chatter", Dirties = true)]
    public sealed class ManOverboardScenario : Scenario
    {
        public override string Description => "The Captain falls in well away from land: a deckhand throws the nearest line on that side and the loop lands within reach; with the line all out and the Captain out of reach the crew are told to stop the ship (furl, anchor); the Captain takes hold of the loop, is hauled in, and jumps aboard; the line goes back to its cleat.";
        public override float TimeoutSec => 300f;

        private const string Rescue = "SailwindVirtualCrew.ManOverboardRescue.";

        private static object R(string member) => H.Get(Rescue + member);
        private static string State => R("State")?.ToString();

        public override IEnumerator Run(ScenarioContext s)
        {
            s.Step("set up");
            TaskKit.Internal("ChatterSystem", "ResetGate");
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            yield return s.Seconds(3f);
            s.Note("distance to land", GameState.distanceToLand);
            s.Note("active deckhands", TaskKit.Internal("ManOverboardRescue", "ActiveDeckhandCount"));
            Transform world = TaskKit.Internal("CrewBoatContextResolver", "GetActiveWorldBoat") as Transform;
            if (!s.Check(world != null, "a vessel to fall off"))
                yield break;

            // ------------------------------------------------------------ overboard
            s.Step("Captain overboard");
            // At night, so the whole rescue is done with the lantern on the line.
            yield return s.Cmd("time", new { hour = 21f });
            long mark = s.TraceMark();
            // Off the beam first: this dhow's length runs along its X axis, and 14 m that way is beside the bow, too near
            // the hull for the haul (touching it takes the Captain aboard).
            Vector3 beside = world.position + world.forward * 14f;
            foreach (var dir in new[] { world.forward, -world.forward, world.right, -world.right })
            {
                Vector3 p = world.position + dir * 14f;
                bool overShip = Physics.Raycast(p + Vector3.up * 30f, Vector3.down, out var hit, 60f, ~0, QueryTriggerInteraction.Ignore)
                    && hit.collider.transform.root == world.root;
                if (!overShip) { beside = p; break; }
            }
            beside.y = world.position.y;
            yield return s.Cmd("teleport", new { position = beside });
            yield return s.WaitUntil(() => PlayerSwimming.swimming, 5f, "the Captain is swimming");
            float overboardAt = Time.time;

            yield return s.WaitUntil(() => State == "LineOut", 8f, "a rescue starts after the Captain has been in the water a few seconds");
            s.Check(Time.time - overboardAt >= 2.5f, "not before about 3 s in the water");
            s.Note("side", R("Side"));
            s.Note("rope", (R("Rope") as Component)?.name);
            yield return s.WaitUntil(() => (bool)R("LoopInWater"), 40f, "a deckhand throws the line");
            yield return s.Screenshot("line_thrown");
            yield return s.Seconds(1f);

            var rope = R("Rope") as PickupableBoatMooringRope;
            if (!s.Check(rope != null, "the rescue has a rope"))
                yield break;
            var lantern = R("Lantern") as Component;
            s.Check(lantern, "the line has a lantern after dark");
            Vector3 player = (Vector3)TaskKit.Internal("ManOverboardRescue", "PlayerWorld");
            float loopToPlayer = Flat(rope.transform.position - player);
            s.Note("loop to Captain (m)", loopToPlayer);
            s.Note("line length (m)", R("LineLength"));
            s.Check(loopToPlayer <= 10f, "the loop lands within 10 m of the Captain");
            s.Check(Spoke(s, mark, "bark.rescue.throw").Any(), "the thrower calls out");

            // ------------------------------------------------------------ all out, out of reach
            s.Step("line all out, Captain out of reach");
            mark = s.TraceMark();
            H.Set(Rescue + "LineLength", 60f);
            Vector3 away = player + (player - world.position).normalized * 25f;
            away.y = player.y;
            yield return s.Cmd("teleport", new { position = away });
            yield return s.WaitUntil(() => (bool)R("StopShipOrdered"), 6f, "the crew are told to stop the ship");
            s.Check(Spoke(s, mark, "bark.rescue.stop_ship").Any(), "\"Stop the ship! Save the captain!\"");
            var board = s.Mgr.Tasks;
            var stopTasks = board.OfType<SailWorkTask>().Select(t => t.CommandName).ToList();
            s.Note("stop-ship tasks", string.Join(", ", stopTasks));
            s.Note("line handed off", R("LineHandedOff"));
            yield return s.Seconds(5f);

            // ------------------------------------------------------------ holding on
            s.Step("Captain takes hold");
            mark = s.TraceMark();
            Vector3 loop = rope.transform.position;
            yield return s.Cmd("teleport", new { position = loop + Vector3.up * 0.3f });
            yield return s.Seconds(1f);
            var pointer = Object.FindObjectsOfType<GoPointer>().FirstOrDefault(p => p.isActiveAndEnabled);
            if (!s.Check(pointer != null, "a pointer to take hold with"))
                yield break;
            pointer.PickUpItem(rope);
            yield return s.WaitUntil(() => (bool)R("Grabbed"), 3f, "holding the loop counts as holding on");
            s.Note("line to haul (m)", R("LineLength"));
            yield return s.Seconds(3f);
            s.Check(rope.held != null, "the rope stays in hand (no 30 m auto-drop)");

            // Let go and take hold again: left click drops it into the water, not back to its cleat.
            pointer.GetHeldItem()?.OnDrop();
            pointer.DropItem();
            yield return s.Seconds(1f);
            s.Check(!(bool)R("Grabbed") && State == "LineOut" && !rope.IsAtInitialPos(), "letting go leaves the loop in the water");
            pointer.PickUpItem(rope);
            yield return s.WaitUntil(() => (bool)R("Grabbed"), 3f, "taking hold again");

            // ------------------------------------------------------------ hauled in
            s.Step("hauled in and aboard");
            float lineAtGrab = (float)R("LineLength");
            yield return s.WaitUntil(() => State != "LineOut" || (float)R("LineLength") < lineAtGrab - 2f, 40f, "the deckhand hauls in");
            yield return s.Screenshot("hauling");
            yield return s.WaitUntil(() => State == "Idle", 150f, "the rescue ends");
            s.Note("ended", R("LastEndReason"));
            s.Check(Equals(R("LastEndReason"), "rescued"), "the Captain is rescued");
            s.Check(GameState.currentBoat != null && !PlayerSwimming.swimming, "the Captain is aboard, out of the water");
            s.Check(Spoke(s, mark, "react.player_rescued").Any(), "the crew welcome the Captain back on deck");
            yield return s.Screenshot("aboard");
            yield return s.WaitUntil(() => rope.IsAtInitialPos(), 5f, "the line is back at its cleat");
            yield return s.WaitUntil(() => !lantern, 2f, "the lantern is gone with it");
        }

        private static float Flat(Vector3 v) => new Vector3(v.x, 0f, v.z).magnitude;

        private static IEnumerable<Dictionary<string, object>> Spoke(ScenarioContext s, long mark, string reason) =>
            s.TraceSince(mark).Where(r => Equals(r["type"], "CrewSpoke") && Equals(Data(r)["Reason"], reason));

        private static Dictionary<string, object> Data(Dictionary<string, object> r) =>
            r.TryGetValue("data", out var d) ? d as Dictionary<string, object> ?? new Dictionary<string, object>() : new Dictionary<string, object>();
    }

    /// <summary>The lit lantern on a man-overboard line (RescueLantern): there after dark, gone with the line, none by day.</summary>
    [Scenario("rescue.night_lantern", "at_sea_crewed", Tags = "rescue", Dirties = true)]
    public sealed class RescueLanternScenario : Scenario
    {
        public override string Description => "A line thrown to the Captain at 21:00 local time has a lit lantern near its loop, afloat and out of the way of the click, which is gone once the line is stowed; at noon the line has none.";
        public override float TimeoutSec => 180f;

        private const string Rescue = "SailwindVirtualCrew.ManOverboardRescue.";

        private static object R(string member) => H.Get(Rescue + member);

        public override IEnumerator Run(ScenarioContext s)
        {
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            yield return s.Seconds(3f);

            s.Step("overboard at night");
            yield return s.Cmd("time", new { hour = 21f });
            yield return ThrowLine(s);
            var lantern = R("Lantern") as Component;
            if (s.Check(lantern, "the line has a lantern after dark"))
            {
                var rope = (Component)R("Rope");
                yield return s.Seconds(2f);
                s.Note("lantern", lantern.name);
                s.Note("lantern above the loop (m)", lantern.transform.position.y - rope.transform.position.y);
                s.Check(lantern.GetComponentsInChildren<Light>().Any(l => l.isActiveAndEnabled && l.intensity > 0f), "it is lit");
                s.Check(Vector3.Distance(lantern.transform.position, rope.transform.position) < 2f, "it is by the loop");
                float toEyes = Vector3.Distance(lantern.GetComponentInChildren<Light>().transform.position, Camera.main.transform.position);
                s.Note("lantern to the Captain's eyes (m)", toEyes);
                s.Check(toEyes > 0.6f, "it is not in the Captain's face");
                s.Check(lantern.GetComponentsInChildren<Collider>().All(c => !c.enabled), "it can't be clicked instead of the loop");
                yield return s.Cmd("look", new { at = lantern.transform.position });
                yield return s.Screenshot("night_lantern_from_water");
                string target = lantern.name;
                yield return s.Cmd("screenshot", new { name = "night_lantern_near", target, distance = 2f, elevation = 15f });
                yield return s.Cmd("screenshot", new { name = "night_lantern_near_flash", target, distance = 2f, elevation = 15f, flash = 1.5f });

                var pointer = Object.FindObjectsOfType<GoPointer>().FirstOrDefault(p => p.isActiveAndEnabled);
                if (s.Check(pointer, "a pointer to take hold with"))
                {
                    pointer.PickUpItem((PickupableItem)rope);
                    yield return s.WaitUntil(() => (bool)R("Grabbed"), 3f, "the Captain takes hold");
                    yield return s.Seconds(1f);
                    s.Check(lantern && Vector3.Distance(lantern.transform.position, rope.transform.position) < 2f, "the lantern stays by the loop in hand");
                    yield return s.Screenshot("night_lantern_in_hand");
                }
            }
            TaskKit.Internal("ManOverboardRescue", "End", "scenario", false);
            yield return s.WaitUntil(() => !lantern, 5f, "the lantern is gone once the line is stowed");

            s.Step("overboard at noon");
            yield return s.Cmd("time", new { hour = 12f });
            yield return ThrowLine(s);
            s.Check(!(R("Lantern") as Component), "no lantern by day");
            TaskKit.Internal("ManOverboardRescue", "Abort", "scenario");
        }

        internal static IEnumerator ThrowLine(ScenarioContext s)
        {
            var world = (Transform)TaskKit.Internal("CrewBoatContextResolver", "GetActiveWorldBoat");
            // Off the beam: this dhow's length runs along its X axis, and touching the hull puts the Captain back aboard.
            Vector3 beside = world.position + world.forward * 14f;
            beside.y = world.position.y;
            yield return s.Cmd("teleport", new { position = beside });
            yield return s.WaitUntil(() => (bool)R("LoopInWater"), 45f, "a deckhand throws the line");
        }
    }

    /// <summary>
    /// A thrown line must not look like a rope saved tied to a dock: Tamarack Island holds a ship with one still (in its
    /// "dock hold"), and a world shift during that hold left a player's ship 358 m ahead of them. Only a fair test with
    /// Tamarack Island loaded.
    /// </summary>
    [Scenario("rescue.ship_stays_free", "at_sea_crewed", Tags = "rescue", Dirties = true)]
    public sealed class RescueShipStaysFreeScenario : Scenario
    {
        public override string Description => "With the rescue line in the water the ship is never held still, and a world shift meanwhile leaves her where she was.";
        public override float TimeoutSec => 120f;

        private const string Rescue = "SailwindVirtualCrew.ManOverboardRescue.";

        public override IEnumerator Run(ScenarioContext s)
        {
            bool tamarack = BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("com.dixiecapt.sailwind.martellotower");
            s.Note("Tamarack Island loaded", tamarack);
            yield return s.Cmd("crew", new { action = "wake", shift = "AdHoc" });
            yield return s.Seconds(3f);
            yield return RescueLanternScenario.ThrowLine(s);

            var rope = (Component)H.Get(Rescue + "Rope");
            var world = (Transform)TaskKit.Internal("CrewBoatContextResolver", "GetActiveWorldBoat");
            var ship = world.GetComponentInParent<Rigidbody>();
            if (!s.Check(rope && ship, "a line in the water and a ship"))
                yield break;

            s.Step("line in the water");
            int held = 0, frames = 0;
            for (float until = Time.time + 3f; Time.time < until; frames++)
            {
                if (ship.isKinematic)
                    held++;
                yield return null;
            }
            s.Note("frames held still", held + " of " + frames);
            s.Check(held == 0, "the ship is not held still while the line is out");

            s.Step("world shift");
            var origin = FloatingOriginManager.instance;
            Vector3 before = origin.ShiftingPosToRealPos(ship.position);
            Vector3 ropeBefore = origin.ShiftingPosToRealPos(rope.transform.position);
            Vector3 offset = origin.outCurrentOffset;
            float started = Time.time;
            // Toward the origin, so that the game doesn't shift straight back.
            HarmonyLib.Traverse.Create(origin).Method("ShiftSmoothly", 0, origin.shifterObject.position.z > 0f ? -1 : 1).GetValue();
            yield return s.WaitUntil(() => origin.outCurrentOffset != offset && !GameState.waitingForShift, 15f, "the world shifts");
            float moved = Vector3.Distance(origin.ShiftingPosToRealPos(ship.position), before);
            float allowed = 10f + 8f * (Time.time - started);
            s.Note("ship moved (m)", moved);
            s.Check(moved < allowed, "the ship is where she was, give or take her own way");
            s.Check((bool)H.Get(Rescue + "LoopInWater"), "the line is still out");
            float ropeMoved = Vector3.Distance(origin.ShiftingPosToRealPos(rope.transform.position), ropeBefore);
            s.Note("loop moved (m)", ropeMoved);
            s.Check(ropeMoved < allowed, "the loop shifts with the world");

            s.Step("line stowed");
            TaskKit.Internal("ManOverboardRescue", "End", "scenario", false);
            yield return s.WaitUntil(() => ((PickupableBoatMooringRope)rope).IsAtInitialPos(), 5f, "the line is back at its cleat");
        }
    }
}
