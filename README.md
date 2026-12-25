Contributors, please read the Contributor Guide: (<https://github.com/JohnGilb/SailwindVirtualCrew/blob/main/ContributorGuide.md>)

# SailwindVirtualCrew

SailwindVirtualCrew adds crew to Sailwind, both to help sail the ship and as a new kind of progression. As you travel, you collect
and shape a crew who work the sails, steer, navigate, keep watch, trade, and look after you.

**Requires:** [ModSaveBackups](https://github.com/bryon82/ModSaveBackups).
**Strongly recommended:** [Player Model](https://github.com/DiamondMiner99/sailwind-playermodel), which gives the crew bodies that
walk the deck and work the winches. Many other mods add to it: see [Other mods](PublicDocs/Integrations.md).

AI tools were used in the development of this mod.

## Getting started

### 1. Hire some crew

Recruits wait around the **Port Trader** (the one with missions and cargo to buy and sell). Walk up to one and look at them: you'll
see their name and role, and they'll tell you how good they are, which may be a little more than the truth. Press **J** to hire
them.

A good first crew is a **Deckhand** or two and a **Pilot**. A small port has one recruit, a hub port five.

### 2. Give orders

There are three ways to tell the crew what to do:

- **Talk to them.** Look at a crewman and the keys they answer to appear beside them: **J**, **K** and **L** open what their role
  offers. Or, with empty hands, roll the mouse wheel to pick a line and left-click. Right-click once to chat.
- **The command wheel.** Hold **right-click** for half a second. Looking at a sail you get orders for that sail; looking at nothing in
  particular you get orders for the ship (steer this way, moor, anchor, set sail, go ashore, reports). Only orders that make sense
  right now are shown.
- **The windows.** Tap **B** to show the crew windows, hold **B** to free the mouse and click them. The launcher has a button for
  each window.

Every key is listed in [Controls](PublicDocs/Controls.md).

### 3. Work the sails

Your deckhands haul the halyards and sheets for you.

- **One sail:** look at it and hold right-click, then choose Reef, Deploy, or a sheet setting. Or select it in the **Deck Orders**
  window (DO).
- **Rename your sails:** they start named after their mast and sail. Give them names you'll recognise in Deck Orders.
- **Sail groups:** in the **Sail Groups** window (SG), put sails together ("Jibs", "Squares") and order them all at once.
- **Favorites:** in the **Favorite Actions** window (FA), save a set of orders (squares full, jibs 1/2 port) under a key of your own.

More in [Sails and sail groups](PublicDocs/Features/Sails.md).

### 4. Let the pilot steer

Look where you want to go, hold right-click, and choose **Take My Heading**. The pilot takes the helm and holds that course. Or open
the **Piloting** window (PL), press **Assign freshest Pilot**, and click a heading on the compass. Take the wheel yourself at any
time to have her back.

More in [Pilot](PublicDocs/Roles/Pilot.md).

### 5. Look after them

Crew get tired and need beds: about one for every three crew. They're paid a small daily wage and a share of your trading profit. If
you're short they'll work on, though not at their best. More in [Your crew](PublicDocs/Crew.md).

## Your crew

| Role | What they do |
|---|---|
| [Deckhand](PublicDocs/Roles/Deckhand.md) | Work the sails, anchor and mooring lines, bail, swab, row, and fish you out if you fall overboard. Most orders need one. |
| [Pilot](PublicDocs/Roles/Pilot.md) | Hold a heading, an angle to the wind, or a course to a destination. |
| [Navigator](PublicDocs/Roles/Navigator.md) | Take sights with your instruments, keep an island log, and draw charts you can hold. |
| [Lookout](PublicDocs/Roles/Lookout.md) | Call out land and ships, ring the bell, and warn of a collision. |
| [Quartermaster](PublicDocs/Roles/Quartermaster.md) | Keep the ship stocked, the lanterns lit, the hull caulked and the bilge dry. |
| [Supercargo](PublicDocs/Roles/Supercargo.md) | Plan trades, and have the crew load and sell cargo for you. |
| [Steward](PublicDocs/Roles/Steward.md) | Feed you, brew coffee and soup, put you to bed and get you up again. |
| [First Officer](PublicDocs/Roles/FirstOfficer.md) | Run shifts, standing orders and sail trim, and take the ship to a destination. |

What every crewman has in common (stats and bluster, pay, sleep, shore leave, All Hands on Deck, looks and voice) is in
[Your crew](PublicDocs/Crew.md).

## Going further

- [Sails and sail groups](PublicDocs/Features/Sails.md): Deck Orders, groups, favorites and the sail locker.
- [Harbour work](PublicDocs/Features/Harbour.md): mooring, heaving in, putting to sea, docking, kedging and rowing.
- [Cargo](PublicDocs/Features/Cargo.md): painting a cargo area, loading, selling, Keep, and hiring dockhands.
- [Charts](PublicDocs/Features/Charts.md): navigation and depth charts, scroll cases, dead reckoning and Scrambled Seas.
- [Flotilla](PublicDocs/Features/Flotilla.md): crew your other ships and give them orders, near or far.
- [Settings](PublicDocs/Settings.md): speech, townsfolk, windows, and what people call you.
- [Other mods](PublicDocs/Integrations.md): what the crew do with each mod they know.

## Reporting a problem

Press **Ctrl+F12**, or **Report Issue** in the launcher, to write a report with
[Black Box](https://github.com/JohnGilb/SailwindBlackBox), which comes with this mod, and attach it to an
[issue](https://github.com/JohnGilb/SailwindVirtualCrew/issues). See [Troubleshooting](PublicDocs/Troubleshooting.md) for more,
and for known issues.

## Planned

- Crew need food and water each day. (Likely the last big feature, as it touches a lot of game balance.)
- A **Chef**, who cuts how much the crew eat by cooking proper meals. Comes with crew food.
- Deckhands only swab if you have brooms.
- The Pilot only shows the apparent wind angle if you have a wind compass.
- More of the mod moved into conversations and the command wheel.

## For mod authors

Other mods can give the crew work, roles, things to look out for, furniture and pastimes, and a say in the ship's stores and trade.
See the [Crew API guide](PublicDocs/CrewApiGuide.md).

## Credits

Early versions were strongly inspired by [AutoSail](https://github.com/kerseb/AutoSails),
[AutoPilot](https://github.com/kerseb/AutoPilot) and [SailInfo](https://github.com/alesparise/SailInfo-Sailwind-Mod).

- Crew voices use the letter samples from ["Animalese Voices" by Pinguis](https://pinguisxii.itch.io/animalese-voices), licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). The files ship unchanged (renamed) in `Sounds/Animalese` in the release (`audio/Animalese` in this repo); see `LICENSE.txt` there.
- The four bells alarm is ["Four Bells,Ship Time.wav" by Benboncan](https://freesound.org/s/77694/), licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
- The lookout's bell is ["Nautical SFX Short with Fade Out" by OctillionVG](https://freesound.org/s/727234/), released under [CC0](https://creativecommons.org/publicdomain/zero/1.0/).
- The crew appearance editor and its preview studio are adapted from [Sailwind Player Model](https://github.com/DiamondMiner99/sailwind-playermodel) (MIT, © 2026 Sailwind Player Model Contributors); its notice is in [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).

## License

SailwindVirtualCrew is released under the [MIT License](LICENSE). Third-party sounds and code keep their own licenses, listed above.
