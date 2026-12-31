# Supercargo

[Back to the README](../../README.md) · [All controls](../Controls.md)

Your trader. Keeps an eye on prices, plans trades, and has the deckhands load and sell cargo for you. How the cargo is moved and
stowed is on the [Cargo](../Features/Cargo.md) page.

**What makes them good:** Intelligence for working the figures, Charisma at the market.

## What they do

- **Count the cargo:** look at them, or use **Reports** on the command wheel, to hear how many of each trade good are aboard, what
  you paid and what they weigh, then the contract cargo: how many, their weight and the days left on each contract. Opened goods and anything nailed down are left out.
- **Sell and load:** moored at a port, they have the deckhands carry cargo off to sell or bring it aboard. See
  [Cargo](../Features/Cargo.md).
- **Plan trades** (below).
- **The trader at a distance:** **Trade Book** and **Mission List** in their window open the port trader's books without walking
  over.
- With [Profit Percent and Cargo Controller](../Integrations.md), having a Supercargo turns those mods on.

## Selling part of the cargo

Moored or anchored at a port, look at them, press **J** and choose **Sell**. Then pick one type of cargo or **All Types**, and how
much: 25%, 50%, 75% or all of it.

- A share of all types is that share of each type.
- Cargo marked **Keep** is left out.
- The easiest to get at goes first: the top deck, the tops of the stacks, then from the end that was loaded last.

## Trade plans

Look at them, press **J** and choose **Plan**, or use **Trading Opportunities** in their window.

- They copy a port's prices, and its news of other ports, while you're moored and they're awake. The more ports you visit, the more
  they know.
- Tell them where to sell, where to buy, how much more weight she can take and how much of the free cargo area they may use. They
  propose what to buy and where to sell it, within the coin you carry. With [Scrambled Seas](../Integrations.md), island groups
  stand in for regions.
- **Note that down** keeps the plan in their window, with what's still to buy. Goods come off the list as they're bought.
  **Strike Out the Plan** drops it.
- **Buy by the plan:** moored where the plan has goods to buy, press **J** and choose **Plan**, or **Buy by the Plan** in their
  window. They buy and load what's on the list, skipping crates that have become too dear, that you can't pay for, or that won't
  fit.

- **Sell the plan:** goods bought by the plan remember the port it sells at. Moored or anchored there, press **Sell the Plan** in
  their window, or point at **Plan** outside **Sell Cargo** on the command wheel (**All** is the usual Sell Cargo). Only that
  port's goods are sold: cargo for other ports, cargo you bought yourself and anything marked **Keep** stay aboard. Anywhere else
  the button names the port the goods are for. It works after the plan is struck out or replaced, but not for goods bought before
  this was added.

## Policies (look at them, K)

- **Cargo Load Direction:** fore to aft, or aft to fore. See [Cargo](../Features/Cargo.md#how-cargo-is-stowed).
- **Buying by the Plan:** wait for your word (the default), or buy and load without asking shortly after you moor. Also **Buy by
  the plan without asking** in their window.
- **Selling by the Plan:** wait for your word (the default), or sell the plan's goods without asking shortly after you moor at the
  port they were bought for. Also **Sell by the plan without asking** in their window. If they buy without asking too, they sell first.
- **Salary Reserve:** how many days' pay they leave alone when buying by the plan: none (the default), 3, 10, 30 or 100 days. They
  stop at the first crate that would eat into it, and tell you what they left. It counts the pay of your whole crew, on every ship.
  Gold isn't part of it, since the crew aren't paid in gold. Plans they propose still count all the coin you carry.

## The Supercargo window

B, then **SC**:

| Section | Controls |
|---|---|
| Trade | Trade Book, Mission List, Trading Opportunities, Buy by the Plan, Sell the Plan, Strike Out the Plan, Buy by the plan without asking, Sell by the plan without asking |
| Cargo orders | Sell All Unmarked Cargo, Load All Dock Cargo, Stop, Show KEEP marks on cargo, Hire dockhands, Layer cargo in closed holds, Stand first layer on end |
| Cargo area | Paint, Erase, brush size, stack height, [the parts of the area](../Features/Cargo.md#the-parts-of-the-area) and their loading order, Show cargo area, Clear Area |

## On another ship

A Supercargo posted to another of your ships can load and sell for her: **Load** and **Sell** in the
[Flotilla window](../Features/Flotilla.md#her-cargo). Look at them aboard her and **J** offers **Load what's on the dock**.
