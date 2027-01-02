# First Officer

[Back to the README](../../README.md) · [All controls](../Controls.md)

Takes some of the command off your hands. In a way, the First Officer runs the mod for you: watches, sail trim, standing orders
and getting to a destination. A ship can have two at most.

**What makes them good:**
- **Charisma** lifts the rest of the crew (or drags them down).
- **Wisdom** lets them see through other crewmen's bluster, given time on the same shift. A sharper officer sees through more.

## Shifts

With a First Officer aboard you can put each crewman on the **Day Shift**, the **Night Shift** or **Ad-Hoc**, in the Crew Roster.

- Off-shift crew sleep if they're at least 80% tired, so they're fresh for their shift.
- With pilots and lookouts on both shifts, they hand over without a break and pass on what they know.
- The First Officer also has the [Navigator](Navigator.md) take sights at the right times.

## Destinations

Look at them and press **J**, or use **Set Destination** in their window.

- **An island:** with a Pilot and a Navigator aboard, choose a region and then one of the islands on the Navigator's chart.
  - Islands the [world map](../Features/Charts.md#charts-you-bought) names are on the list too, and so are those the Navigator has
    worked out to a single area. For those marked **estimated**, she makes for the middle of the area.
  - The Pilot steers for it, checking every few seconds, and bears away to close-hauled when it lies dead upwind.
  - She keeps clear of land on the Navigator's chart, going round islands in the way. That's only as good as the chart and the
    Navigator's position: land that isn't on the chart isn't avoided.
- **What the lookout is tracking:** with a Pilot and a Lookout on watch, "Let's aim for what the lookout is tracking". No Navigator
  or chart needed. The target stays the same whatever the Lookout sees next, and the First Officer calls out (waking you) within
  300 m of its shore.
- **Who brings her in:** where soundings show somewhere to dock, they ask when to hand command back to you:
  - "When we are near our destination."
  - "After docking near the Trader."
  - "After docking at the Shipyard." (where there is one)

  See [Harbour](../Features/Harbour.md#docking).
- **Setting off from a quay:** set a destination while moored and the crew [put to sea](../Features/Harbour.md#putting-to-sea)
  first.
- **Clearing it:** **Clear** in the destination window.

## Standing orders

The **Standing Orders** window (**SO**, or **Show Standing Orders** in their window) saves how each [sail group](../Features/Sails.md#sail-groups)
should be set for each point of sail. With **Enforce Standing Orders** on, the crew reset the sails whenever the wind comes onto a
new point. Looking at the First Officer, **L** turns it on or off. To do it from anywhere, bind a key to
`CrewHotkeys.ToggleStandingOrders` in the [settings](../Controls.md).

- **Points of sail:** Close, Beam, Broad and Run, on port and starboard. **Mirror All Port commands to Starboard** copies one side to
  the other.
- **Tacks:** each tack has a **Before** and an **After**: how the sails are set just before the bow goes through the wind, and just
  after. Useful for ships that won't come about on the Close orders alone.
- **In Irons:** what to do if she sticks head to wind halfway through a tack. Set sails that catch the wind from ahead (square sails
  braced square, or a jib hauled to the wrong side) and it pushes her astern while the pilot steers her round. She gets one
  try of up to two minutes, and never while docking or putting to sea. Set the same sails again in **After** or Close, or they
  stay backed.
- **Sails in several groups** follow the smaller group where the two disagree, and **All Sails** gives way to every other group. So you
  can set All Sails to Full and the jibs to 1/2. **Sails Then** shows the result.
- **As Now** saves how the group's sails are set at this moment, each sail its own where they differ (halyard, sheets and, with Breathing Lateens, yard
  pitch, sheet ease and which side of the mast the yard is on).
- A reefed sail is left alone unless its order sets the sail. A sail that starts to deploy gets the orders for the present heading.
- **Special triggers** fire once when she heels past 20°, 30° or 40°, or takes on more than 30% water. Reefing to cut the heel is
  the usual use.
  - **Wake Captain** on a heel trigger rings the ship's bell and wakes you past that heel. It needs a First Officer on duty with
    Enforce Standing Orders on, and is saved per ship.
- While she is moored or anchored, standing orders wait, special triggers included, so no sail is set at the quay. Enforce Standing
  Orders stays ticked, and they carry on once she is free.
- Other mods can add triggers, and things to start with them.

## Automatic trim

**Enable auto-trim** has the First Officer call for the sails to be trimmed every couple of game hours.

**Max heel** (their window, or the **Automatic Trim** policy) keeps her heel under a limit, from 5° to 30°: they ease sheets and
reef to stay under it. When she can carry more again, they shake out their own reefs, a little at a time. A sail you furled
stays furled. If your cargo makes her list, they carry less sail on the tack she leans with and more on the other.
"No limit" catches all the wind you can. See also `Crew.AutoTrimWatchSeconds` in
[Settings](../Settings.md#crew).

## Policies (K)

| Policy | Choices |
|---|---|
| **Changing Tack** | Tack (turn through the wind) or wear (turn the long way round). Also **Wear instead of tacking**. Take My Heading and docking follow it too. |
| **Automatic Trim** | No limit, or keep heeling under 5° to 30°. |
| **Formation** | When your other ships follow, in line astern or in a wedge. See [Flotilla](../Features/Flotilla.md#following). |
| **Flagship Stance → Followers** | Whether to ease your own speed so the flotilla keeps together. |

**Draw me a docking chart**, in the same list, gets you a [docking chart](../Features/Charts.md#docking-charts).

How close to the wind to sail for a destination is the Pilot's [Wind Response](Pilot.md#policies-look-at-them-k).

## Operations

Other mods can add longer jobs for the First Officer to run. They're listed under **Operations** in their window, with Start and
Stop.

## The First Officer window

B, then **FO**: Enable auto-trim, Max heel, Wear instead of tacking, Enforce Standing Orders, Set Destination,
Show Standing Orders, and Operations.
