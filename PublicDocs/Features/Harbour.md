# Harbour work

[Back to the README](../../README.md) · [Deckhand](../Roles/Deckhand.md) · [First Officer](../Roles/FirstOfficer.md)

Getting in, tying up, and getting out again. Most of this is on the [command wheel](../Controls.md#looking-at-nothing-in-particular):
hold right-click while looking at nothing in particular. Orders only show when they can be carried out.

## Mooring

**Moor Port** / **Moor Stbd** has a deckhand throw lines from that side to the bollards in reach. **Unmoor** casts them off. The
same orders are in the Deck Orders window.

## Anchoring

**Drop Anchor** and **Raise Anchor**, on the wheel or in Deck Orders. Offered when no mooring line is out.

## Heave in

Moored, **Heave In** has the deckhands haul her in alongside the dock, then keep tending the lines against tide and swell. They
leave a gap of 0.6 m (`Crew.HeaveInGap` in [Settings](../Settings.md#crew)).

## Shoving off

With the lines cast off and a bollard close alongside, **Shove Off Port** or **Shove Off Starboard** pushes her away from that side,
so there's room to set sail.

## Putting to sea

Moored at an island you have a [sounding](Charts.md#depth-charts) of, **Put to Sea** has the crew take her out:

1. Raise the anchor and set the sails that help her out. Sails you have already set stay set, and the rest go up only if she can't
   get out without them.
2. Cast off, shove her off (swinging the bow out if that helps), and sail her out to open water.
3. Then the Pilot makes for your destination, or holds the heading until you give one.

- You need a **First Officer**, a **Pilot** and a **Deckhand** aboard.
- [Setting a destination](../Roles/FirstOfficer.md#destinations) while moored does the same, then gives the Pilot the course.
- If there's no way out in this wind, they tell you why and stay tied up.
- Take the wheel at any time to have her back, or choose **Belay Departure** on the wheel.
- Your First Officer's Changing Tack policy and your Pilot's Wind Response limit the routes they'll take: if you've said she can't
  tack, they won't.

To see the way they've picked, out or in, set out a [docking chart](Charts.md#docking-charts).

## Docking

*New, and still being improved. Reports of where it goes wrong are very welcome ([Troubleshooting](../Troubleshooting.md)).*

When you [set a destination](../Roles/FirstOfficer.md#destinations) at an island you have a sounding of, the First Officer asks
when to hand command back:

- **When we are near our destination.** You bring her in.
- **After docking near the Trader.** The crew pick a berth near the trader, sail her in, and tie her up.
- **After docking at the Shipyard.** The same, into the shipyard's water, where there's a shipyard.

They plan for the ship's sails, the wind, the other boats and, with [Simple Tides](../Integrations.md), the tide, and plan again if
the wind shifts. If they can't find a way in, the First Officer (or the Pilot) calls loudly for you to bring her in, waking you if
you're asleep. While she's tied up, standing orders wait until you cast off.

## Kedging

For getting off a shoal, moving in a calm, or turning a ship that's still moored.

1. Look at the water where you want to go, with the ship still and the anchor stowed, and choose **Kedge Here**. The wheel shows how
   far out the anchor will go. Look too close or too far, and it goes to the nearest spot that works in that direction.
2. A deckhand takes the anchor, swims it out and lets it go.
3. Once it's set, the crew haul her toward it on the anchor winch, with a second deckhand if there is one.

- Mooring lines can stay tied: holding one end fast while the kedge pulls the other turns her.
- When she won't come any closer, they say so and keep the strain on. You can push, shift cargo or change the lines.
- **Stop Kedging** ends it. The Pilot lets go of the helm while kedging and doesn't take up the old course afterwards.

## Rowing

B, then **SK** (Skulling). The deckhands take oars at stations along the sides. You need oars aboard. A rower who becomes exhausted leaves the oars, and the rest carry on.

| Button | Does |
|---|---|
| **Ahead**, **Aback** | Row forward or backward. |
| **Port**, **Stbd** | Push her sideways. |
| **Turn Port**, **Turn Stbd** | Turn her on the spot. |
| **Stop** | Hold at the oars. |
| **Dismiss rowers** | Send them back to their work. |

## Shore leave

Moored, or anchored near a landing, the crew can go ashore. See [Crew](../Crew.md#shore-leave).
