# Charts

[Back to the README](../../README.md) · [Navigator](../Roles/Navigator.md)

Your [Navigator](../Roles/Navigator.md) draws real charts you can hold, hang up and keep in a scroll case. A chart shows what the
crew *know*, errors and all: a careless navigator's islands sit in the wrong place, and a reckoned track drifts with every mile.

## Ordering a chart

You need a **charting kit** aboard. Look at the Navigator, press **J** for **Charts**, and choose:

- **A navigation chart**
- **A depth chart of one island**
- **A scroll case to keep my charts in**

### Navigation charts

The Navigator asks a few questions:

- **Paper size:** half, three-quarter, typical, larger or huge.
- **Islands:** whether to put them on, and as coastlines or just a mark each.
- **Names:** all ports, major ports, all land, or none.
- **Your track** and how far back (since the last port, or all of it), and your **dead reckoning**.
- **Keep it current** as you go.
- **Gridlines:** every degree, every quarter degree, or none.
- **Pencil in** islands known only from the [mission boards](#scrambled-seas), the [charts you bought](#charts-you-bought) and the [Lookout's](../Roles/Lookout.md) bearings.

Then you **frame** it: a preview shows the chart, which you drag to move and scroll to zoom. Finally you can **name** it.

Hang a chart up that's set to keep current, and the Navigator updates it. Look at a chart set out aboard and press **J** to ask
for a redraw. Holding one of their charts, J on the Navigator gives it back.

### Depth charts

A chart of one island showing where your ship would run aground.

- Choose the island's waters, then the island. You must be moored or anchored there the first time, while they take soundings.
- Choose how much wind to allow for in the wave troughs (light to storm) and, with [Simple Tides](../Integrations.md), the tide.
- The draft is your ship's with the cargo aboard when you ask. Load much deeper and get a new chart.

A sounding of an island is also what lets the crew [put to sea](Harbour.md#putting-to-sea) and [dock](Harbour.md#docking) there.

### Docking charts

A sketch by the First Officer of the way they mean to take in or out of harbour: the shore, the route, the wind and which way is
north.

- Look at the First Officer, press **K** and choose **Draw me a docking chart**, then a size. It's blank until they have a route.
- Set it out aboard. Whenever they order a [docking](Harbour.md#docking) or a [departure](Harbour.md#putting-to-sea), or change the
  way, they walk over and draw it.
- The last sketch stays on it until the next. Holding it, **J** on the First Officer gives it back.

## Scroll cases

A scroll case holds eight of the Navigator's charts, sorted by how close each is to where the Navigator thinks you are.

- Click it with a chart in hand to put the chart in. Only a navigator's charts fit.
- **Nailed down:** clicking it takes out the chart nearest to you.
- **Loose:** right-click opens it, left-click picks it up.
- Look at it and press **J** to rename it.

## Where the positions come from

- **Fixes:** every fix taken at sea goes onto the chart, with its name (`D125-Day-1`). [Sights within three
  hours](../Roles/Navigator.md#sights-add-up) make one fix, and it's inked again if another joins it.
- **A latitude or longitude alone** is a short line. A quadrant's crosses the track where the dead reckoning started again, which
  is why the track jumps there. If the navigator has no idea of the other coordinate, it's marked at the edge of the sheet.
- **Islands:** a fix taken moored or anchored at an island charts that island. The more sights, the surer its place. Use the
  **Island Log** (K on the Navigator) to see an island's sights and strike out ones you don't trust.
- **Dead reckoning:** chip log speed and compass heading give an estimated position between fixes, for up to 30 days. Without a
  compass aboard the track is lost.
- **Naming land:** land with no port has no name until you set foot on it. Then the Navigator asks you to name it (with
  [Terra Incognita](../Integrations.md)) or recognises it.
- **The Lookout:** in port, with a compass aboard, the Lookout's bearings to other islands go into the Navigator's records.

## Charts you bought

The game's own charts help the Navigator, once they're aboard or you carry them:

- **The world map** gives the exact positions of the islands it names: Fort Aestrin, Mount Malefic, Happy Bay, New Port,
  Dragon Cliffs, Gold Rock City and Oasis. Have it once, and the crew remember it even if you sell it. Every chart shows these
  islands in their exact place, whatever sights the Navigator has taken there.
- **The Al'Ankh, Emerald Archipelago and Aestrin maps** place the other islands they show to within 0.1°, if you have had the world
  map too. These count only while you have them, and the Navigator pencils their islands in.

The First Officer can [take you there](../Roles/FirstOfficer.md#destinations).
Other maps, such as Fire Fish Lagoon's, don't count. With Scrambled Seas on, none do: the islands have moved.

## Scrambled Seas

With [Scrambled Seas](../Integrations.md) the map is different every game. The Navigator reads the mission boards at ports and
pencils in where the ports they mention probably lie.

| Setting | Default | Does |
|---|---|---|
| `ScrambledSeas.Integration` | on | Read the boards at all. |
| `ScrambledSeas.BoardRefreshDays` | 3 | How often a port's board is read again. |
| `ScrambledSeas.CaptainNotes` | on | Missions you read yourself are noted too. |

## The old Navigator Map window

The window-based map is hidden by default. Turn on `NavigatorMaps.ShowNavigatorMapWindow` ([Settings](../Settings.md)) to bring it
back, with its Ship Log.
