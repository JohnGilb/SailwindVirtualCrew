# Settings

[Back to the README](../README.md)

The settings are in `BepInEx/config/com.zorkinian.virtualcrew.cfg`, written the first time you start the game with the mod. A
configuration manager mod lets you change most of them in game. Keys are listed in [Controls](Controls.md); this page covers the
rest of what changes how the game plays or looks. The file itself describes every setting.

## Crew

| Setting | Default | What it does |
|---|---|---|
| `Crew.ExtraWorkingStaminaDrain` | off | Crew at work tire twice as fast as idle crew. |
| `Crew.AutoTrimWatchSeconds` | 150 | With a Max heel set, how long after each auto-trim round the First Officer keeps watching the heel. They watch longer, or again, while they have reefs to shake out. 0 watches all the time. See [First Officer](Roles/FirstOfficer.md#automatic-trim). |
| `Crew.HeaveInGap` | 0.6 m | The gap left between hull and dock on Heave In. |

## Windows and the wheel

| Setting | Default | What it does |
|---|---|---|
| `UI.LockWindowPositions` | off | Windows can't be dragged. Also the Lock/Unlock button in the launcher. |
| `UI.GameItemHintOpacity` | 1 | How solid the mod's key hints are on the game's own things (beds, crates, cargo). 0 hides them; the keys still work. Hints on charts and crew don't change. |
| `UI.CrewWindowKeyInMenus` | off | Let **B** show and hide the crew windows while the game is paused or you're in a shipyard. |
| `UI.SailPictures` | on | Sail orders in the windows are drawn as pictures of the sail. Off, they're words (1/4 Port, Let Fly). |
| `UI.WindowLayoutPerSave` | off | Which windows are open, where and how big is remembered for all your saves together. On, each save has a layout of its own. |
| `UI.ShipPreview` | on | **Sails Then**, the picture beside Standing Orders and Favorites of what their orders do to the sails. The boat icon in their title bars switches it. |
| `UI.CommandWheel` | on | The hold-right-click command wheel. |
| `UI.CommandWheelPictures` | on | Sail orders on the wheel as pictures. |
| `UI.CrewRosterSortOrder` | DateHired | How the Crew Roster lists your crew. |
| `UI.ShowCargoArea` | off | Show the painted cargo area all the time. |
| `UI.ShowKeepStamps` | off | Show "KEEP" on cargo marked Keep. Also a toggle in the Supercargo window. |
| `Cargo.HeavyStartsAt` | sculptures | The least dense goods that count as [heavy cargo](Features/Cargo.md#the-parts-of-the-area). Easier to choose from the list in the Supercargo window. |
| `NavigatorMaps.ShowNavigatorMapWindow` | off | Adds the old Navigator Map window to the launcher. Ask a navigator for a chart instead. Takes effect on restart. |
| `NavigatorMaps.MajorPorts` | empty | Which ports count as major on charts. Empty uses the hub ports. |

## Speech

The crew speak in balloons over their heads, with a mumbled voice.

| Setting | Default | What it does |
|---|---|---|
| `Chatter.Enabled` | on | Crew and recruits speak at all. |
| `Chatter.Volume` | 0.6 | How loud their voices are. |
| `Chatter.TextOnly` | off | Balloons without voices. |
| `Chatter.Chattiness` | 1 | How often they speak: 0 never, 2 twice as often. |
| `Chatter.ActionBarks` | on | Crew call out as they start a job or take an order. |
| `Chatter.Reactions` | on | Crew react to land sighted, mooring, setting off, dawn and dusk, and the like. |
| `Chatter.MaxSimultaneousSpeakers` | 2 | Most crew talking at once. |
| `Chatter.DarkBalloons` | AtNight | Dark balloons with muted text: AtNight, Never or Always. |
| `Chatter.BalloonScale`, `BalloonTextSize`, `BalloonOpacity` | 1, 25, 1 | Size of the balloons, size of their words, and how solid their background is. |

**What they call you:** edit `BepInEx/config/SailwindVirtualCrew/PlayerTitles.txt` (written the first time you play with the
mod, read when the game starts). Your crew use its formal and informal titles, everyone else only the formal ones. With no titles
left in it you're "Captain".

**Your own lines:** put line files in `BepInEx/config/SailwindVirtualCrew/Lines` to add to, or replace, what the crew say.
The format is described at the top of
[Lines/barks.txt](https://github.com/JohnGilb/SailwindVirtualCrew/blob/main/Lines/barks.txt), and the mod's own files are in its
`Lines` folder.

## Ports

| Setting | Default | What it does |
|---|---|---|
| `Citizens.Enabled` | on | Townsfolk stroll, browse the stalls, carry crates, sit, drink and remark on you. Scenery only. Turn off if ports run slowly. |
| `Citizens.Citizen Density for Hubs` | 5 | How crowded the trading hubs are: 1 is about 14 people by day, 5 about 70. |
| `Citizens.Citizen Density for Small Ports` | 1 | The same for every other port. |
| `Citizens.Distance` | 90 m | Townsfolk further than this from you are removed, and new ones appear out of sight. |

The Supercargo's [dockhands](Features/Cargo.md#dockhands) are townsfolk, so they need citizens on.

## Other mods

| Setting | Default | What it does |
|---|---|---|
| `Integrations.RequireCrewForProfitPercentAndCargoController` | on | Profit Percent and Cargo Controller only work with an awake Supercargo aboard. Turn off to use them without one: the **Z** key still works, but right-click to sell in Cargo Controller does not. |
| `Integrations.UsePlayerModelBodies` | on | With Player Model, crew bodies walk and put their hands on the helm and winches. |
| `Integrations.CrewHeelLean` | 0.7 | How far Player Model crew lean back toward upright as the ship heels. |
| `ScrambledSeas.Integration` | on | The Navigator reads Scrambled Seas mission boards. See [Charts](Features/Charts.md#scrambled-seas). |
| `Experimental.TrimTraderSails` | off | With Economy Overhaul, its trading ships set their sails by this mod's trim rules. Looks only. |

## Pilot tuning

`Autopilot.PidMaxP`, `PidMaxI` and `PidMaxD` (0.25) set the top of the Piloting window's tuning sliders. See
[Pilot](Roles/Pilot.md#tuning).

## Reports and logs

The `Report`, `DiagnosticLog`, `Logging` and `Instrumentation` sections control what is kept for problem reports. The defaults
are fine; see [Troubleshooting](Troubleshooting.md).
