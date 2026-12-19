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
17. [Not possible yet](#17-not-possible-yet)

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
    internal const string ModId = "dw";   // starts every id you give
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
- **Ids start with your mod's id and a dot**: `dw.gunner`. Players' choices are saved by id, so don't change one later.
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
        VirtualCrewApi.Crew.IsRole(member, "dw.gunner") || VirtualCrewApi.Crew.IsDeckhand(member);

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
var task = VirtualCrewApi.Tasks.Submit(new ServeGunTask("dw.gun1", keg, () => true), "dw");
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
    public string ModId => "dw";

    // Asked when the crew's boat changes, on a load, and after CrewStations.Invalidate().
    public IEnumerable<StationSpec> GetStations(Transform boat)
    {
        foreach (Transform gun in boat)
        {
            if (gun.name != "dw_gun") continue;
            yield return new StationSpec
            {
                Key = "dw.gun@" + gun.localPosition.ToString("F1"),
                DisplayName = "Long gun",
                Anchor = gun,
                StandOffsets = new[] { new Vector3(0f, 0f, -1.4f) },   // behind the breech
                FaceTowardLocal = Vector3.zero,
                RoleHint = "dw.gunner",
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

## 5. A role

```csharp
// statements
VirtualCrewApi.Roles.Register(new RoleDefinition
{
    Id = "dw.gunner",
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
| `bark.lookout.sight.<kind>`, and `.identified`, `.lost` | The lookout calls your sighting |
| `op.<id>.start`, `.stage`, `.done`, `.failed`, `.stopped` | An operation moves on |

```
[bark.task.serve_gun]
Sponge and load!
(dex>=4) Two minutes a broadside, Captain. Watch me.
```

From code, `VirtualCrewApi.Crew.Say(member, "dw.gun_ready", tokens)` speaks a section of your own. It is said
whatever else is being said, so space yours out. A token we don't know is logged as a warning when the file loads;
if you pass it, the line still works.

## 7. Sightings for the lookout

Tell the lookout what exists. They work out whether they can see it: height, light, weather, Wisdom, spyglass, and land
in the way.

```csharp
internal sealed class PirateSightings : ISightingSource
{
    internal static Transform Pirate;   // whatever your mod already tracks

    public string Kind => "dw.pirate";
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
    Id = "dw.grappled",
    DisplayName = "Grappled",
    Group = "Dangerous Waters",
});
officer.SetCondition("dw.grappled", true);    // when it becomes true
officer.SetCondition("dw.grappled", false);   // and when it stops: it can't fire again before that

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
        _task = Submit(new ServeGunTask("dw.gun1", _keg, () => true));   // cancelled with the operation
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
    Id = "dw.clear_for_action",
    DisplayName = "Clear for action",
    NeedsFirstOfficer = true,
    CanStart = c => c.HasCrew(VirtualCrewApi.Crew.IsDeckhand) ? null : "there's nobody to man the guns",
    Create = () => new ClearForAction(keg),   // a new one each time
});
if (VirtualCrewApi.FirstOfficer.StartOperation("dw.clear_for_action", out string why) == null)
    Debug.Log("Not now: " + why);
```

- The player starts and stops it in the First Officer window, or attaches it to a trigger in Standing Orders.
- It is refused while another operation, or another mod, has a control it needs.

*Ours to compare:* kedging (`KedgeOperation`).

## 10. Alerts

```csharp
// statements
VirtualCrewApi.Alerts.Raise("dw.battle", AlertLevel.BattleStations, "Pirate closing!", "dw", RealSeconds.FromMinutes(10));
VirtualCrewApi.Alerts.Clear("dw.battle");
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
            _hold = VirtualCrewApi.Controls.Hold(key.Value, "dw.shot_away." + key.Value.Id, HoldStrength.Block, "dw", "shot away");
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
    Id = "dw.shot",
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
IDisposable urgency = CrewUpkeep.AddUrgency("dw.battle",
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
`CrewPostChanged`, `CrewAlertChanged`, `CrewControlChanged`, `CrewSightingChanged` and `CrewOperationChanged`. Handlers run
at once, inside our update: keep them short.

## 16. Performance

Sailwind is short of CPU time. **Calls are cheap unless their XML remarks start "Cost:".** Prefer events to polling.

| Call | Use it |
|---|---|
| `CrewStations.Register`, `Unregister`, `Invalidate` | Expensive: once, after all your changes |
| `CrewLookout.InSight()` | Expensive: when you need an answer. For your own kinds, use `CrewSightingChanged` |
| `CrewStations.OnBoat()`, `CrewLookout.CanSee`, `CrewControls.SailKeys()`, `CrewGalley.Order` | Not every frame |
| `Tasks.Snapshot()`, `Crew.Aboard()` | At most once a second |

| Your code | Is called | So |
|---|---|---|
| `OnFrame` (tasks, operations) | Every frame | Only what must follow the frame |
| `CanBeDoneBy`, `EstimateCost` | Once a second per free crewman, while the task waits | No physics, no scene search |
| `IPieceSource.Handles`, vetoes, `FoodKind.Matches`, `StockKind.Matches` | For each item, whenever the crew look through the stores | A component or type check |
| `AddUrgency`, `OperationDefinition.CanStart` | Up to once a second | Cheap |
| `ISightingSource.Sweep` | Every 2 s, with a lookout posted | Only what you already track |
| `GetStations`, `GalleyRecipe.WhyNot` | Rarely: a station rebuild; the conversation opening, or an order | May search the boat |

## 17. Not possible yet

- **Aiming.** A crewman can go to a place, face a point and hold an item. They can't aim an item at a moving target.
- Sending the pilot to a sighting (`CanBeMarked` has no effect yet), and instruments for the navigator.
- Keeping data on a crewman in our save. Keep it in yours, by `CrewMemberInfo.Id`.
- **Hot reload** of Virtual Crew, a developer feature: your mod stays bound to the copy it first met. Restart the game.

Need something else? Open an issue on this repository and say what your mod wants the crew to do.
