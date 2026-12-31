# Cargo

[Back to the README](../../README.md) · [Supercargo](../Roles/Supercargo.md)

With a [Supercargo](../Roles/Supercargo.md) aboard, the [deckhands](../Roles/Deckhand.md) carry trade goods between ship and
dock: they load what you've bought, and unload and sell what you choose.

## Where they can sell and load

- **Moored** at a port, near its trader.
- **Anchored** off a port, as long as the anchor lies within about 40 m of a landing and 150 m of the trader. The crew go ashore and
  back for each load. *(New, still being tried.)*

## Painting the cargo area

Before the crew can load, show them where cargo goes. In the **Supercargo window** (B, then **SC**):

1. Press **Paint**, choose a **brush size**, and paint the decks and holds where cargo may go. **Erase** takes paint off, **Stop**
   ends painting. The **;** key cycles Paint, Erase and Off while you work.
2. **Stack height** sets how high cargo may be piled.
3. **Show cargo area** keeps the paint visible. **Clear Area** (click twice) starts again.

The area is saved per ship. Another ship of yours needs her own, painted aboard her.

### The parts of the area

Parts that aren't joined to each other, such as the hold, the deck and a locker aft, are listed under the paint controls in the
order they fill: the lowest first. Click one to pick it (it turns blue with **Show cargo area** on), then:

- **Name** it.
- **Load Earlier** or **Load Later** puts the parts in your own order. They then fill one after the other, and anything you
  paint later comes last. **Load Lowest First** goes back to the usual order.
- Choose what may go there. Everything may, to begin with; a part that turns something away has a * after it.
  - **Heavy cargo:** goods that weigh a lot for their size. You decide where that starts: the **Heavy Cargo** button lists every
    type of goods in your game, mods' included, densest at the top. Click one, and it and everything above it is heavy. It starts at
    sculptures, and holds for all your ships.
  - **Water-sensitive cargo:** what [Economy Overhaul](../Integrations.md)'s water damage spoils. Only shown with that mod, while its
    water damage is on.
  - **Loose items:** anything that isn't trade goods, such as food and tools.

This is for cargo loaded from then on. Cargo no part will take stays on the dock.

## How cargo is stowed

- **Load direction:** fore to aft, or aft to fore (the Supercargo's policies, K).
- **Open decks** are laid in layers, lowest first, so the deck stays flat and you can walk on it.
- **Closed holds** are packed tight from the starting end. With **Layer cargo in closed holds** on (off by default), holds are
  layered too, as long as you could still crouch over the cargo (about 1.35 m of headroom), and the rest is packed tight.
- **Stand first layer on end** (off by default): crates on the floor stand as tall as they fit, and crates on top of other cargo
  lie flat as usual. With [Economy Overhaul](../Integrations.md), cargo is only damaged by water deep enough for its height, so
  tall crates stay sound in more bilge water. Barrels stand on end either way. It applies to cargo loaded from then on.
- With [Economy Overhaul](../Integrations.md), crates go into the slots of pallets nailed down in the cargo area first, and cargo
  waiting to be loaded is set out on the dock in tidy blocks.

## Loading

- Look at your cargo on the dock and press **X** to mark it for loading, or
- **Load Cargo** on the command wheel, or **Load All Dock Cargo** in the Supercargo window, for everything of yours on the dock.

## Selling

- Look at a crate aboard and press **X** to mark it for sale, or
- **Sell Cargo** on the command wheel, or **Sell All Unmarked Cargo** in the Supercargo window, sells everything not marked
  Keep, or
- **Sell the Plan** in the Supercargo window, or **Plan** outside **Sell Cargo** on the wheel, for only the goods a
  [trade plan](../Roles/Supercargo.md#trade-plans) bought to sell at this port, or
- Look at the Supercargo and press **J**, **Sell**, for a share of one type or all types (see [Supercargo](../Roles/Supercargo.md#selling-part-of-the-cargo)).

**Keep:** look at cargo and press **J** to mark it Keep. The crew never sell it. **Show KEEP marks on cargo** stamps it so you can
see which.

**Stop** in the Supercargo window ends a load or sale.

## Dockhands

**Hire dockhands** (Supercargo window, off by default): once every deckhand is busy, townsfolk carrying crates nearby put theirs
down and help load or unload yours.

- You pay per item carried, in the port's coin: what the port's own cargo service would charge, more with a Supercargo of poor
  Charisma, less with a good one, down to a single coin for the very best.
- You still need at least one deckhand, and [townsfolk turned on](../Settings.md#ports).

## Cargo Controller

With [Cargo Controller](../Integrations.md) and an awake Supercargo, **Z** puts the next cargo straight into your empty hands: from
the port while you're aboard, from the ship while you're ashore. Keep and nailed-down cargo are skipped.

## Your other ships

A Supercargo posted to another ship can load and sell for her. See [Flotilla](Flotilla.md#her-cargo).
