# Other mods

[Back to the README](../README.md)

Virtual Crew needs one mod, and works with these if you have them. None of the optional ones need setting up.

## Required

- **ModSaveBackups** (<https://github.com/bryon82/ModSaveBackups>): stores the crew in your save.

## Recommended

- **Player Model** (<https://github.com/DiamondMiner99/sailwind-playermodel>): crew get real bodies that walk the deck, climb, sit,
  sleep and put their hands on the helm and winches. You can also edit each crewman's look. Without it the crew are simpler
  figures. Settings: `Integrations.UsePlayerModelBodies`, `Integrations.CrewHeelLean`.

## Optional

| Mod | What the crew do with it |
|---|---|
| **Cargo Controller** (<https://github.com/JakeInABoat/SailwindCargoController>) | Works only with an awake [Supercargo](Roles/Supercargo.md) aboard. Adds the **Z** key: grab the next port cargo while aboard, or the next ship cargo while ashore. |
| **Profit Percent** (<https://github.com/alesparise/Profit-Percent-Sailwind-Mod>) | Works only with an awake Supercargo aboard. |
| **Scrambled Seas** (<https://github.com/NANDbrew/scrambled-seas>) | The [Navigator](Roles/Navigator.md) reads the mission boards to guess where ports lie, and the Supercargo treats island groups as regions. See [Charts](Features/Charts.md#scrambled-seas). |
| **Simple Tides** (<https://github.com/NANDbrew/SimpleTides>) | Depth charts can show low water, the Navigator's report gives the tide, and docking and departure plan for it. |
| **Economy Overhaul** | The [Lookout](Roles/Lookout.md) tells whose colours a trading ship flies. Cargo for loading is set out on the dock in tidy blocks, and crates go into the slots of pallets nailed down in your cargo area. Parts of the [cargo area](Features/Cargo.md#the-parts-of-the-area) can be kept from water-sensitive cargo. |
| **Terra Incognita** | The [Quartermaster](Roles/Quartermaster.md) can scavenge an island for food, and fills the water barrels when you anchor off an oasis. Islands you land on get the names you give them on charts. |
| **Climate** (<https://github.com/bryon82/SailwindClimate>) | With the small bridge mod Climate Crew (`ClimateCrew.zip`, with the [releases](https://github.com/JohnGilb/SailwindVirtualCrew/releases)), the crew talk about the heat, the cold and the damp. |
| **Realistic Skies** (<https://github.com/KingCam77/Realistic-Skies>) | With the small bridge mod Realistic Skies Crew (`RealisticSkiesCrew.zip`, with the [releases](https://github.com/JohnGilb/SailwindVirtualCrew/releases)), the [Navigator](Roles/Navigator.md) takes star, pole star and sun sights with the quintant and almanac. |
| **NANDTweaks** (<https://github.com/NANDbrew/NANDTweaks>) | With Drunken Sleep on, the [Steward](Roles/Steward.md) asks how long you'd like to forget your worries when serving a drink. |
| **Breathing Lateens** (<https://github.com/FluffyJesus/Breathing-lateens>) | [Deckhands](Roles/Deckhand.md) set yard pitch and sheet ease, dip the yard, and trim lateens by its sail model. Standing orders remember the yard too. |
| **Dizzy Bundle Up** | The Steward takes food and firewood from bundles a piece at a time. |
| **Dizzy Clothesline** | The Steward uses food hung on hooks and clothes lines. |
| **HooksHangMore** | Tools hung on its hooks count as aboard. |
| **SailAdex** | Ports it records as visited count as known to the Lookout. |
| **New Game Plus** | Can bring your crew into a new game. |

To use Cargo Controller and Profit Percent without a Supercargo, turn off
`Integrations.RequireCrewForProfitPercentAndCargoController` ([Settings](Settings.md#other-mods)). The **Z** key works either way; right-click to sell in the Cargo Controller window needs the setting on.

## For mod authors

Other mods can give the crew work, new roles, things to look out for, furniture to relax on, and a say in the ship's stores and
trade. See the [Crew API guide](CrewApiGuide.md).
