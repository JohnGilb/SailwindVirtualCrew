# Navigator

[Back to the README](../../README.md) · [All controls](../Controls.md)

Works the navigation instruments, keeps a record of where you've been, and draws charts. With a Navigator the
[First Officer](FirstOfficer.md#destinations) can send the ship to an island by herself.

**What makes them good:** Intelligence. Better navigators take more precise sights. A navigator with Intelligence 1 has really no
idea how these instruments work, and only one with Intelligence 7 reads them perfectly.

## Instruments

They use the instruments you have aboard or in your pockets. **Search for Tools** in the Navigator window looks for new ones.

| Instrument | When | Gives |
|---|---|---|
| Quadrant | 20:00 to 04:00 local time | Latitude |
| Sun compass | 11:00 to 13:00 | Latitude |
| Chronometer | 11:00 to 13:00 | Longitude |
| Chronocompass | 08:00 to 16:00, several times a day | Latitude and longitude |
| Chip log | Any time | Speed, for dead reckoning |

Most instruments can be used once a day: that's their best effort. Rain and storms can spoil a sight.

A [First Officer](FirstOfficer.md) has them take sights at the right times. Otherwise press the instrument's button in the
Navigator window.

Now and then the navigator talks a reading through as they take it: what they sight on, and why.

### Sights add up

Every sight of your position within three hours of the first makes **one fix**: the readings are averaged, and earlier ones are
moved along by the dead reckoning. It doesn't matter whether you or the First Officer asked for them, so taking a second instrument
to a sight makes it better. A fix is named for when it began, like `D125-Day-1` or `D125-Night-2`; the hours after midnight belong
to the night before. Mooring, anchoring, casting off, or another navigator taking over starts a new one.

## Charts and records

- **Charts (look at them, J):** a navigation chart, a depth chart of one island, or a scroll case to keep charts in. See
  [Charts](../Features/Charts.md).
- **My Records (K):**
  - Land you've set foot on that needs a name comes first. Give it one.
  - **I'd like to make an entry in the log** writes down a position you worked out yourself: a latitude, a longitude or both
    (`31° 15' N`, `31 15` or `31.25`). It counts as a fix like any other: at sea it goes on the track and corrects the dead
    reckoning, moored or anchored at an island it goes to that island's sights.
  - The **Island Log**: pick an island, and the navigator tells you where it lies and reads back its sights. You can strike
    out a sight you think is wrong.
- Fixes taken at sea go onto their charts: a dot for a latitude and longitude, and a short line for one alone, such as the quadrant's
  latitude. Fixes taken moored or anchored at an island chart that island.

## Policies (L)

**Allowed Instruments:** which instruments they may use when the First Officer asks for a sight. They'll still use any of them when
you order it yourself.

## The Navigator window

B, then **NV**: the instrument buttons (each says whether you have that instrument, and greys out outside its hours), how long until
each can be used again, the weather, and the last three fixes.

## Reports

Look at them, or use **Reports** on the command wheel, to hear the course made good, the latest fixes, the destination and, with
[Simple Tides](../Integrations.md), the tide.

## Working with others

- **[Lookout](Lookout.md):** islands the lookout has seen give the navigator hints of where land lies.
- **[Scrambled Seas](../Features/Charts.md#scrambled-seas):** the navigator reads mission boards to guess where ports are.
