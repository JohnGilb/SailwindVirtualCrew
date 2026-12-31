# Controls

[Back to the README](../README.md)

Every key below can be changed in the mod's settings (`BepInEx/config/com.zorkinian.virtualcrew.cfg`, or in-game with a
configuration manager). The setting name is in brackets.

## Keys

| Key | What it does |
|---|---|
| **B** (`CrewHotkeys.ToggleCrewWindow`) | Tap to show or hide the crew windows. Hold it to show them and free the mouse so you can click them. |
| **\\** (`ResetWindowPositions`) | Put every window back in its default place. |
| **J** (`Crew - Primary`) | Looking at a crewman: their main conversation (see below). Looking at the port trader: send a dispatch to another of your ships ([Flotilla](Features/Flotilla.md)). Looking at the one who deals in rumors at a tavern: ask about crew ([Crew](Crew.md#looking-for-someone-in-particular)). Looking at a chart set out aboard: ask the navigator to redraw it. Looking at a recruit by the port trader: hire them. Looking at cargo aboard, empty-handed: mark it **Keep** (never sold by the crew), or unmark it. Looking at a scroll case, empty-handed: rename it. |
| **K** (`Crew - Secondary`) | Looking at a crewman: their second conversation, usually their policies. Looking at the port trader: commission crew. Looking at a bed aboard: choose who it is reserved for (`ReserveBed`). |
| **L** (`Crew - Tertiary`) | Looking at a navigator: their policies. Looking at a First Officer: standing orders on or off. Looking at an opened crate aboard, empty-handed: choose who it belongs to (`CrateOwner`). The Quartermaster stows supplies in crates that are theirs. |
| **P** (`PanicAllHandsOnDeck`) | All Hands on Deck. See [Crew](Crew.md#all-hands-on-deck). |
| **X** (`SupercargoSellAtPort`) | Looking at cargo aboard, empty-handed: mark it to sell at port, or unmark it. Looking at your cargo on the dock: mark it to load aboard. Needs a Supercargo. See [Cargo](Features/Cargo.md). |
| Not bound (`ToggleStandingOrders`) | Turn Enforce Standing Orders on or off, wherever you are. A First Officer on duty calls out which it now is. |
| **;** (`CargoPaintCycleMode`) | Cycle the cargo-area brush: Paint, Erase, Off. |
| **Z** (`CargoControllerGrabPortCargo`) | With Cargo Controller: grab the next cargo from the port while aboard, or from the ship while ashore, straight into your empty hands. Skips Keep and nailed-down cargo. |
| **Ctrl+F12** (`ReportKey` in Black Box's settings) | Open the problem report window. See [Troubleshooting](Troubleshooting.md). |
| Your own keys | Set in the Favorite Actions window. They work whenever the game has focus. See [Sails](Features/Sails.md#favorite-actions). |

J, K and L are shared slots: what they do depends on what you're looking at, so a bed and a crewman can both use K. If a crewman stands in
front of cargo or a scroll case, their conversation comes first.

## Looking at a crewman

Look at a crewman and the keys they answer to appear beside them. You can also, with empty hands, roll the mouse wheel to
highlight one of those lines and left-click to choose it.

| Role | J | K | L |
|---|---|---|---|
| [Navigator](Roles/Navigator.md) | Charts | My Records (naming land, Island Log) | Policies |
| [Pilot](Roles/Pilot.md) | – | Policies | – |
| [Lookout](Roles/Lookout.md) | – | Policies | – |
| [First Officer](Roles/FirstOfficer.md) | Set a destination | Policies | Standing orders on / off |
| [Quartermaster](Roles/Quartermaster.md) | Resupply (at a port) | Policies | – |
| [Supercargo](Roles/Supercargo.md) | Cargo: Plan, Sell, Load | Policies | – |
| [Steward](Roles/Steward.md) | Refreshments | Policies | – |
| [Deckhand](Roles/Deckhand.md) | – | – | – |

Resting crew show no keys: let them sleep.

- **Keep looking** at a crewman for a couple of seconds and they tell you how things stand: the Pilot the heading and wind, the
  Navigator the course and destination, the Lookout what's in sight, the Supercargo the cargo aboard.
- **Right-click** (a single click) to chat. Right-click again to skip ahead in a long report. A pilot dozing at the helm wakes up.

### In a conversation

| Key | Does |
|---|---|
| Mouse wheel, W/S, Up/Down | Move between answers |
| Enter, Space, left-click | Choose |
| Backspace, right-click | Go back a step |
| Escape | Leave the conversation |

## The command wheel

**Hold right-click** for half a second (`CrewHotkeys.CommandWheel`; turn it off with `UI.CommandWheel`). Release on an order
to give it; release in the centre, or press Escape, to cancel. Orders only show when they make sense and someone aboard can carry
them out.

It doesn't open while you hold an item, point at a button or winch, look at a crewman, are in bed, or are in a menu. With any key
other than right-click it ignores those exceptions.

### Looking at a sail

All of these need a deckhand. The sail's present setting is highlighted. Orders are drawn as small pictures of the sail; turn off
`UI.CommandWheelPictures` for words.

| Sail | Orders |
|---|---|
| Any | Reef or Deploy |
| One sheet (lateen, gaff, ...) | Hard, Eased 1/4, 1/2, 3/4, Let Fly |
| Jib | Trim (a deckhand reads the wind), Full to 1/4 on either side, Let Fly |
| Square | As the jib, plus Ahead |
| Lateen with Breathing Lateens | One-sheet orders, plus Dip Yard, Pitch and Ease |

### Looking at another of your ships

Any of your ships within 2 km except the one you command. Her name shows over the wheel, and the order she has now is marked. An
order she can't carry out is refused, with the reason. See [Flotilla](Features/Flotilla.md#giving-orders).

| Order | Where | Details |
|---|---|---|
| **Follow Me** | Top | She keeps station on you |
| **Load Cargo / Sell Cargo** | Right | Needs a Supercargo and a Deckhand posted to her. While they are at it, the slice stops them |
| **Stop** | Bottom | She takes in sail and anchors or lies to, for up to 30 days |
| **Return Home** | Left | She goes to her home port |

### Looking at nothing in particular

| Order | When | Details |
|---|---|---|
| **Take My Heading** (with **Tack** / **Wear** when the turn crosses the wind) | A Pilot aboard, under way | [Pilot](Roles/Pilot.md) |
| **Moor / Unmoor Port / Stbd** | Lines on that side can be thrown, or are tied | [Harbour](Features/Harbour.md#mooring) |
| **Drop / Raise Anchor** | No mooring line out | [Harbour](Features/Harbour.md#anchoring) |
| **Furl All Sail / Deploy All Sails** | | [Sails](Features/Sails.md) |
| **Heave In** | Moored | [Harbour](Features/Harbour.md#heave-in) |
| **Put to Sea / Belay Departure** | Moored at an island you have a sounding of | [Harbour](Features/Harbour.md#putting-to-sea) |
| **Shove Off Port / Stbd** | Lines cast off, a bollard close alongside | [Harbour](Features/Harbour.md#shoving-off) |
| **Kedge Here / Stop Kedging** | Looking at the water, ship still, anchor stowed | [Harbour](Features/Harbour.md#kedging) |
| **Sell Cargo** (with **All** / **Plan** when a trade plan's goods are for this port) **/ Load Cargo** | Moored at a port with a Supercargo | [Cargo](Features/Cargo.md) |
| **Shore Leave / All Hands Return** | Moored, or anchored near a landing | [Crew](Crew.md#shore-leave) |
| **Scavenge Island** | Terra Incognita, looking at an island | [Quartermaster](Roles/Quartermaster.md) |
| **I'm Going for a Swim** | Looking down at open water | The crew won't try to rescue you for a while. |
| **Reports** (hold until it fills) | | A wheel of the Lookout's, Pilot's, Navigator's and Supercargo's reports. If only one is available it shows directly. |

While the crew are ashore only mooring, the anchor, the swim and All Hands Return are offered.

## Other places that respond to the mouse

- **Scroll case:** click it with a chart in hand to put the chart in. Nailed down, clicking it takes out the chart nearest to where
  the navigator thinks you are. Not nailed, right-click opens it. See [Charts](Features/Charts.md#scroll-cases).
- **Offered food or drink:** when the Steward holds out a mug or plate, click it to take it. See [Steward](Roles/Steward.md).
- **Rescue line:** fallen overboard, click the loop of the line a deckhand throws to hold on, and left-click to let go. See
  [Deckhand](Roles/Deckhand.md#man-overboard).
- **WASD or Space** cancel philosophy, Tuck In and Rouse.
