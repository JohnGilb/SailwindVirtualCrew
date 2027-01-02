# Crew API: a guide for mod authors

> **Preview.** No release includes this API yet (0.3.3 doesn't have it), and it may still change before one does. Tell us
> what doesn't fit your mod: now is the easiest time to change it.

Virtual Crew lets other mods give the crew work, places to work, things to look out for, and a say in the ship's
stores and trade. This guide shows how. Your mod keeps working for players who don't have Virtual Crew.

- The whole API is the `SailwindVirtualCrew.Api` namespace, plus the few types it uses from `SailwindVirtualCrew.Core`
  (`CrewTask`, `ICrewMember`, `RoleDefinition`, `CommandSource` and the task status and result types).
  Other public types are ours and may change in any release.
- A complete small mod that uses most of it is in [Samples/CrewApiSample](https://github.com/JohnGilb/SailwindVirtualCrew/tree/main/Samples/CrewApiSample). Copy from it.
- The XML comments on each member have the details. This guide has the order to do things in, and the traps.

**Contents**

1. [Setting up](#1-setting-up)
2. [Rules that hold everywhere](#2-rules-that-hold-everywhere)
3. [A task](#3-a-task)
4. [A station](#4-a-station)
5. [A role](#5-a-role)
6. [Lines for the crew](#6-lines-for-the-crew)
7. [Sightings for the lookout](#7-sightings-for-the-lookout)
8. [Triggers and routines for the first officer](#8-triggers-and-routines-for-the-first-officer)
9. [Operations](#9-operations)
10. [Alerts](#10-alerts)
11. [Control holds](#11-control-holds)
12. [Stores](#12-stores)
13. [Trade, pay and hiring](#13-trade-pay-and-hiring)
14. [Upkeep and the galley](#14-upkeep-and-the-galley)
15. [Events](#15-events)
16. [Performance](#16-performance)
17. [Advanced stations (e.g. cannons)](#17-advanced-stations-eg-cannons)
18. [Advanced crew (e.g. posing, attaching, raycasting)](#18-advanced-crew-eg-posing-attaching-raycasting)
19. [The navigator's records and the pilot's orders](#19-the-navigators-records-and-the-pilots-orders)
20. [Downtime: furniture and pastimes](#20-downtime-furniture-and-pastimes)
21. [An instrument for the navigator](#21-an-instrument-for-the-navigator)
22. [Beds and seats that move](#22-beds-and-seats-that-move)
23. [Names for sails](#23-names-for-sails)
24. [Not possible yet](#24-not-possible-yet)

## 1. Setting up

**Reference both DLLs**, `SailwindVirtualCrew.dll` and `SailwindVirtualCrew.Core.dll`, from
`BepInEx\plugins\SailwindVirtualCrew`. Set `<Private>false</Private>` on each, and never ship them with your mod.

**Depend softly, and keep our types out of your plugin class.** .NET looks for a type when it compiles a method that
names it. A Virtual Crew type in your plugin class can stop your mod loading for everyone without Virtual Crew.

```csharp
[BepInPlugin("com.you.yourmod", "Your Mod", "1.0.0")]
[BepInDependency("com.zorkinian.virtualcrew", BepInDependency.DependencyFlags.SoftDependency)]
public class YourPlugin : BaseUnityPlugin
{
    private void Awake()
    {
        if (!Chainloader.PluginInfos.ContainsKey("com.zorkinian.virtualcrew"))
            return;   // your mod as it was
        try { StartCrew(); }
        catch (Exception e) { Logger.LogWarning("The crew won't help: " + e.Message); }   // a version too old, for one
    }

    // A method of its own, never inlined, so our types are looked for only when it is called.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StartCrew() => CrewBridge.Start();
}
```

**Check the major version, then register in `Ready`.** `Ready` comes before the first save loads, so saved crew find
their roles. If you subscribe late, it calls you at once.

```csharp
internal static class CrewBridge
{
    internal const string ModId = "mymod";   // starts every id you give
    private static bool _registered;

    internal static void Start()
    {
        if (VirtualCrewApi.ApiVersion.Major != 1) return;   // minor versions only add
        VirtualCrewApi.Ready += Register;
    }

    private static void Register()
    {
        if (_registered) return;
        _registered = true;
        // Roles, stations, sightings, triggers, operations, stores... see below.
    }
}
```

**Two traps when Virtual Crew is missing:**
- `Assembly.GetTypes()` on your own DLL throws, because the classes built on ours can't load.
  `Harmony.PatchAll()` calls it. Patch class by class, or catch `ReflectionTypeLoadException`.
- Other mods that search every DLL for a type make HarmonyX log warnings about yours. They're harmless. To avoid both
  traps, put everything that names our types in a second DLL beside yours, with no plugin class in it.

## 2. Rules that hold everywhere

- **Main thread only**, for calls and callbacks.
- **Ids start with your mod's id and a dot**: `mymod.gunner`. Players' choices are saved by id, so don't change one later.
  Choices for a mod that's missing are kept.
- **Register once**, not per save. Registrations last until the game closes. Tasks, alerts, holds, trigger
  conditions and running operations end when a save loads; make them again if they still apply.
- **A callback that throws is logged.** In the stores, trade, upkeep, galley and sighting hooks it is also left
  out until the next load. The crew carry on without it.
- **Keep your old behaviour as the fallback.** `VirtualCrewApi.Crew.CanDo(...)` says whether anyone aboard and awake
  could do the work. If not, do what your mod does without us.
- **Use `CrewStations.CrewBoat`**, not `GameState.currentBoat`. The player may be in the dinghy.
- **Three clocks**, each with its own type, so they can't be mixed up:

| Type | Runs with | Use it for |
|---|---|---|
| `GameSeconds` | The world; faster while the player sleeps | Work: "loading takes 20 s" |
| `GameHours` | The game's clock and calendar | "Every 4 hours", "at noon" |
| `RealSeconds` | Time the player sits through; stops when paused | Time-outs |

- **Beta areas may change.** Types marked `[BetaApi]` (so far only downtime, section 20) are for trying out and telling
  us what you need. They may change or go in any minor version, and each area's `BetaVersion` goes up when it does.
  Everything else follows `ApiVersion`: a minor version only adds, and only a major one breaks.

## 3. A task

A task is one piece of work for one or more crew. `StationTask` covers most: go there, take a pose, hold something,
work in stages.

```csharp
internal sealed class ServeGunTask : StationTask
{
    private readonly GameObject _keg;
    private readonly Func<bool> _load;

    internal ServeGunTask(string stationKey, GameObject keg, Func<bool> load) : base(CrewStations.Get(stationKey))
    {
        _keg = keg;
        _load = load;
    }

    public override string Label => "Serve gun";
    public override int Priority => CrewPriorities.Bailing - 2;   // just below bailing, wherever we move that
    public override bool CanBeDoneBy(ICrewMember member) =>
        VirtualCrewApi.Crew.IsRole(member, "mymod.gunner") || VirtualCrewApi.Crew.IsDeckhand(member);

    // Time multiplier by Dexterity. Stats can pass 5, so keep the line above 0 at 7 or so.
    protected override StatCurve Speed => StatCurves.Linear("D", atOne: 1.5, atFive: 0.8);

    protected override IEnumerable<WorkStage> Stages
    {
        get
        {
            yield return WorkStage.FetchItem("fetching powder", _keg);       // walk to it and carry it back
            yield return WorkStage.Work("sponging", 6, CrewPose.Ram);
            yield return WorkStage.Work("loading", 8, CrewPose.Ram, work =>
            {
                if (!_load()) work.Fail("the charge won't go in");
            });
        }
    }
}
```

```csharp
// statements
var task = VirtualCrewApi.Tasks.Submit(new ServeGunTask("mymod.gun1", keg, () => true), "mymod");
VirtualCrewApi.Tasks.OnFinished(task, (t, result) =>
{
    if (result.Outcome != CrewTaskOutcome.Completed)
        Debug.Log("Not loaded: " + result.Reason);
});
```

- **Where:** `CrewStationRef.At(anchor, offset)`, `Near(target)`, `RandomDeckSpot()`, `Captain()` (beside the player), or
  a [station](#4-a-station) by key. A stage's `MoveTo` goes somewhere else.
- **One at a time.** A task claims its station, so two crew never serve one gun. Override `CrewNeeded` for a team.
- **Priority** is yours to choose, against `CrewPriorities` (idle 0, hauling cargo 20, bailing 70, sail orders 90).
  `Preemptible` and `PreemptsAtAnyPriority` say what may interrupt what.
- **Interrupted tasks aren't resumed.** The result is `Cancelled` or `Abandoned`. Submit a new one if it still matters.
- **Don't submit the same work twice.** The board doesn't know that two of your tasks mean the same thing.

*Ours to compare:* caulking (roams the hull), bailing, swabbing.

## 4. A station

A station is a place to work on an object of yours. The player can move its stand point in the Workstation Customizer.

```csharp
internal sealed class GunStations : IStationProvider
{
    public string ModId => "mymod";

    // Asked when the crew's boat changes, on a load, and after CrewStations.Invalidate().
    public IEnumerable<StationSpec> GetStations(Transform boat)
    {
        foreach (Transform gun in boat)
        {
            if (gun.name != "dw_gun") continue;
            yield return new StationSpec
            {
                Key = "mymod.gun@" + gun.localPosition.ToString("F1"),
                DisplayName = "Long gun",
                Anchor = gun,
                StandOffsets = new[] { new Vector3(0f, 0f, -1.4f) },   // behind the breech
                FaceTowardLocal = Vector3.zero,
                RoleHint = "mymod.gunner",
            };
        }
    }
}
```

```csharp
// statements
CrewStations.Register(new GunStations());
CrewStations.Invalidate();   // after a gun is added or removed; costly, so once for several changes
```

- **The key must last**: the player's stand point is saved by it. Make it from a saved id or a position on the boat,
  not `GetInstanceID()`. It may not contain `|`.
- **Offsets are in the anchor's space**, its scale included. The stand point is then put on the deck near there.
- If the anchor is destroyed, tasks there end as `Abandoned`.
- For a team with named places (a gun's captain and loader), give `Slots` instead of `StandOffsets`: see
  [section 17](#17-advanced-stations-eg-cannons).

## 5. A role

```csharp
// statements
VirtualCrewApi.Roles.Register(new RoleDefinition
{
    Id = "mymod.gunner",
    DisplayName = "Gunner",
    PrimaryStats = new[] { "D", "S" },
    ProfitSharePercent = 2,
    HireWeight = 2,
    HubHireWeight = 4,
    HireFilter = port => port.IsHub,   // asked when a port's recruits are drawn
    OwnerModId = "com.you.yourmod",
});
```

- A role does nothing by itself. Its work is the tasks whose `CanBeDoneBy` accepts it.
- Without your mod, a saved gunner stays aboard as an "Unknown role", is paid, and has no duties.

## 6. Lines for the crew

Put `.txt` files in a `VirtualCrewLines` folder beside your DLL. The format is described at the top of our
[Lines/barks.txt](https://github.com/JohnGilb/SailwindVirtualCrew/blob/main/Lines/barks.txt). No code is needed for:

| Section | Said when |
|---|---|
| `bark.task.<label>` | A crewman starts your task ("Serve gun": `bark.task.serve_gun`) |
| `bark.nav.take.<id>` | The navigator takes a sight with your [instrument](#21-an-instrument-for-the-navigator) ("mymod.star_fix": `bark.nav.take.mymod_star_fix`). `{measured}` is what they sight on, `{instrument}` its name |
| `bark.nav.narrate.<id>` | About one turn in four, in place of the above: the navigator [talks it through](#21-an-instrument-for-the-navigator) |
| `bark.downtime.<activity id>` | A crewman begins your [pastime](#20-downtime-furniture-and-pastimes) ("shanty.sing": `bark.downtime.shanty.sing`) |
| `bark.browse.<class>`, else `bark.browse` | A crewman stops to look something over: `art`, `model`, `tool` or `furniture`, for your Browse places by the `ShipItem`'s shop category. `{item}` is its name; `(price_band=dear)` tests its worth (cheap, fair, dear, fortune) |
| `bark.lookout.sight.<kind>`, and `.identified`, `.lost` | The lookout calls your sighting |
| `op.<id>.start`, `.stage`, `.done`, `.failed`, `.stopped` | An operation moves on |

```
[bark.task.serve_gun]
Sponge and load!
(dex>=4) Two minutes a broadside, Captain. Watch me.
```

From code, `VirtualCrewApi.Crew.Say(member, "mymod.gun_ready", tokens)` speaks a section of your own. It is said
whatever else is being said, so space yours out. A token we don't know is logged as a warning when the file loads;
if you pass it, the line still works.

**Facts of your own.** When your mod knows something the crew could talk about, give it a key, and any line can test it or say it:

```csharp
CrewLines.AddFact("mymod_heat", () => Degrees > 28 ? "hot" : Degrees < 10 ? "cold" : null); // null: nothing to say
```

```
[idle.mutter]
(mymod_heat=hot) Scorching on deck today.

[chat.mymod_heat]
(mymod_heat=hot, time=afternoon) I could fry an egg on that hatch, {target}. #egg

[chat.mymod_heat.reply]
(answers=egg) If we had an egg.
```

New in API 1.3: check `VirtualCrewApi.ApiVersion >= new Version(1, 3)` first, and call it from a method of its own. Keys are letters and `_`, starting with your mod's name. Add them in your `Awake`. The function is asked at most once a second. Your
facts are known in idle muttering, conversations, what the crew answer when looked at or asked, and the navigator's lines about
your instrument.

Write "Captain", with a capital, for the player: it becomes one of the titles in the player's `PlayerTitles.txt` when the
line is said. A small "captain" is left as it is, so use that for anyone else's.

## 7. Sightings for the lookout

Tell the lookout what exists. They work out whether they can see it: height, light, weather, Wisdom, spyglass, and land
in the way.

```csharp
internal sealed class PirateSightings : ISightingSource
{
    internal static Transform Pirate;   // whatever your mod already tracks

    public string Kind => "mymod.pirate";
    public string DisplayName => "Pirates";                                  // a row in the Lookout's policies
    public SightingImportance DefaultImportance => SightingImportance.Alarm; // rings the bell, until the player says otherwise

    public void Sweep(LookoutObserver observer, List<SightingCandidate> into)
    {
        if (!Pirate) return;
        into.Add(new SightingCandidate
        {
            Key = "pirate",                  // the same while it exists
            WorldPosition = Pirate.position,
            HeightAboveSea = 18f,            // the part seen first: her masthead
            Unidentified = "a sail",
            Identified = "a pirate brig",
            IdentifyFraction = 0.4f,         // made out at 40% of the range she is seen at
        });
    }
}
```

- Register with `CrewLookout.Register(new PirateSightings())`.
- `SeenInstantly` skips all of that, for what nobody could miss: a flare, a gun's flash, a ship alongside.
- `CrewSightingChanged` reports it sighted, identified and lost.
- `CrewLookout.CanSee(position, height)` asks about any point, so your pirate needn't "appear" before she could be seen.

## 8. Triggers and routines for the first officer

A trigger is a condition your mod reports. The player gives it sail orders in the Standing Orders window.

```csharp
// statements
var officer = VirtualCrewApi.FirstOfficer;
officer.RegisterTrigger(new TriggerDefinition
{
    Id = "mymod.grappled",
    DisplayName = "Grappled",
    Group = "My Mod",
});
officer.SetCondition("mymod.grappled", true);    // when it becomes true
officer.SetCondition("mymod.grappled", false);   // and when it stops: it can't fire again before that

// On the game's clock, while a first officer is on duty: 2, 6, 10 o'clock and so on.
IDisposable rounds = officer.Every(new GameHours(4), new GameHours(2), () => Debug.Log("Inspect the guns"));
```

*Ours to compare:* heel above 20° and 40°, water above 30%.

## 9. Operations

An operation is work in several steps, run by the first officer: clear for action, dress ship. It holds the controls it
needs, owns its tasks, and can be stopped.

```csharp
internal sealed class ClearForAction : CrewOperation
{
    private readonly GameObject _keg;
    private CrewTask _task;

    internal ClearForAction(GameObject keg) { _keg = keg; }

    public override string Label => "Clear for action";
    public override IEnumerable<ControlKey> Holds => new[] { ControlKey.AllSails };   // our automation keeps off

    protected override void OnStart()
    {
        Stage = "running out the guns";
        _task = Submit(new ServeGunTask("mymod.gun1", _keg, () => true));   // cancelled with the operation
        if (_task == null) Fail(LastRefusal);
    }

    protected override void OnTick(double dtSeconds)   // once a second
    {
        if (_task.Status != CrewTaskStatus.Finished) return;
        if (_task.Result?.Outcome == CrewTaskOutcome.Completed) Finish("cleared for action");
        else Fail(_task.Result?.Reason);
    }
}
```

```csharp
// statements
VirtualCrewApi.FirstOfficer.RegisterOperation(new OperationDefinition
{
    Id = "mymod.clear_for_action",
    DisplayName = "Clear for action",
    NeedsFirstOfficer = true,
    CanStart = c => c.HasCrew(VirtualCrewApi.Crew.IsDeckhand) ? null : "there's nobody to man the guns",
    Create = () => new ClearForAction(keg),   // a new one each time
});
if (VirtualCrewApi.FirstOfficer.StartOperation("mymod.clear_for_action", out string why) == null)
    Debug.Log("Not now: " + why);
```

- The player starts and stops it in the First Officer window, or attaches it to a trigger in Standing Orders.
- It is refused while another operation, or another mod, has a control it needs.

*Ours to compare:* kedging (`KedgeOperation`).

## 10. Alerts

```csharp
// statements
VirtualCrewApi.Alerts.Raise("mymod.battle", AlertLevel.BattleStations, "Pirate closing!", "mymod", RealSeconds.FromMinutes(10));
VirtualCrewApi.Alerts.Clear("mymod.battle");
```

| Level | What the crew do |
|---|---|
| `Watch` | Nothing different. It's shown, and reported to mods |
| `BattleStations` | The off watch get up; work below `CrewPriorities.Mooring` waits; shore leave ends; your tasks rank 5 higher |
| `AllHands` | Everyone up at full stamina, with the exhaustion after. Use it sparingly |

An alert lapses after its time-out (10 minutes by default), so raise it again while the danger lasts. The player can
stand it down; don't raise it straight back.

## 11. Control holds

Take a hold before your mod moves a sail, the helm or the anchor. Otherwise auto-trim or the pilot will move it back.

```csharp
internal sealed class ShotAway
{
    private IControlHold _hold;

    internal void Hit(Component sail)
    {
        ControlKey? key = CrewControls.SailKey(sail);   // null: not a sail the crew know
        if (key != null)
            _hold = VirtualCrewApi.Controls.Hold(key.Value, "mymod.shot_away." + key.Value.Id, HoldStrength.Block, "mymod", "shot away");
    }

    internal void EachSecond() => _hold?.Renew();   // it lapses after a minute otherwise
    internal void Mended() { _hold?.Dispose(); _hold = null; }
}
```

`Block` stops the crew's automation, not the player: their own orders still go through. `Advise` only shows the hold.

## 12. Stores

**Keep the crew's hands off something:**

```csharp
// statements
CrewStores.AddVeto("eo.loans", (item, use) => !item.name.Contains("pledged"));   // false: leave it alone, whatever the use
```

**Goods kept in pieces**, such as a bundle or a string of sausages: implement `IPieceSource`. The crew then use one
piece and put it back if they don't need it. This one keeps its count in the game's own `amount`:

```csharp
internal sealed class Bundles : IPieceSource
{
    public string Id => "bundles.firewood";
    public bool Handles(ShipItem item) => item.GetComponent<BundleOfMine>();   // asked of every candidate: no more than this
    public int Count(ShipItem item) => item.GetComponent<BundleOfMine>().Pieces;
    public int Usable(ShipItem item) => item.held ? 0 : Count(item);           // 0: leave it alone

    public ShipItem Take(ShipItem item, out object place)
    {
        place = item;                                                   // handed back to PutBack
        return item.GetComponent<BundleOfMine>().SplitOne();            // a single item, sold and registered to save
    }

    public bool PutBack(ShipItem piece, object place) =>
        (ShipItem)place && ((ShipItem)place).GetComponent<BundleOfMine>().TieOn(piece);

    public void Use(ShipItem piece) => piece.GetComponent<BundleOfMine>().MakeSingle();   // about to be used up
}
```

`CrewStores.Register(new Bundles(), replacesMod: "your.plugin.guid")` switches off any support we have built in for that
plugin (today Dizzy Bundle Up and Dizzy Clothesline). When several sources handle one item, the one that counts most is
used.

**Something for the quartermaster to keep in stock**, bought back at a resupply:

```csharp
// statements
CrewStores.Register(new StockKind
{
    Id = "mymod.shot",
    DisplayName = "Round shot",
    Matches = item => item.name.StartsWith("dw_shot"),   // also asked of what ports sell
    Choices = new[] { 0, 20, 40, 60 },
});
```

**Food** that is a `ShipItemFood` needs nothing. For anything else, derive from `FoodKind` (`Matches`, `ValueOf`, `Eat`).

## 13. Trade, pay and hiring

**A say in what the crew sell:**

```csharp
internal sealed class LoanRule : CargoSaleRule
{
    public override string Id => "eo.loans";

    public override bool MaySell(CargoSale sale, out string why)
    {
        why = "it's pledged to the bank";
        return !sale.Item.name.Contains("pledged");
    }

    public override int Price(CargoSale sale, int price) => price * 9 / 10;   // change nothing here: also asked for quotes
    public override void Selling(CargoSale sale) { }                          // every rule agreed; hold the loan
    public override void Sold(CargoSale sale, bool sold, int received) { }    // always follows Selling; the item still exists
}
```

- Register with `CrewTrade.Register(new LoanRule())`. `CrewTrade.PriceFor(item, market)` gives the price with all rules in it.

**Trades your mod makes itself** count towards the crew's share if you report each item. What the crew or dockhands sell
is already counted.

```csharp
// statements
IDisposable ours = CrewTrade.TakeOverTradeBook("eo");   // if you replace the game's trade book: we stop recording it
CrewTrade.RecordPurchase(cargo, 120, GameState.currentCurrency);
CrewTrade.RecordSale(cargo, 150, GameState.currentCurrency);   // while the item still exists
```

**Hiring somewhere of your own:**

```csharp
// statements
HireCandidate candidate = CrewHiring.Draw("Deckhand", seed: 42);   // the same seed gives the same person
if (CrewHiring.Hire(candidate, out string whyNot))
    Debug.Log(candidate.Name + " comes aboard");                   // now take the money
else
    Debug.Log(whyNot);
```

## 14. Upkeep and the galley

**Bail sooner in a battle.** Return what to multiply the player's thresholds by; 1 leaves them alone.

```csharp
// statements
IDisposable urgency = CrewUpkeep.AddUrgency("mymod.battle",
    (work, level) => work == UpkeepWork.Bail && VirtualCrewApi.Alerts.Level >= AlertLevel.BattleStations ? 0.5 : 1);
```

**Something to order from the steward:**

```csharp
internal sealed class Grog : GalleyRecipe
{
    public override string Id => "cook.grog";
    public override string DisplayName => "grog";
    public override string WhyNot() => null;             // or "no limes"
    public override CrewTask Make() => new MixGrog();

    private sealed class MixGrog : StewardTask
    {
        internal MixGrog() : base(CrewStationRef.RandomDeckSpot()) { }
        public override string Label => "Mix grog";

        protected override IEnumerable<WorkStage> Stages
        {
            get
            {
                yield return WorkStage.Work("mixing", 20);
                yield return new WorkStage
                {
                    Label = "serving the grog",
                    MoveTo = CrewStationRef.Captain(),
                    Duration = new GameSeconds(2),
                    OnDone = work => PlayerNeeds.water = Mathf.Min(100f, PlayerNeeds.water + 10f),
                };
            }
        }
    }
}
```

Register with `CrewGalley.Register(new Grog())`. It appears when the player asks the steward for refreshments.

## 15. Events

```csharp
// statements
IDisposable subscription = VirtualCrewApi.Events.Subscribe<CrewAlertChanged>(e => Debug.Log(e.Reason));
```

`CrewTaskCreated`, `CrewTaskAssigned`, `CrewTaskStatusChanged`, `CrewTaskFinished`, `CrewMemberHired`, `CrewMemberFired`,
`CrewPostChanged`, `CrewAlertChanged`, `CrewControlChanged`, `CrewSightingChanged`, `CrewOperationChanged`,
`CrewFigureChanged`, `CrewKnockDownChanged`, and since 1.1 `CrewNavigatorReading`, `CrewNavigatorRecordsChanged`,
`CrewPilotOrderChanged`, `CrewPilotCourseChanged`, `CrewPilotArrived` (section 19) and `CrewDowntimeChanged`
(section 20). Handlers run at once, inside our update: keep them short.

## 16. Performance

Sailwind is short of CPU time. **Calls are cheap unless their XML remarks start "Cost:".** Prefer events to polling.

| Call | Use it |
|---|---|
| `CrewStations.Register`, `Unregister`, `Invalidate` | Expensive: once, after all your changes |
| `CrewLookout.InSight()` | Expensive: when you need an answer. For your own kinds, use `CrewSightingChanged` |
| `CrewStations.OnBoat()`, `CrewLookout.CanSee`, `CrewControls.SailKeys()`, `CrewGalley.Order` | Not every frame |
| `Tasks.Snapshot()`, `Crew.Aboard()` | At most once a second |
| `CrewDeck.FindSpot` | Expensive: once when you place something |
| `CrewDeck.Route`, `CrewFigures.Raycast`, `CrewFigures.Within` | Once per walk, shot or blast |
| `CrewNavigator.Islands()`, `Reckoning()`, `Track()` | On the navigator events, not every frame |

| Your code | Is called | So |
|---|---|---|
| `OnFrame` (tasks, operations) | Every frame | Only what must follow the frame |
| `CanBeDoneBy`, `EstimateCost` | Once a second per free crewman, while the task waits | No physics, no scene search |
| `IPieceSource.Handles`, vetoes, `FoodKind.Matches`, `StockKind.Matches` | For each item, whenever the crew look through the stores | A component or type check |
| `AddUrgency`, `OperationDefinition.CanStart` | Up to once a second | Cheap |
| `ISightingSource.Sweep` | Every 2 s, with a lookout posted | Only what you already track |
| `GetStations`, `GalleyRecipe.WhyNot` | Rarely: a station rebuild; the conversation opening, or an order | May search the boat |
| `WorkStage.Until`, `OperationCommand.WhyNot` | Once a second | A few field reads |
| `LookAt`, `AimSpec.Target`, `CrewPoseDefinition.Write`, `OnEachFrame` | Every frame | Return what you have; set bones |
| A visibility factor (`CrewLookout.AddVisibility`) | For each thing the lookout might see, each sweep | Arithmetic |
| `StayWithAnchor` (an option, not your code) | Every frame, per man | Costs us a mesh query each: only while the gun moves |

## 17. Advanced stations (e.g. cannons)

This section is for stations that need more than one man walking up and working: a team with named places, orders the
player gives mid-operation, and aiming. The examples man a cannon, but the same pieces fit a capstan, a pump or a
swivel gun. Virtual Crew owns where a crewman is, which way he faces and whether he is busy; the station itself, its
shots, hit rolls and damage stay with your mod.

**A team at a station: manning a cannon.** Name the places; mark the ones a short crew may leave empty. Override `CrewNeeded` (the fewest that
will do) and `CrewWanted` (the full team).

```csharp
// members
private static readonly StationSlot[] GunPlaces =
{
    new StationSlot("captain", new Vector3(0f, -1f, -0.9f), Vector3.zero),                 // the first is the lead
    new StationSlot("loader", new Vector3(-0.7f, -1f, 0f), Vector3.zero, optional: true),
};
```

Give them as `StationSpec.Slots`. Then the stages:

```csharp
// members
internal sealed class ServeGun : StationTask
{
    private readonly Func<bool> _runOut;
    public ServeGun(CrewStationRef gun, Func<bool> runOut) : base(gun) { _runOut = runOut; }
    public override string Label => "Serve the gun";
    public override int CrewNeeded => 1;
    public override int CrewWanted => 2;

    protected override IEnumerable<WorkStage> Stages
    {
        get
        {
            // Only the loader does this; with no loader, the captain walks to the loader's place and does it.
            yield return new WorkStage { Label = "loading", Duration = new GameSeconds(4), Pose = CrewPose.Ram, Slot = "loader" };
            // Ends when your gun has run out (asked once a second), or gives up after 20 s.
            yield return new WorkStage
            {
                Label = "running out", Until = _runOut, Timeout = new RealSeconds(20), Pose = CrewPose.Heave,
                Team = new[] { new SlotWork("captain", CrewPose.Stand) },
                OnTimeout = c => c.Fail("jammed"),
            };
            // While you turn the gun, each man keeps his place at it.
            yield return new WorkStage { Label = "laying", Until = () => true, StayWithAnchor = true, Pose = CrewPose.Work };
        }
    }
}
```

- `c.CrewAtWork` says how many are at work, so a short team can be slower. A team isn't topped up once started.
- `KeepFacing` keeps a man facing the station while he steps back. `HandsOn` puts the hands somewhere other than the
  anchor.
- `StayWithAnchor` follows at a walk at most, and stops at the deck's edge: recoil can't drag a man overboard.

**Orders while an operation runs.** Orders such as "Fire" or "Hold fire" show as buttons beside Stop in the First Officer
window:

```csharp
// members
internal sealed class Broadside : CrewOperation
{
    private bool _holding;
    public override string Id => "mymod.broadside";
    public override string Label => "Broadside";

    protected override void OnStart()
    {
        SetCommands(
            new OperationCommand("hold", "Hold fire", () => _holding = true, () => _holding ? "holding already" : null),
            new OperationCommand("fire", "Fire", () => _holding = false, () => _holding ? null : "not holding"));   // run, then why not
    }

    protected override void OnTick(double dt) { }
}
```

**Aiming** a hand weapon:

```csharp
// members
private IEnumerable<WorkStage> Volley(GameObject musket, Func<Vector3?> target)
{
    yield return new WorkStage { Label = "make ready", Duration = new GameSeconds(2), Pose = CrewPose.Stand, HeldPrefab = musket };
    yield return WorkStage.Aim("aim", target, toleranceDegrees: 3f, arcDegrees: 60f, holdSeconds: 0.6, giveUpSeconds: 10, onDone: c =>
    {
        if (c.Aim != AimResult.OnAim) return;
        Transform gun = c.HeldItem(c.Crew[0]);   // your musket, +z along the aim: find your muzzle on it
        // roll the shot with c.Crew[0]'s stats, then smoke and sound: all yours
    });
}
```

The target is asked every frame (lead it there); null means lost. He turns first, up to the arc either side of the
station's facing, then presents. Without Player Model he still turns and the stage still ends.

**Smoke and fog.** If your mod adds something that hides ships (gun smoke, fog banks), tell the lookout how far he can
see through it:

```csharp
// statements
CrewLookout.AddVisibility("mymod", (eye, target) => 0.3f);   // 0 to 1: range multiplier from eye to target, asked often
CrewLookout.RemoveVisibility("mymod");
```

## 18. Advanced crew (e.g. posing, attaching, raycasting)

This section is for mods that work with the crew's bodies: dressing them, posing them, testing whether a shot hits one,
and simulating crew fighting. Virtual Crew owns each crewman's figure; clothing, weapons, health and other people's
figures stay with your mod. Figures and poses need Sailwind Player Model; without it, lookups return null and stages
show their fallback pose.

**Figures.** Look one up by crew id, hang things on it, and dress it again when it changes:

```csharp
// statements
string id = VirtualCrewApi.Crew.Aboard()[0].Id;
Transform hand = CrewFigures.Bone(id, "Hand_R");     // null without Sailwind Player Model
CrewAttachment hat = CrewFigures.Attach("mymod", id, "Head", myHatPrefab, new Vector3(0f, 0.2f, 0f), Quaternion.identity);
VirtualCrewApi.Events.Subscribe<CrewFigureChanged>(e => { /* re-dress e.CrewId as you keep it */ });
hat.Dispose();   // takes it off
```

We put an attachment back whenever his figure is rebuilt (back from shore, re-dressed), until you dispose it or a game
is loaded. Its colliders are turned off: crew figures are children of the boat. The offset is in metres and the copy
keeps your prefab's size; it is shown even if you keep the prefab inactive. If you parent things to a `Bone` yourself,
note that the rig's bones are scaled 0.01.

**Poses.** Register one by id and name it in a stage (`PoseId`). Its `Write` runs **every frame**, after the body has
animated the parts you didn't take; we put the bones back afterwards. `Crouch`, `Ram` and the two aims are built this
way.

```csharp
// statements
CrewFigures.RegisterPose(new CrewPoseDefinition("mymod.swivel", CrewBodyParts.Arms, f =>
{
    Transform grip = f.HandsOn;                         // the stage's hands target
    f.PutHand(true, grip.position, grip.position + f.Root.right * 0.4f - f.Root.up * 0.4f);
    f.PutHand(false, grip.position + grip.forward * 0.3f, grip.position - f.Root.right * 0.4f - f.Root.up * 0.4f);
}) { Crouch = 0.4f, FixedToShip = true });
```

Leave the legs out of `Parts` and he can still walk. Without Player Model the stage shows `Fallback`. A stage's
`LookAt` turns his head toward a point.

**Crew being hit.** No colliders and no health on our side: test, then decide.

```csharp
// statements
Vector3 muzzle = Vector3.zero, dir = Vector3.forward;
CrewHit? hit = CrewFigures.Raycast(muzzle, dir, 60f);            // the first crewman on the line, or null
if (hit.HasValue && hit.Value.Part == "head")
    CrewFigures.KnockDown(hit.Value.CrewId, 8, "musket ball");   // his task ends Abandoned; he falls, then gets up
foreach (CrewHit h in CrewFigures.Within(muzzle, 2.5f)) { }      // splinters
```

Test the ship yourself (a `Physics.Raycast`) and compare distances: crew are tested on their own. When one man of a
team goes down, the team's task ends: submit it again.

**Simulating crew fighting.** Virtual Crew has no combat model and doesn't chase. Put a marker where a fight happens, submit a one-man task there that outranks work
(priority 90 and up, or `PreemptsAtAnyPriority`), and play it in rounds of 2 or 3 seconds: one against one, spots about
2 m apart, `BattleStations` raised first. If he loses, `KnockDown`.

**Deck spots.** For anything your mod stands on deck: passengers, prisoners, boarders:

```csharp
// statements
Vector3? spot = CrewDeck.FindSpot(Vector3.zero);                 // level, clear, with headroom; costly
if (spot.HasValue)
{
    DeckReservation keep = CrewDeck.Reserve("mymod", spot.Value, 0.6f);   // crew won't rest or idle there
    IReadOnlyList<Vector3> path = CrewDeck.Route(spot.Value, Vector3.zero);   // corners over the deck, or null
    keep.Dispose();
}
```

Crew may still walk through a reserved spot; they don't avoid people. Reservations go on a load.

## 19. The navigator's records and the pilot's orders

New in API 1.1: check `VirtualCrewApi.ApiVersion >= new Version(1, 1)` before touching these. They only read; for a
chart, a log or an overlay that shows what the crew know.

**What the navigator knows is not where things are.** Every position here is the navigators' work, errors and all:
a careless navigator's fix is off, a reckoned position drifts with every mile, and an island charted from bad sights
sits in the wrong place. That is the point of them. Latitude is degrees north and longitude degrees east, as the game's
instruments read them; a degree is the same length on both axes. Times are `GameHours` (day × 24 + hour).

```csharp
// members
private IDisposable _readings, _records, _orders;

private void Subscribe()
{
    _readings = VirtualCrewApi.Events.Subscribe<CrewNavigatorReading>(e =>
    {
        if (!e.Failed && e.HasLatitude && e.HasLongitude) PlotFix(e.Latitude, e.Longitude, e.At);
    });
    _records = VirtualCrewApi.Events.Subscribe<CrewNavigatorRecordsChanged>(e => _chartDirty = true); // redraw in your Update
    _orders = VirtualCrewApi.Events.Subscribe<CrewPilotOrderChanged>(e => _courseDirty = true);
}

private void Redraw()
{
    NavigatorPosition here = CrewNavigator.Position();               // null until they have a fix or a reckoning
    foreach (NavigatorIsland island in CrewNavigator.Islands())
        if (island.HasPosition) DrawIsland(island.Key, island.Name, island.Latitude, island.Longitude, island.TrustDegrees);
    foreach (NavigatorReckoningChain chain in CrewNavigator.Reckoning())
        if (chain.HasStartPosition)
            foreach (NavigatorReckoningLeg leg in chain.Legs) DrawLegEnd(leg.EndLatitude, leg.EndLongitude);

    PilotOrder order = CrewPilot.Order();
    if (here != null && order?.CourseDegrees != null) DrawCourseLine(here, order.CourseDegrees.Value);
    if (order?.HasDestinationPosition == true) DrawDestination(order.DestinationLatitude, order.DestinationLongitude);
}
```

- **Readings.** `CrewNavigatorReading` comes for every reading, a failed one too (rain, storm, a missed noon). The
  chip log gives `Knots` and no position. A fix taken moored at an island charts it and names it in `IslandKey`.
  The reading is what that instrument showed; `Position()` has what its session came to.
  A fix carries `ErrorDegrees`, how far it may be off by its taker's word (their Intelligence as the crew believe it,
  less any bluster the First Officer has seen through), and `Position()` gives the same for a plain fix: draw the fix
  with the square ± that around it.
  Since API 1.2 it also names its instrument (`InstrumentId`, `InstrumentName`; ours are in `NavigatorInstrumentIds`) and its
  session (`SessionLabel`, what that comes to so far, the shape its lines make in `SessionShape`, and every line in it). Lines
  that make no position yet come with no latitude or longitude, and no failure. An instrument of another mod's has
  `Instrument == NavigatorInstrument.Other`: tell those apart by id.
- **Your own instrument** (since API 1.2): [section 21](#21-an-instrument-for-the-navigator).
- **The chart.** `CrewNavigator.Islands()` is every island with a sight, by name; `Island(key)` one of them. Its
  position averages its sights, the newest counting most; `Sights` lists them, `TrustDegrees` says how far it may be off,
  and `SightsDisagree` that some navigator is worse than they claim. Island keys are stable and are what every event
  and order names islands by. `Name` is the Island Log's: "Island #5" until the Captain sets foot on a portless island.
- **The voyage track.** `CrewNavigator.Track()`: each day's noon sights at sea, averaged, one entry a day.
  `CrewNavigator.Fixes()` (new in API 1.2: check the version first) has every hour's: one fix for each sight session. A
  session takes in every position reading for three game hours from its first, and its fix changes as they join, so
  replace what you drew for the same `Label` ("D125-Day-1"). Either may have a latitude or longitude alone.
- **Dead reckoning.** `CrewNavigator.Reckoning()`: chains of chip log legs, each run from a fix or from the island the
  ship cast off from, for the last 30 days. A chain from an uncharted island has no latitude and longitude: use the
  legs' `EndEastDegrees` and `EndNorthDegrees` from wherever you put that island. `BlindSince` on the open chain says
  the chip log was read with no compass aboard, so the track is lost.
- **Changes.** `CrewNavigatorRecordsChanged` says what changed: an island sighted or struck, a leg added, a chain
  started or ended, or `Loaded` (a save loaded: read everything again).
- **The pilot.** `CrewPilot.Order()` has the mode (heading, wind angle, destination, departure), whether a crew pilot
  is steering it, the destination, and `CourseDegrees`: the compass course the order comes to now, whatever the mode.
  It moves without an event while she beats to windward; `CrewPilotCourseChanged` comes for changes of 20° or more, and
  `CrewPilotArrived` when she reaches the destination. Read `CourseDegrees` at most once a second if you follow it.

## 20. Downtime: furniture and pastimes

> **Beta.** New in API 1.1, and still taking shape: anything in this section may change in a minor version while we
> hear from the first mods that use it. Tell us what works and what doesn't (an issue on this repository).

So that a change can't break your mod:
- Check `VirtualCrewApi.ApiVersion >= new Version(1, 1)`, then `CrewDowntime.BetaVersion == 2`, the version you built
  against. On anything else, log once and leave your furniture as plain furniture. (`BetaVersion` is a
  `static readonly int`, so your mod reads ours when it runs, not the one it was compiled with.)
- Keep every call in a class of its own, called inside try/catch. A changed signature then shows up as a
  `MissingMethodException` you can log, not as your mod failing to load.
- Nothing your mod gives us is saved, so a change never strands a save.

```csharp
// members, in a class only your bridge touches
private const int DowntimeBuiltAgainst = 2;

internal static void MarkFurniture()
{
    if (VirtualCrewApi.ApiVersion < new Version(1, 1) || CrewDowntime.BetaVersion != DowntimeBuiltAgainst)
    {
        Debug.Log("Virtual Crew downtime has changed since this build: furniture stays plain.");
        return;
    }
    try { MarkChairs(); MarkCarpets(); MarkDesks(); }
    catch (Exception e) { Debug.LogWarning("Virtual Crew downtime: " + e.Message); }
}
```

Crew with nothing to do pass the time. After a few idle minutes each one rolls an **activity** by weight: Relax 75,
Join 25 (another idle crewman, at whatever they are doing), Browse 15 (look a desk or a cabinet over), and any your mod
adds. Virtual Crew itself offers the game's paintings, model ships, chronocompasses and big spyglass for Browse, wherever
the player has put them; don't mark those. Relax takes a **place** that serves it when one is in reach, and only sits or lies on the bare deck when there is
none: a crewman never sits on the floor next to a free chair. The player can keep each crewman within 0, 2, 5 or 10 m of
their rest location (Crew Roster, "Wander"); places beyond it don't exist for them.

**Furniture.** Mark the prefab once, where you set it up. Every copy the player buys and places is then a downtime item;
you never track where they are. Positions are in the object's own axes, so describe a Z-up model as it was built. The
helpers in `DowntimePlaces` work the places out from a collider:

```csharp
// statements, once per prefab (only when Virtual Crew is loaded: put this in a class of its own)
var seat = chairPrefab.GetComponent<BoxCollider>();
CrewDowntime.Mark(chairPrefab, new DowntimeItemSpec
{
    Key = "kemy.chair", DisplayName = "Chair", Appeal = 1.3f,
    Up = Vector3.forward,                                                   // this model is Z-up
    Places = new[] { DowntimePlaces.Seat(seat, up: Vector3.forward, front: Vector3.up) },
});

var rug = carpetPrefab.GetComponent<BoxCollider>();
CrewDowntime.Mark(carpetPrefab, new DowntimeItemSpec
{
    Key = "kemy.carpet", DisplayName = "Carpet", Up = Vector3.forward, EitherFaceUp = true,
    // two sitting, or one lying along the middle: places that overlap are never held at once
    Places = DowntimePlaces.Over(rug, Vector3.forward, 0.9f, DowntimePosture.SitFloor, DowntimePosture.Lie),
});

var top = deskPrefab.transform.Find("Collider top").GetComponent<BoxCollider>();
CrewDowntime.Mark(deskPrefab, new DowntimeItemSpec
{
    Key = "kemy.navdesk", DisplayName = "Navigator's desk", Appeal = 1.2f,
    Activities = new[] { CrewDowntime.Browse },                            // a place to look over, not to rest
    Places = DowntimePlaces.AlongEdge(top, Vector3.up, Vector3.forward, 1.0f, DowntimePosture.Stand, 0.3f, deskPrefab.transform),
});
```

| Helper | Gives |
|---|---|
| `Seat(collider, up, front)` | one seat on the top face, approached from the front; `SitEdge` (legs hanging) when it's over 0.6 m high |
| `AlongEdge(collider, up, front, spacing, posture)` | places along the front edge: standing at a desk, sitting on a bench |
| `Over(collider, up, spacing, postures...)` | floor places on the top face; a `Lie` in the list adds one lying along the middle (1.8 m long or more) |
| `InFront(collider, up, front)` | one standing place before the front face, looking at it: a cabinet, a shelf |

Each takes an optional `anchor` when the collider is on a child (the desk above). Or build `DowntimePlace`s by hand:
`Approach` is where they stand before the last step (on the walkable deck), `Body` the surface under the hips (seated),
the head (lying) or the feet (standing), `FaceToward` what they face (or where the feet point).

- **Usable** means: placed aboard (not in a hand or a pocket, not on the dock), within `MaxTilt` (25°) of upright (either
  face with `EitherFaceUp`), its approach on the deck, not reserved (`CrewDeck.Reserve`), free, no one else's body in the
  way, and room overhead for a seat. Checked twice a second while used: pick up a chair and its sitter stands at once.
- **Together.** Places on one item are company, and so are items within 1.2 m of each other (`GroupWithNearby`): a chair
  set by a desk talks with whoever is at the desk. `Group` links items nearness can't.
- **Choosing.** Within an activity, places are drawn by `Appeal / (1 + distance / 5 m)`. Appeal only ranks places against
  each other, never against the deck.
- **Objects you track yourself**, or that need logic: an `IDowntimeProvider` (`CrewDowntime.Register`), asked when the
  boat changes, after `CrewDowntime.Invalidate()`, and otherwise at most every 10 s while someone chooses. Keys are your
  mod id, a dot, and a name; a marked item's key also gets "@" and where it stands.

**A pastime of your own.** Subclass `DowntimeActivity` and register it. A plan is data and we carry it out (the walk, the
wander radius, claims, getting up); your callbacks only add to it:

```csharp
// members
private sealed class Shanty : DowntimeActivity
{
    public override string Id => "shanty.sing";
    public override string Label => "singing a shanty";
    public override double Weight(DowntimeContext ctx) => ctx.HourOfDay > 18 && ctx.HourOfDay < 22 ? 20 : 5;
    public override bool CanStart(DowntimeContext ctx) => ctx.IdleCrew.Count > 0;      // nobody to sing to
    public override DowntimePlan Plan(DowntimeContext ctx) => DowntimePlan.Here(DowntimePosture.Stand, 60f);
    protected override void OnBegin(IDowntimeCrew crew)
    {
        PlaySong(crew.Figure);
        crew.Say("shanty.verse");       // a section of your own
    }
    protected override void OnEnd(IDowntimeCrew crew, DowntimeEnd why) => StopSong(crew.Figure);
}

// statements, once
CrewDowntime.RegisterActivity(new Shanty());
```

- `Plan` returns `DowntimePlan.AtPlace(place)` (the default picks one of `ctx.Places`, the usable places serving your
  activity), `Here(posture)` or `Near(point, posture, faceToward)`; null means not now.
- Others join through Join: `PlanJoin` says how (the default takes a free place in the same group, else stands facing
  them). Return false from `Joinable` for something done alone.
- `Weight` and `CanStart` are asked once per choice per crewman, `Plan` once; `OnFrame` runs every frame while they're at
  it, so keep it cheap. A callback that throws is logged once; one thrown from `OnFrame` ends the activity.

**Its lines.** In a `VirtualCrewLines` file ([section 6](#6-lines-for-the-crew)), with no code but `Say`:

```
[bark.downtime.shanty.sing]
@chance 60%
Who knows this one?

[chat.shanty]
(activity=shanty.sing) You're flat, {target}. #flat

[chat.shanty.reply]
(answers=flat) The sea doesn't mind.

[look.status]
(status=idle, activity=shanty.sing, weight=5) Join in, Captain!
```

- `bark.downtime.<activity id>` is said as they begin: half the time unless `@chance` says otherwise, and at most once
  in 5 minutes among the whole crew. A character a section name can't hold, such as `-`, is written `_`.
- `crew.Say(section, tokens)` speaks a section of your own, whatever else is being said: space it out, above all in `OnFrame`.
- `activity` is what the speaker is doing in downtime, by id (ours too: `vc.relax`, `vc.join`, `vc.browse`), and in a
  conversation `target_activity` is the other's. Neither is set for someone not in downtime. Put `activity` on every
  opener of a `[chat.<topic>]` that belongs to your pastime, or it comes up anywhere.

**Holding it off.** `using (CrewDowntime.Hold("dw", "battle stations")) { ... }`, or keep the `IDisposable`: while any
hold is on, idle crew stand at their rest locations and anyone seated gets up. `CrewDowntime.ReleaseAll("dw")` lets go of
all yours. Holds aren't saved.

**Reading.** `CrewDowntime.OnBoat()` (items, places, who holds each), `Occupant(placeKey)`, `ActivityOf(crewId)`,
`Activities()`, and the event `CrewDowntimeChanged` (began or ended, with the place). Beds aren't downtime: crew sleep
in `ShipItemBed`s as before, and a lying place is a nap with no rest in it. A bed that swings: [section 22](#22-beds-and-seats-that-move).

## 21. An instrument for the navigator

New in API 1.2: check `VirtualCrewApi.ApiVersion >= new Version(1, 2)` first, and register from a method of its own. On an
older Virtual Crew there is no `NavigationInstrument` to find.

You say what to measure. The navigator measures it, misreads it a little by their skill, and works out where the ship is.
In return your instrument gets a button in the Navigator window, a row in Allowed Instruments, the first officer's orders, and a
place in the fix, the reckoning, the charts and the logs.

```csharp
internal sealed class StarFix : NavigationInstrument
{
    public override string Id => "mymod.star_fix";       // saved, so never change it
    public override string DisplayName => "Star Fix";
    public override IReadOnlyList<InstrumentItem> Items { get; } = new[]   // all must be aboard; the navigator holds the first
    {
        new InstrumentItem("quintant", item => item.GetComponent<Quintant>()),
        new InstrumentItem("almanac", item => item.name == "almanac"),
    };

    public override float FromLocalHour => 18;           // by night
    public override float UntilLocalHour => 6;
    public override IReadOnlyList<float> OrderedAt => new[] { 0f };        // by the first officer; never by default
    public override IReadOnlyList<string> Supersedes => new[] { NavigatorInstrumentIds.Quadrant };   // left alone then
    public override int DialMinutes => 1;                // positions to the nearest 1'; ours are to 15'

    public override IEnumerable<Measurement> Take(SightSession session)
    {
        // The three of them that cross best.
        foreach (var sight in session.BestOf(Sky.Stars.Select(Sight), 3))
            yield return sight;                          // read before we carry on: session.Lines has it now
    }

    private static Measurement Sight(Star star)
    {
        // How high it would stand, seen from any latitude and longitude at any time: your own formula.
        var sight = Measurement.Of(star.Name, 1.5 / 60, (lat, lon, time) => Sky.HeightOf(star, lat, lon, time.Value));
        sight.Lowest = 5;                                // out of reach below and above these
        sight.Highest = 72;
        return sight;
    }
}

// in Ready, once
CrewNavigator.Register(new StarFix());
```

**What can be measured:** any number that depends on where the ship is.

| Measurement | Its line on the chart |
|---|---|
| `Measurement.Latitude(precision)`, `Longitude(precision)` | Along the parallel or the meridian |
| `Measurement.BearingTo(name, lat, lon, precision)` | From that place, through the ship |
| `Measurement.MilesTo(name, lat, lon, precision)` | A circle round that place |
| `CrewNavigator.BearingToIsland(key, precision)`, `MilesToIsland` | The same, for an island on the navigator's chart. Null when they have no position for it |
| `Measurement.Of(name, precision, at)` | Any other: you give the function |

The world is flat: a degree is 140 miles both ways. Bearings are from true north, latitude is degrees north, longitude degrees east.

- **`Precision` is the most the best navigator misreads it by,** in its own units. Lesser ones misread it by more, so give the
  instrument's own worth and leave their skill to us.
- **`At` is what the navigator believes; `Reads` is the world.** Leave `Reads` unset and it reads what `At` gives where the ship
  truly is. Set it when the two can differ: a buoy that has dragged, a crooked compass. The fix is then off too, and nobody aboard knows.
- **`At` is arithmetic only.** It may be called some thousands of times for one sight, and goes on being called until the session
  ends. It must change steadily with latitude or longitude.
- **You never learn the true position or anyone's skill from us.** `session.Estimated` is where the navigator thinks the ship is, and
  null when they have no idea. Choose what to measure from that.

**What the sights make.** Every reading of three game hours, with any instrument, goes into one session and makes one fix.

| The session's lines | Comes to |
|---|---|
| One | No position. The dead reckoning, if there is one, moves to the nearest point on it |
| Two that cross at 30° or more | A fix |
| Three | A fix inside their triangle, which shows how good it is |
| More, or a thin triangle | A fix, and a ring that touches them all |

Lines within 10° of each other count as one. Give a bearing with a distance where you can: they always cross. Two distances fit two
places, and the navigator takes the nearer to where they thought they were.

**A turn.**
- Sights are taken one at a time, 12 at most, each for `SightTime` scaled by `SightSpeed` (by default 9 to 5 seconds, by Dexterity).
- Rain, or the navigator called away, may end a turn early. What was read counts.
- A sight outside `Lowest` and `Highest` takes its time and gives no line: `session.Lines` hasn't grown, so offer another.
- `CanUse` is asked last, about once a second while the window is open. Say why not in a sentence for the player.
- `NeedsSky => false` for one that works in the rain. `SpentFor` is how long before it can be used again (2 hours by default).
- An instrument that throws, or gives no number, is logged and left out until the next load.

**Talking it through.** From 0.4.4 on, a navigator now and then talks a turn through, if your lines have the section. It is drawn once a
turn (`@chance`, 25% by default), so they talk through every sight of it or none.

| Section | Said |
|---|---|
| `bark.nav.narrate.<id>` | As each sight begins |
| `bark.nav.narrate.<id>.reading` | Halfway through one of 15 seconds or more |
| Either with `.int1` or `.int7` after it | In place of it, by a navigator whose Intelligence is 1 or 7 just now. Exhausted counts as 1 |

They know `{measured}`, `{instrument}`, `(sight=1)` for the first of the turn, and your facts. To say why this star, set what a fact of
yours gives just before you `yield return` it:

```
[bark.nav.narrate.mymod_star_fix]
(sight=1) {measured} first, low in the {mymod_where}.
(sight>1, mymod_why=crossing) Now {measured}. Its line cuts across the last one.

[bark.nav.narrate.mymod_star_fix.int1]
That's {measured}. Or the one next to it.
```

**Traps.**
- All but `Take`, `CanUse`, `SightTime` and `SightSpeed` are read once, at `Register`.
- `Items` is asked of every item aboard: a component or name check, no more.
- Speed, heading and depth can't be measured: they don't change steadily with position.

`CrewNavigator.Instruments()` says what is aboard, allowed and ready, and why not. A finished turn comes as a `CrewNavigatorReading`
([section 19](#19-the-navigators-records-and-the-pilots-orders)) with your id. The sample's
[MarkBearings.cs](https://github.com/JohnGilb/SailwindVirtualCrew/blob/main/Samples/CrewApiSample/Crew/MarkBearings.cs) is a whole one,
with sea marks in place of stars.

## 22. Beds and seats that move

New in API 1.3, and **beta** (`CrewRestFrame.BetaVersion`, as with [downtime](#20-downtime-furniture-and-pastimes)).

The crew take a bed as fixed to the boat. If yours swings, or isn't always a bed, add a `CrewRestFrame`: to the prefab, once, or
to the object. A hammock:

```csharp
static class CrewSide // only touched once Virtual Crew is known to be loaded
{
    public static void AddTo(GameObject hammock, Transform swinging)
    {
        var rest = hammock.AddComponent<CrewRestFrame>();
        rest.Follow = swinging;  // the part you already move each frame
        rest.Usable = false;     // rolled up, to begin with
    }

    public static void SetHung(GameObject hammock, bool hung) => hammock.GetComponent<CrewRestFrame>().Usable = hung;

    public static bool CrewmanIn(GameObject hammock) => hammock.GetComponent<CrewRestFrame>().Occupied; // to calm the swing
}
```

- **The sleeper moves with `Follow`.** How they lie is worked out once, as they get in, and kept in `Follow`'s own space. There is
  nothing to call each frame, and no patch to keep up to date.
- `Up` is `Follow`'s own axis that points up when it hangs still. If your model's axes are turned, make an empty child without
  rotation, swing it with the rest, and give that as `Follow`.
- The bed's sleep position (`ShipItemBed.sleepPos`) must move as `Follow` does: make it a child, or swing it too.
- **`Usable = false`** and it is no bed: the crew don't go to it, it can't be reserved, and whoever is in it gets up within a second
  or so.
- **`Occupied`**, `Occupants` (crew ids) and the event `OccupantsChanged` tell you who of the crew is in it. The player is
  `GameState.inBed`, as before.
- **Not only beds.** On a [downtime](#20-downtime-furniture-and-pastimes) item it does the same for its seats and lying places: a
  swing, a rocking chair, a bosun's chair. Keep the item's `Anchor` on a part that stays put, and give the moving part as `Follow`.
  A seated body follows the seat's place and direction but sits upright.
- Without Player Model, the crew's plain figures lie still.

## 23. Names for sails

If your mod lets the player name masts or sails, have the crew use those names:

```csharp
CrewSails.AddNames("mymod.sails", sail => MyNames.Of(sail.GetComponent<Sail>())); // null: leave it alone
```

New in API 1.4: check `VirtualCrewApi.ApiVersion >= new Version(1, 4)` first, and call it from a method of its own. It is asked about
a sail at most once a second, while something shows its name. A name that the player gives a sail in our Ship window wins over yours.

One line, without tags: `<` and `>` are left out, and so is anything past 40 characters. It only changes what is shown, and we never save
it. Don't rename the game's own mast and sail objects instead: a sail could lose its groups and orders.

## 24. Not possible yet

- Sending the pilot to a sighting (`CanBeMarked` has no effect yet).
- Giving the pilot or navigator orders: `CrewPilot` and `CrewNavigator` only read, but for that.
- Keeping data on a crewman in our save. Keep it in yours, by `CrewMemberInfo.Id`.
- **Hot reload** of Virtual Crew, a developer feature: your mod stays bound to the copy it first met. Restart the game.

Need something else? Open an issue on this repository and say what your mod wants the crew to do.
