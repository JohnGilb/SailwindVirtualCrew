# Crew API sample: the Signaller

A small mod that uses most of Virtual Crew's [Crew API](../../PublicDocs/CrewApiGuide.md). It is built and loaded only by
the validation harness, and never ships with Virtual Crew.

| Piece | Where |
|---|---|
| Soft dependency: plays without Virtual Crew | `SamplePlugin.cs` |
| Version check, and registering everything in `Ready` | `Crew/CrewBridge.cs` |
| A role, hired only at hubs | `Crew/CrewBridge.cs` |
| A station on the mod's own object | `Crew/FlagLockerStations.cs` |
| A task in two stages, with a stat curve and a held item | `Crew/HoistSignalTask.cs` |
| Things the lookout reports, one seen instantly | `Crew/Sightings.cs` |
| A first officer trigger and an alert, fed by those sightings | `Crew/CrewBridge.cs` |
| An operation that holds the sails | `Crew/DressShipOperation.cs` |
| An instrument for the navigator: bearings and a distance to sea marks | `Crew/MarkBearings.cs` |
| Lines for the crew | `VirtualCrewLines/crew_api_sample.txt` |
| The mod's own world, which knows nothing of the crew | `SignalWorld.cs` |

Only the `Crew` folder names Virtual Crew's types.

Without Virtual Crew, the log may show HarmonyX warnings (`GetTypesFromAssembly: assembly CrewApiSample ...
ReflectionTypeLoadException`). They come from other mods searching every DLL for a type by name: the classes here that
build on Virtual Crew's can't load, and are skipped. They do no harm. Two things follow:

- don't call `Assembly.GetTypes()` on your own DLL without catching that exception (`Harmony.PatchAll()` does);
- to avoid the warnings altogether, put the `Crew` folder in a second DLL beside the first, with no plugin class in
  it, so it is loaded only when the first calls it.

The scenarios `api.sample` and `api.instruments` (with Virtual Crew) and the harness command `absent` (without it) test it:

    node tools/harness/vc-harness.mjs run api.sample api.instruments
    node tools/harness/vc-harness.mjs absent
