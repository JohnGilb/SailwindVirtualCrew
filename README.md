Contributors, please read the Contributor Guide: (<https://github.com/JohnGilb/SailwindVirtualCrew/blob/main/ContributorGuide.md>)

# SailwindVirtualCrew

SailwindVirtualCrew adds crew as both an automation element and a new aspect of in-game progression to Sailwind. As part of your journey, you can collect and curate a crew to assist in managing your ship, your navigation, and quality of life.

Depends on: 
- ModSaveBackups (<https://github.com/bryon82/ModSaveBackups>)

Interacts with these optional mods:
- Player Model [STRONGLY RECOMMENDED] (<https://github.com/DiamondMiner99/sailwind-playermodel>)
  - Extremely valuable for all the animations for your crew - let's them walk and interact with the ship and items.
- CargoController (<https://github.com/JakeInABoat/SailwindCargoController>)
  - Gated behind the Supercargo role.
  - Adds a QoL hotkey.
- ProfitPercent (<https://github.com/alesparise/Profit-Percent-Sailwind-Mod>)
  - Gated behind the Supercargo role.
- Scrambled Seas (<https://github.com/NANDbrew/scrambled-seas>)
  - Navigator can read from the mission boards to try and build up a map.
- Simple Tides (<https://github.com/NANDbrew/SimpleTides>)
  - Will let you take into account low tide when making island charts.
- NANDTweaks (<https://github.com/NANDbrew/NANDTweaks>)
  - For Drunken Sleep interacting with the Steward.
- Breathing Lateens (<https://github.com/FluffyJesus/Breathing-lateens>)
  - Deckhands can set yard pitch and sheet ease, dip the yard, and auto-trim lateens using its sail model.

Early versions strongly inspired by:
- AutoSail (<https://github.com/kerseb/AutoSails>)
- AutoPilot (<https://github.com/kerseb/AutoPilot>)
- SailInfo (<https://github.com/alesparise/SailInfo-Sailwind-Mod>)

AI tools were used in the development of this mod.

## Current Features

TLDR: 
- Crew for hire wait around the Port Trader (the guy with missions / cargo to buy & sell). Walk up to one, look at them to hear what they're good at, and press H to hire them. 
- Press B to bring up the Crew windows. Experiment with each window & crew type, or read below for more details.
- Hold right-click to bring up a shortcut wheel; it behaves differently if you look at a sail, or nothing in particular. Items will appear if they are relevant (e.g. only showing mooring if you are near a port). Crew reports are on a wheel of their own: hold the cursor on "Reports" until it fills.
- Sail orders are shown as small pictures of the sail. If you prefer words, turn off `UI.SailPictures` for the windows, `UI.CommandWheelPictures` for the shortcut wheel, or both.
- Single-right click to chat with crew. Some jobs have multiple lines in succession.
- What people call you is up to you: edit `BepInEx/config/SailwindVirtualCrew/PlayerTitles.txt` (written the first time you start the game with the mod, and read when the game starts). Your crew use its formal and informal titles, everyone else only the formal ones. With no titles left in it you're "Captain".

### Crew Management

- Crew can be hired/fired at ports.
  - Small ports have 1 crew.
  - Hub ports have 5 crew. (Regional capitols, some larger "outside the archipelago" maps)
  - Crew for hire stand around the Port Trader while you're nearby. Look at one to see their name, role and how good they claim to be, and they'll tell you about themselves; press H (`CrewHotkeys.HireRecruit`) to hire them on the spot.
  - Crew fired at a port (with you or your boat near its trader) walk off the boat to the trader and wait there to be hired again.
- Look at a crewman to see the keys they answer to: J (`CrewHotkeys.Crew - Primary`), K (`Crew - Secondary`) and L (`Crew - Tertiary`) open what each role offers. With empty hands you can also roll the mouse wheel to highlight one and left-click to choose it.
- Crew have statistics, but they often try to "sell themselves", so their true stats may be a little different than advertised.
  - You'll need to evaluate them yourself to see if they live up to their bluster.
- Stats range from 1 to 5 and use the classic:
  - Strength
  - Dexterity
  - Constitution
  - Intelligence
  - Wisdom
  - Charisma
- Crew members can be renamed and have a random NPC model (if you have Player Model installed, you can edit the model)
- Crew get tired and will need beds to sleep in. (on average 1 bed per 3 crew, but you may need slightly more if you work them hard, or setup shifts later)
- Crew require 10 Al'Ankh coins per day (or the equivalent in other currencies), though if you have none they don't care - they believe you'll turn this around, captain!
- Each crewmember takes a share of your profits. Each deckhand, for example, will take 1% of your profit.
  - So if you buy a barrel of spices for 100 coins, and sell it for 300 coins, a deckhand will take 2 coins (1% of 200 profit).
  - They always take at least one coin.
- Press P to call "All Hands on Deck" in an emergency. For 5 real-time minutes:
  - Every crewmember wakes, is fully rested, and has at least 5 in every stat.
  - Every crewmember will take deckhand jobs (winches, bailing, etc.) regardless of role.
  - Crew move twice as fast.
  - Crew won't go to bed on their own (you can still send someone to sleep manually).
  - Afterwards the adrenaline wears off: all crew drop to 0 energy and have an "Adrenaline Crash". They stay exhausted until they are fully rested, and a new Panic won't boost them until then.

### Crew Types

#### Deckhand

- They take on the jobs, move to their workstation (based on Dexterity), and operate them (based on Strength).
- Can operate sail winches (halyards/sheets).
- Can be commanded to bail out water or swab the decks (clean the ship).
- Can raise and lower anchors.
- Can throw mooring lines.
- Can shove the ship off a dock: with the lines cast off and a bollard close alongside, "Shove Off Port" or "Shove Off Starboard" on the shortcut wheel pushes her away from that side, so she has room to set sail.
- Can take the ship out of harbour: moored at an island you have a sounding of, "Put to Sea" on the shortcut wheel has the crew set sail, cast off, shove her off (swinging her bow out if that helps) and sail her out to open water. Then the pilot makes for your destination, or holds the heading until you give a course.
  - "Set Destination" while moored does this too: the crew take her out to open water first, then the First Officer gives the pilot the course.
  - You need a First Officer, a Pilot and a Deckhand aboard. If there is no way out in this wind, they say why and stay tied up.
  - Take the wheel at any time to have her back, or choose "Belay Departure" on the shortcut wheel.
- You can issue commands like "lower all sails" or "trim the jibs".
  - "Favorite Actions" window lets you assign hotkeys for combinations of sail groups & commands so you can shortcut your favorites (e.g. squares->deploy, jibs-> port 1/2, etc).
- Can save you if you fall overboard.
- If you have a big ship, you may want to get more than one deckhand, or you'll be waiting a long time for them to finish all the jobs!

#### Pilot

- Can operate the helm.
- You click on a virtual compass and they attempt to hold that heading.
  - You can also use the right-click-hold wheel when looking in a direction and choose "Take My Heading". If that means turning through the wind, "Tack" and "Wear" appear above it to choose which way round; "Take My Heading" itself follows the First Officer's Changing Tack policy.
- Pilots with more Intelligence do a better job of getting your requested heading correct.
- Their PID controls can be tuned by the player.
  - If that doesn't mean anything to you, then don't worry about it. The defaults are fine.
- They can also respond to simple commands like: "Starboard 15 degrees" in the Pilot window.
- Exhausted pilots will stay on the helm, as they know their job is mission critical. Though they may doze off... perhaps talking to them will keep them awake?
- You can tell a pilot to always stay a few points off the wind via their immersive Policy dialog, if the wind shifts while you're not watching.
- Has a report you can access via the right-click-hold wheel where they update you on the ship.

#### Navigator

- Can operate navigation tools.
  - Can scan for tools you have on the ship or in your inventory.
- Navigators with better Intelligence take more precise measurements.
  - Special case: Intelligence 1 navigators have basically no idea where they are. Turns out you need to know how these tools work to get anything meaningful!
- Can only operate most tools once per day, representing their "best effort" with it.
- Keep a record of the last 3 measurements in their window
- Measurements taken within 1 hour of local noon will be added to a map (if you take both latitude and longitude measurements)

- Can create sea charts, filled out as you land at more locations (and ideally take measurements while moored/anchored).
- Integrates with Scrambled Seas to read information from missions and build a guess of where ports may be.
- Can collaborate with a lookout under certain conditions to get some more hints as to where islands are in relation to each other.
- Can create depth charts of islands, showing hazards. Integrates with Simple Tides if you have it.
- Charts can be named when they are made.
- Look at a navigator and press J (`CrewHotkeys.Crew - Primary`) for Charts: a navigation chart, a depth chart of one island, or a scroll case. Press K (`Crew - Secondary`) for My Records: land you've set foot on that still needs a name comes first, then the Island Log.
- Can give you a scroll case (ask in Charts): it holds 8 of their charts, sorted by how close they are to where the navigator thinks you are. Click it with a chart in hand to put the chart in. Nail it down, and clicking it takes out the closest chart. Look at it and press U to rename it.
- Look at a navigator and press L (`Crew - Tertiary`) for their policies. Allowed Instruments sets which of the instruments you have they'll use when the First Officer asks for a reading. They'll still use any of them when you order it yourself in the Navigator window.

Tools:
- Quadrant: Can only be used between 20:00-04:00 local time. Gets latitude.
- Sun Compass: Can only be used between 11:00-13:00 local time. Gets latitude.
- Chronometer: Can only be used between 11:00-13:00 local time. Gets longitude.
- Chronocompass: Can be used between 08:00-16:00 local time. Gets longitude and latitude. Can be used more times per day.
- Chip Log: Can be used anytime to get speed. Used for dead reckoning.

- Has a report you can access via the right-click-hold wheel where they update you on recent fixes, and the tide if you have Simple Tides.

#### Lookout

- Keeps an eye out for landmasses, and if they see one, reports the rough heading to them.
  - Uses Wisdom to determine how small a landmass they can see
  - Once they have a landmass in sight, they "build confidence" that it is in fact land. This speed is affected by dexterity (representing their ability to hold themselves & their tools precisely)
  - Once confidence is high enough, they announce the landmass and report heading. They also ring a bell that will wake a sleeping player.
  - Can scan for and use spyglasses on board or in player inventory
- Via the Lookout menu, you can set a "lookout position" that lookouts on duty will go to - a good choice would be someplace high, like a crow's nest.
- Will also issue a four bells alarm if they think the vessel is going to crash in under a minute.
- Also spots other ships, by the same rule as land: Wisdom, daylight and a spyglass all count. They call out each new ship under way.
  - With Economy Overhaul, they also tell whose colors a trading ship flies (Al'Ankh, Emerald, Aestrin, Fire Fish, Happy Bay or Chronos).
  - "Ring the bell for ships" in the Lookout window (off by default) has them ring the bell for a new ship as they do for land, waking you if you're asleep. At most one ship bell per game hour, and none while moored. You can also set this by looking at a Lookout and pressing L.
- Has a report you can access via the right-click-hold wheel, or by looking at them, where they update you on nearby landmasses and then other ships: what she is, where she lies, and which way she seems to be heading.

#### Quartermaster

- Manages ship supplies and health.	
- Will automatically fill up some water barrels for you at port when you visit the trader, based on Charisma.
  - Basically, this represents how much water can they grab from the well/spring before the citizens start giving them the side-eye.
- Lets you schedule lantern lighting/dousing, and refills lanterns once they go empty.
- Will perform oakum repairs when the ship is damaged.
- If you have Terra Incognita installed, can be issued a Scavenge command via right-click-hold menu while looking at the island to get some supplies.
- Can be configured to resupply ship consumables from ports - water, alcohol, food, candles/oil, firewood, oakum, fishooks.

#### Supercargo

- Pays attention to the market and prices.
  - (Having one activates/enables the ProfitPercent mod, if you have it installed.)
- Helps move cargo around the boat.
  - (Having one activates/enables the CargoController mod, if you have it installed.)
  - Additionally, the hotkey Z will grab the next "Port" cargo and place it directly in your hands if you are on the ship (or the mirror, the next "Ship" cargo if you are on land)
- Grants access to the "Sell" command for cargo on the boat if you are moored near a Port trader (X by default); deckhands will unload and sell cargo for you. 
  - You can mark some crates as "Keep" so they won't be sold.
- Grants access to the "Load" command for cargo in port - deckhands will load cargo for you.
  - For this to work, you need to have painted parts of your ship as "cargo areas" to designate where cargo should be loaded; this is accessed via the Supercargo window.
  - You can configure front-to-back or back-to-front loading.
  - Cargo open to the sky (a top deck) is laid down in layers, lowest first, so the deck stays flat and walkable; under a deck, the hold is packed tight from the starting end.
  - "Layer cargo in closed holds" (Supercargo window, off by default) layers holds too, as long as you could still crouch over the cargo (about 1.35 m of headroom left), then packs the rest tight.
- Keeps count of your trade cargo: keep looking at them, or use Reports on the shortcut wheel, to hear how many of each good are aboard, what you paid and what they weigh. Mission cargo, opened goods and anything nailed down are left out.
- Can sell part of the cargo: while moored or anchored at a port, look at them, press J and choose "Sell", then one type of cargo or all of them, and 25%, 50%, 75% or all of it.
  - A share of all types is that share of each type. Cargo marked "Keep" is left out.
  - What is easiest to get out goes first: the top deck, then the tops of the stacks, then from the end of the ship that was loaded last (the stern, unless you changed the loading direction).
- Can suggest trades: look at them, press J and choose "Plan", or use "Trading Opportunities" in the Supercargo window.
  - They copy a port's prices, and its news of other ports, while you are moored and they are awake.
  - Tell them where to sell, where to buy, how much weight you can take and how much of the free cargo area they may use; they propose what to buy and where to sell it, within the coin you carry. With Scrambled Seas, island groups stand in for regions.
  - "Note that down" keeps the plan in the Supercargo window, with what is still to buy; goods come off the list as they are bought.
  - Moored where the plan has goods to buy, they can buy them and have them loaded: press J on them and choose "Plan", or use "Buy by the Plan" in their window. They skip crates that have become too dear, that you can't pay for, or that won't fit. With Economy Overhaul, the goods are set out on the dock in its tidy blocks.
  - Their "Buying by the Plan" policy (press K, off by default) has them do it without asking, shortly after you moor.
- With Economy Overhaul, crates go into the slots of pallets nailed down in the cargo area first.
- Can hire dockhands ("Hire dockhands" in the Supercargo window, off by default): once every deckhand is busy, townsfolk carrying crates nearby put them down and load or unload your cargo instead.
  - You pay per item delivered, in the port's coin: what the port's cargo service would charge for it at 3 charisma, 50% / 25% more at 1 / 2, 25% / 50% / 75% less at 4 / 5 / 6, and a single coin at 7.
  - You still need at least one deckhand, and the port's citizens switched on.

#### Steward
- Keeps the captain healthy and can pass the time in philosophical discussion.
  - Will keep the captain quenched with water, and fed with food, selecting the best food for the captain's long-term health. Rotten food is never served.
  - Throws rotten food overboard once a day, at 08:00 local time (on by default). Shops still buy rotten food, so switch it off in the Steward window if you'd rather sell it.
  - Can cook soups or prepare stimulating drinks (e.g. coffee) if you have the right supplies.
  - Discussing philosophy keeps you distracted, accelerating time until WASD is pressed. 
  - Uses food and firewood from bundles (Dizzy Bundle Up) a piece at a time, and food hung on hooks or clothes lines (Dizzy Clothesline).
  - Optional "Tuck In": once your energy falls below 5%, the steward carries you to a free bed on the ship and puts you to bed. Pressing WASD or Space cancels it, and the steward leaves you be for 10 in-game minutes.
  - Optional "Rouse": at the local time you set, the steward comes to your bed, wakes you and gets you on your feet. If the steward tucked you in, they then walk you back to where they picked you up (WASD or Space to go your own way). Needs a steward who is awake; a busy one comes as soon as they're free.
  - Optional "Cold Pillow": in a bed aboard, you sleep until you reach 100% energy instead of waking every few hours, and you sleep through bumps from driftwood and other floating items. Crew alarms, "Rouse", collisions with ships, land, or port structures, flooding, and hunger or thirst still wake you. Needs a steward in your crew, awake or not.

#### First Officer

- Meant to take some of your own command burden. In a way, they automate the mod itself.
- Can only have 2 at most.
- Can set up a Day and Night shift for your crew.
  - Crew off-shift try to sleep if they are at least 80% tired, so they are fresh for their main shift.
  - If you have Lookouts/Pilots in both shifts, they will seamlessly transition and pass information to their successor.
- They instruct the Navigator (if available/awake) to take their measurements at the proper times.
- Can be configured to periodically call for the sails to be trimmed.
- Can set "Standing Orders" for each main point of sail
  - "As Now" saves how the selected group's sails are set at the moment, each sail its own: halyard, sheets and, with Breathing Lateens, yard pitch, sheet ease and which side of the mast the yard is on.
  - A reefed sail is left alone unless its standing order also sets the sail. When a sail starts to deploy, it is given the orders for the current heading.
  - Special triggers fire once when the boat heels past 20°, 30° or 40°, or takes on more than 30% water (e.g. reef sails to reduce heeling).
  - "Wake Captain" has a checkbox for each heel trigger: past that heel, the ship's bell rings and wakes you if you're asleep. It needs a First Officer on duty with "Enforce Standing Orders" on, and is saved per vessel.
  - When the crew finish docking the ship, the First Officer turns "Enforce Standing Orders" off so no sail is set at the quay, and turns it back on once every mooring line is cast off. If you change it yourself meanwhile, your choice stands.
- With a First Officer, Pilot, and Navigator aboard, the First Officer can "Set Destination" to one of the Navigator's plotted islands. The Pilot steers for it, re-checking every 5 seconds, and bears away to a close-hauled course when the island lies dead upwind. The Pilot also keeps clear of land already on the Navigator's chart, going round any island in the way. That is only as good as the chart and the Navigator's position, and uncharted land isn't avoided.
- With a First Officer, Pilot, and a Lookout on watch, "Set Destination" also offers "Let's aim for what the lookout is tracking", with no Navigator or chart needed. The target stays the same whatever the Lookout sees next, and the First Officer calls out (waking you if you're asleep) within 300 m of its shore.
- Their Charisma acts as a buff (or detriment) to the statistics of other crew members.
- Their Wisdom lets them analyze the crew and reduce their bluster, although this process require them to share a shift with that crew for quite some time. More discerning First Officers can detect more bluster.

---

## Planned Features

### Crew (General)

- Crew should require food/water, consumed daily. (Note this will likely be the final feature this mod adds, as it touches a lot of game balance)

### Crew Roles

#### Deckhands

- Should only clean if you have brooms

#### Pilot

- Should only show Apparent Wind Angle if you have a wind compass

#### Lookout

Nothing planned at this time.

#### Chef

- New role.
- Reduces how much food the crew eats by preparing correctly-sized meals.
- Will be introduced with the overall crew food system.

#### Quartermaster

- Immersive shopping/resupply.

### UI / UX

- Move even more features to immersive conversations / context wheels.

---

## Known Issues

- If your ship sinks, the code really bugs out. Don't sink your ship!
- Mooring range is too large.
- The Jong generally is a big buggy, but getting less so with every release.
- Documentation on how to mechanically use the features is bare

---

## Suspected Issues

- Very little testing has been done around adding/removing sails from the ship.

---

## How To Use This Mod

Press `B` to bring up the windows, and press `Tab` to free the mouse so you can interact with them.

### Sail Management

- Sails default to the name of the mast and the name of the sail.
  - This is difficult to read, so you can rename sails to make quick access easier.
- Sails can be placed into groups so you can command several of them at once.

### Piloting

- Click on the heading you want on the compass diagram.
- Press `Start Piloting`.
- If you interact with the helm, this should disengage the pilot.
- You can also stop piloting via the window.

### Navigation

- Checkbox any tools you have access to.
- Press the tool button to get a reading.

### Testing Mode

- In the Developer page:
  - Press `Access Developer powers`
- This should have a button to add 3 randomized deckhands, 1 navigator, and 1 pilot to your ship.
- Also enables various extra information on many panels.

## For Mod Authors

Other mods can give the crew work, roles, things to look out for, and a say in the ship's stores and trade. See the [Crew API guide](PublicDocs/CrewApiGuide.md).

## Credits

- Crew voices use the letter samples from ["Animalese Voices" by Pinguis](https://pinguisxii.itch.io/animalese-voices), licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). The files ship unchanged (renamed) in `Sounds/Animalese` in the release (`audio/Animalese` in this repo); see `LICENSE.txt` there.
- The four bells alarm is ["Four Bells,Ship Time.wav" by Benboncan](https://freesound.org/s/77694/), licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
- The lookout's bell is ["Nautical SFX Short with Fade Out" by OctillionVG](https://freesound.org/s/727234/), released under [CC0](https://creativecommons.org/publicdomain/zero/1.0/).
- The crew appearance editor and its preview studio are adapted from [Sailwind Player Model](https://github.com/DiamondMiner99/sailwind-playermodel) (MIT, © 2026 Sailwind Player Model Contributors); its notice is in [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).

## License

SailwindVirtualCrew is released under the [MIT License](LICENSE). Third-party sounds and code keep their own licenses, listed above.
