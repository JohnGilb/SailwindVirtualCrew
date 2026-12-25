# Troubleshooting

[Back to the README](../README.md)

## Reporting a problem

The quickest way to get a bug looked at is a **problem report**:

1. Press **Ctrl+F12** anywhere. Or press **B**, then **Report Issue** at the top of the launcher; or open the game's settings menu
   (**Esc**) and click **Report Issue** in the corner.
2. Say what went wrong, if you like, and choose this session or an earlier one. Earlier sessions are kept when you quit the game,
   and when it saves in case it crashes.
3. Press **Write report**. The folder with the zip opens when it is ready.

Attach the zip to your report on [GitHub](https://github.com/JohnGilb/SailwindVirtualCrew/issues), or post it in
`#modding-discussion` on the [Sailwind Discord](https://discord.gg/u4C8RQG6X9).

Reports are made by [Black Box](https://github.com/JohnGilb/SailwindBlackBox), a small mod that comes with Virtual Crew, in its
`BlackBox` folder. Without it the crew work as usual, but nothing is recorded and there are no reports. A report holds the recent log
of every mod, the game's logs, your save, what your ship and the game were doing, and your computer's hardware and game settings. From
Virtual Crew it has the crew's orders and work, your Virtual Crew settings, and your boats' layout (decks, controls and rigging, not their look). Nothing is sent anywhere until you post it. The key, and how many sessions to
keep, are in `BepInEx/config/com.johngilb.blackbox.cfg`.

Reports made by Virtual Crew 0.4.1 and older are still in `VirtualCrewReports` in your save folder. You can delete them.

The **Diagnostics** window (DG in the launcher) can also record a longer log, and drop a mark in it at the moment something goes
wrong. You don't normally need it.

## Common questions

- **Windows won't take clicks.** Hold **B** to free the mouse. Press **\\** if a window has gone off screen.
- **A crewman won't do their job.** Check they're awake and on shift (Crew Roster), and that they have what they need: the Navigator
  needs the instruments, the Lookout does better with a spyglass, and most orders need a deckhand.
- **The command wheel doesn't open.** It stays shut while you hold something, look at a crewman, button or winch, or are in bed.
- **Ports run slowly.** Lower or turn off the townsfolk (`Citizens` in [Settings](Settings.md#ports)).

## Known issues

- If your ship sinks, the mod gets very confused. Don't sink your ship!
- The Jong is still a little buggy.
- The range at which mooring lines can be thrown is too generous.
- Adding or removing sails at the shipyard hasn't been tested much.
- Docking, formations and trading from an anchorage are new: see [Harbour](Features/Harbour.md) and
  [Flotilla](Features/Flotilla.md).
