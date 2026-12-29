# Flotilla: commanding your other ships

[Back to the README](../../README.md) · [First Officer](../Roles/FirstOfficer.md)

Own more than one ship and you can crew them all and give the others orders: follow me, go there, stop, return home.
Each carries out the order with her own crew, sails and [standing orders](../Roles/FirstOfficer.md#standing-orders).

*Flotilla is new. Formations and trading from an anchorage especially are still being tried.*

## Posting crew

Once you own a second ship, each crewman either **sails with you** (on whichever ship you're aboard) or is **posted** to one ship and
serves only there.

- **Hiring:** a recruit asks which ship they'll work on. Each ship shows what she still needs. Ships more than 2 km away, or that
  already have two First Officers, can't be chosen.
- **Ship Management window** (B, then **SM**): a grid of crew and ships. Tick where each crewman serves; **+** and **−** do every
  ship at once, and **All** / **None** a whole ship. **Fill** posts the crew a ship needs from those with you. Moving someone between
  ships needs both ships in sight of each other.

### Crew a ship needs to take orders

| | Small (dhow, cog, kakam) | Medium (sanbuq, brig, junk) | Large (baghlah, jong) |
|---|---|---|---|
| Pilot | 1 | 1 | 2 |
| Navigator | 1 | 1 | 1 |
| Lookout | – | 1 | 2 |
| First Officer | – | 1 | 2 |
| Quartermaster | – | 1 | 1 |
| Deckhand | 1 | 3 | 8 |
| **To answer by day** | **3** | **8** | **16** |
| **To answer at night too** | **5** (2 pilots, 2 deckhands) | **12** (2 pilots, 6 deckhands) | **16** |

Day is 06:00 to 18:00 local time. A ship that can't answer at night refuses new orders then, and says so, but carries on with the
order she has. Modded ships count as whichever stock ship they're closest to in weight.

Her crew stand aboard her while she's within 400 m: the pilot at the helm, the lookout at her station.

## Giving orders

Ships within **2 km** take orders directly. For the common ones, look at her and hold right-click: the
[command wheel](../Controls.md#looking-at-another-of-your-ships) has Follow Me, Stop, Return Home, Load and Sell. For all of them, open the **Flotilla window** (B, then **FL**). For each ship:

| Order | She does | Ends |
|---|---|---|
| **Follow me** | Keeps station on you (below). | A new order, or losing sight of you |
| **Go to...** a port | Sails there and anchors off. | On arrival |
| **Go to...** a chart mark or an island with no port | Sails there, anchors or lies to, and waits. | Time up |
| **Stop** | Takes in sail, and anchors if she can, else lies to. | A new order, or time up |
| **Return home** | Goes to her home port. | On arrival |

- **For N days:** every order but following and going to a port has a time limit, 30 days unless you set another (1 to 90). When it
  runs out she waits for orders if she's in sight, or goes home if not.
- **Home port:** set where you bought her, or where her crew were first posted. Change it in the window while she's in sight. A ship
  left without an order she can carry out goes home.
- Your First Officer's Changing Tack policy and your Pilot's Wind Response apply to every ship.
- A ship that loses sight of you carries on with her last order.

## Following

- Followers keep station astern along the water you've already sailed, at least 100 m apart.
- **Formations:** your First Officer's **Formation** policy, or the window's drop-down: **line astern** or a **wedge**.
- **Keeping together:** by default a slow follower falls behind. The First Officer's **Flagship Stance → Followers** policy can have
  auto-trim ease your own sails so stragglers keep up.
- **Into port with you:** when your crew plan a way in to dock, or you tie up, followers find berths of their own nearby and tie up
  too, and leave with you. With no berth to be had, a follower anchors close by, and can still trade from there. **Come alongside**
  has an anchored follower look again, for a berth that's come free.

## Her cargo

A ship with a [Supercargo](../Roles/Supercargo.md) posted to her has **Load** and **Sell** in the Flotilla window.

- **Load** brings aboard your goods lying within 150 m of her, stowed in her own [cargo area](Cargo.md#painting-the-cargo-area) (it
  can only be painted aboard her).
- **Sell** sells everything aboard her not marked Keep, to the trader within 150 m.
- She needs a deckhand, her lines ashore or anchor down, and you within 800 m.

What she carries weighs on her: heavily laden, she lies lower and sails accordingly. While you're away from her she won't heel past
30°.

You can also ask your own Supercargo for a trade plan and buy it for another ship.

## Dispatches

Ships out of sight can be sent a **dispatch** while you're moored or anchored at a port. Look at the port trader and press **J**, or
use **Send dispatch...** in the Flotilla window.

| Dispatch | She does |
|---|---|
| **Join me here** | Comes to this port and waits at anchor. |
| **Go to...**, **Hold a heading...**, **Stop where you are...**, **Return home** | As the direct orders; holding a heading, she sails it, or the nearest she can if it's too close to the wind, until a new order, land in the way, or time up. |

You choose how long the order lasts, from when she reads it. A dispatch travels at about 8 knots in a straight line, chasing her
wherever she goes, and is delivered even while you sleep. No reply comes back. The newest one sent wins. "Follow me" can't be sent:
tell her when she arrives.

## How remote ships sail

Ships you aren't aboard are sailed by a simpler reckoning, and the simplifications favour them:

- With no sail set they can still creep at 1 knot and turn, to get out of irons or into tight places.
- They never heel past 30° and never take on water.
- Lanterns on them burn without fuel.
- They take no damage while docking or leaving.
- They don't wear out from day to day, and their crew don't tire.
