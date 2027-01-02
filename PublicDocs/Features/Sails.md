# Sails and sail groups

[Back to the README](../../README.md) · [Deckhand](../Roles/Deckhand.md)

You give the orders and the [deckhands](../Roles/Deckhand.md) work the winches. There are four ways to give a sail order:

- The **Deck Orders** window, one sail at a time.
- The **Sail Groups** window, several sails at once.
- **Favorite actions**, a key for a set of orders.
- The **command wheel**: look at a sail and hold right-click. See [Controls](../Controls.md#looking-at-a-sail).

Orders are drawn as small pictures of the sail, showing how it will sit. If you'd rather have words (1/4 Port, Let Fly), turn off
`UI.SailPictures` for the windows and `UI.CommandWheelPictures` for the wheel.

## The whole rig in pictures

- **Sails Now** (B, then **SN**) is a window of its own showing every sail as she carries it now. Move and resize it as you like.
  With Deck Orders or Sail Groups open, click a sail in it to select that sail, or its group.
- **Sails Then** sits beside Standing Orders and Favorites and shows what the selected orders would do. Click the boat in their
  title bar to hide or show it.

## The orders

| Order | For |
|---|---|
| **Reef** to **Full** (in quarters) | The halyard: how much sail is set. |
| **Hard** to **Let Fly** | The sheet of a sail with one sheet (lateen, gaff and the like). |
| **Full Port** to **Full Stbd**, **Ahead**, **Let Fly** | The two sheets of a square sail or a jib. |
| **Harden Up**, **Ease Out** | Sheet in or out a little. |
| **Trim** | A deckhand reads the wind and sets the sheet for it. |
| **Dip Yard**, **Yard Pitch**, **Sheet Ease** | Lateens, with [Breathing Lateens](../Integrations.md). With enough free deckhands, pitch is set while the halyard is worked, and ease while the sheet is. |

**Furl All Sail** and **Deploy All Sails** are on the command wheel.

## Deck Orders

B, then **DO**.

- **Vessel:** **Rename Ship** names the ship, not a sail. **Force Rescan** finds her sails again if any are missing.
- **Ship orders:** Drop / Raise Anchor, Light / Extinguish Lanterns, Moor Port / Starboard, Heave In.
- **Sails:** click a sail to select it. You can then name it with **Rename Sail**, give it orders, or **Add to** / **Remove from** the selected group.
- **Sail locker:** staysails on a mast that carries only staysails can be taken down with **Store Sail in Locker**, and set up
  again with **Restore Sail from Locker**.

Sails start out named after their mast and sail, which is hard to read. Give them names you'll recognise.

## Sail groups

B, then **SG**. A group is a set of sails you command together: all the jibs, the squares on the foremast, and so on.

- **All Sails** is always there.
- **New Group** makes another. **Rename** it, or click **X** to delete it.
- **Show Group Members** lists every sail on the ship. Tick the ones that belong in the group. Deck Orders can add or remove a sail too.
- The group's orders go to every sail in it that can take them.
- **Store Sails** and **Restore Sails** put the group's staysails in the locker, or take them out.

Groups are saved per ship. [Standing orders](../Roles/FirstOfficer.md#standing-orders) and favorites belong to the group, not to its
sails: a sail you add is under them from then on, and one you take out no longer is.

If you change a sail at the shipyard, or another mod replaces one, it may count as a new sail. Group Members then shows the old one
under **No longer on this ship**. Tick the new one and its standing orders and favorites work again; **−** clears the old one.

## Favorite actions

B, then **FA**. A favorite is a named set of orders, for one or more groups, that you can run with a key.

1. Type a name and press **Create**.
2. Pick a group and the orders for it, for example squares to Full and jibs to 1/2 Port. Add more groups if you like. **Clear this
   group from favorite** takes one out.
3. Add any **Ship Orders**: Drop / Raise Anchor, Moor Port / Starboard.
4. **Set Key**, then press the key you want. Esc cancels, Backspace clears it.

Your keys work whenever the game has focus, without the window open. **Run** tries a favorite now; **X** deletes it.

## Standing orders

The [First Officer](../Roles/FirstOfficer.md#standing-orders) can keep each group set right for the point of sail, through tacks,
and when she heels too far.
