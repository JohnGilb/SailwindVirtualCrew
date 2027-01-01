# Pilot

[Back to the README](../../README.md) · [All controls](../Controls.md)

Takes the helm and holds the course you give: a compass heading, an angle to the wind, or a destination set by the
[First Officer](FirstOfficer.md#destinations).

**What makes them good:** Intelligence. A sharp pilot holds the course closely; a poor one wanders.

## Getting them to steer

The quickest way: look where you want to go, hold right-click, and choose **Take My Heading**. If the turn crosses the wind,
**Tack** and **Wear** appear above it so you can choose which way round. Take My Heading on its own follows the First Officer's
Changing Tack policy.

Or use the **Piloting window** (B, then **PL**):

1. **Assign freshest Pilot** sends your most rested pilot to the helm.
2. Click the heading you want on the compass.

Take the wheel yourself at any time and the pilot lets go. A few seconds after you let go they take it again and hold the
heading she is on, unless you've told them not to (**Captain Response**, below). A pilot with their hands at their sides isn't
steering.

## The Piloting window

| Control | Does |
|---|---|
| Compass | Click a heading to steer it. |
| **Port / Stbd Close, Beam, Broad, Run** | Hold that angle to the wind instead of a compass heading, so she follows a wind shift. |
| **Closer 10 / 2**, **Farther 2 / 10** | Come closer to the wind, or bear away, by that many degrees. |
| **Port / Starboard 5, 15, 45, 90** | Turn by that many degrees. |
| **Clear** | Drop the present order. |
| **Engage / Disengage Autopilot** | Let the pilot steer, or not. |
| **Wind response** | The wind policy below. |
| HDG, AWA, Mode | Present heading, apparent wind angle, and whether she holds a heading, a wind angle or a destination. |

## Policies (look at them, K)

**Wind Response:** how close to the wind to sail her, 1 to 8 points. Your First Officer goes by it too, for destinations, docking,
putting to sea and your other ships. If the wind shifts onto a heading you ordered, she bears away rather than going into irons.

You can still order her closer than that. The pilot does it at once, tacking if need be, and warns you. After two hours they fall
off to your usual limit.

Or have them ignore the wind and hold your headings whatever it does. Then 3 points is used wherever the crew pick the course.

**Captain Response:** what the pilot does after you let go of the wheel.

- **Take the wheel and follow the ship's current heading** (the default). This replaces the order they had, a destination
  included, so give it again if you still want it. An order you give while you have the wheel is followed instead. They leave
  the wheel alone while she's moored or at anchor.

  Let go with **left click** to hand it over. Let go with **right click**, which locks the wheel, and the pilot leaves it
  locked, so you can hold a turn. To give it back after the turn, take the wheel again and let go with left click, or give the
  pilot an order.
- **Stay off the helm until I tell you to resume.** Use **Engage Autopilot** in the Piloting window: they go back to the order
  they had.

## Tuning

**(Advanced) Edit PID Values** in the Piloting window shows P, I and D sliders for the steering controller. If that means nothing to
you, leave them: the defaults are fine. Their range is set in [Settings](../Settings.md#pilot-tuning).

## Reports and staying awake

- Look at the pilot at the helm, or use **Reports** on the command wheel, to hear the heading, point of sail, wind and destination.
- If you're asleep or waiting and the pilot can't carry on, they wake you: when a docking or departure fails, when she hangs in
  irons, when nobody is left to steer, and when they reach the destination and leave the approach to you.
- A tired pilot stays at the helm, knowing the job matters. They may doze off. Right-click to wake them, or set up
  [shifts](FirstOfficer.md#shifts) so a fresh pilot takes over.
