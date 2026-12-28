# Quartermaster

[Back to the README](../../README.md) · [All controls](../Controls.md)

Looks after the ship and her stores: water, supplies, lanterns, leaks and bilge water.

**What makes them good:** Charisma gets more free water at a port. Strength and Wisdom help with the rest of the job.

## Stores

- **Free water:** when you visit a port's trader, they fill some water barrels for you. Charisma decides how much they can draw from
  the well before the townsfolk start giving them looks.
- **Resupply:** they keep the ship stocked with water, alcohol, oil and candles, oakum, your food, firewood and fishing hooks.
  - **In person:** moored near a trader, look at them and press **J** for **Resupply**. They take any free water, tell you what the
    rest will cost, and buy it if you approve.
  - **Or by themselves:** turn on **Buy without asking when we moor** (their policies) or **Automatic resupply** (their window).
- **Crate owners:** look at an opened crate aboard and press **L** to make it the Quartermaster's. They stow supplies there.
- **Pack Loose Food** (their window): they carry single pieces of food lying about the ship to their crates, with the same kind where
  they can. Food that is hung up, nailed down, on a stove or drying rack, bundled or rotten is left alone.
- **Oasis:** with [Terra Incognita](../Integrations.md), anchor off an oasis and they fill the water barrels.
- **Scavenging:** with Terra Incognita, look at an island and choose **Scavenge Island** on the command wheel while anchored or
  moored. They go ashore for food, which goes into matching opened crates first.

## Policies (look at them, K)

- **Buy without asking when we moor.**
- **What to keep full:** water, alcohol (off by default), oil and candles, oakum.
- **How much:** days of your food, firewood, fishing hooks.
- Other mods may add stores of their own.

## Lanterns

They light and put out the lanterns at the hours you set, and refill lanterns that run dry.

## Hull and bilge

- **Caulking:** with **Quartermaster caulks with oakum** on, they repair the hull with oakum once damage passes **Caulk at damage**.
  **Caulk Hull** does it now.
- **Auto-bailing:** deckhands start bailing when the water reaches **Start**, two of them past the next mark, and all of them past
  the last. **Bail Until Empty** and **Swab Decks** order it by hand.

## The Quartermaster window

B, then **QM**:

| Section | Controls |
|---|---|
| Deck work | Bail Until Empty, Swab Decks, Caulk Hull |
| Auto-Bailing | Start, Two Deckhands, All Deckhands |
| Lanterns | Automatic light/extinguish, Light at, Extinguish at, Quartermaster refills lanterns |
| Hull | Quartermaster caulks with oakum, Caulk at damage |
| Supplies | Automatic resupply, a Keep … full switch and an amount for each supply, Resupply, Pack Loose Food |
