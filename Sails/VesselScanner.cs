using HarmonyLib;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Maps the current vessel: finds its masts, sails and winches, classifies each sail (simple, dual-sheet,
    /// square) and hands the result to the manager. Moved out of Plugin.Update unchanged; the step-by-step
    /// trace only prints in developer mode.
    /// </summary>
    internal static class VesselScanner
    {
        private static void Trace(string text)
        {
            CrewDebugLog.Debug("VesselScan", text);
        }

        /// <summary>Scans the vessel the player is on. Returns the vessel key, or null when there is nothing to scan.</summary>
        internal static string Scan()
        {
                    Trace("====================");
                    Trace("Building ship map!");
                    Trace("====================");
                    var context = CrewBoatContextResolver.ResolveAndLog();
                    if (context == null)
                    {
                        CrewDebugLog.Error("VesselScan", "Could not resolve active vessel context.");
                        return null;
                    }

                    Transform worldBoat = context.WorldBoat;
                // Ok, now to learn about iteration. Grab each mast, get all sails on mast, give them a name, spray output.
                string vesselKey = VesselIdentity.KeyFor(context.TopBoat);
                Trace($"Vessel detected: {worldBoat.name} (Key: {vesselKey})");
                VirtualCrewManager.Instance.BeginVesselMapScan(vesselKey);

                var rig = Read(context.TopBoat, worldBoat);
                if (rig == null)
                    return null;
                VirtualCrewManager.Instance.TakeRig(rig);
                RigWatch.OnScanned(context.TopBoat);

                CrewNavigationCoordinator.Instance.RebuildWorkstations();
                CrewNavigationCoordinator.Instance.RefreshActorsForCurrentVessel();
                VirtualCrewManager.Instance.FinishVesselMapScan();
            return vesselKey;
        }

        /// <summary>
        /// Any ship's sails and winches, read without touching the manager: the flagship's scan and a remote vessel's
        /// captain both work from this. Null when the boat has no BoatRefs.
        /// </summary>
        internal static ShipRig Read(Transform topBoat, Transform worldBoat)
        {
                var rig = new ShipRig();
                // Find the true boat root (the parent with BoatRefs) to find all sibling hardware
                BoatRefs rootRefs = topBoat.GetComponent<BoatRefs>() ?? worldBoat.GetComponentInParent<BoatRefs>();
                if (rootRefs == null)
                {
                    CrewDebugLog.Error("VesselScan", "Could not find BoatRefs for " + topBoat.name + ".");
                    return null;
                }
                Transform boatRoot = rootRefs.transform;

                // Phase 1: Scan this specific boat hierarchy for all winches and build physical mapping
                GPButtonRopeWinch[] winches = boatRoot.GetComponentsInChildren<GPButtonRopeWinch>();
                var reefWinchesBySail = new Dictionary<Sail, GPButtonRopeWinch>();
                var angleWinchesBySail = new Dictionary<Sail, List<GPButtonRopeWinch>>();

                int validSailWinches = 0;
                int anchorWinchesFound = 0;

                foreach (GPButtonRopeWinch winch in winches)
                {
                    if (winch.rope == null) continue; // Ignore broken templates left by mods

                    // Only capture winches where this vessel is the nearest boat parent 
                    // (prevents capturing winches from stowed/nested boats like dinghies).
                    if (winch.GetComponentInParent<BoatRefs>() != rootRefs) continue;

                    if (winch.rope is RopeControllerAnchor)
                    {
                        rig.AnchorWinches.Add(winch);
                        anchorWinchesFound++;
                        continue;
                    }

                    Sail attachedSail = findAttachedSailForWinchIfExists(winch);
                    if (attachedSail != null)
                    {
                        validSailWinches++;
                        if (winch.rope is RopeControllerSailReef)
                        {
                            if (!reefWinchesBySail.ContainsKey(attachedSail))
                                reefWinchesBySail.Add(attachedSail, winch);
                            else
                                CrewDebugLog.Warn("VesselScan", $"Multiple reef winches found for sail {attachedSail.name}");
                        }
                        else
                        {
                            if (!angleWinchesBySail.ContainsKey(attachedSail))
                                angleWinchesBySail.Add(attachedSail, new List<GPButtonRopeWinch>());
                            angleWinchesBySail[attachedSail].Add(winch);
                        }
                    }
                }
                Trace($"Found {validSailWinches} active sail winches and {anchorWinchesFound} anchors on {boatRoot.name}.");


                Mast[] mastList = worldBoat.GetComponentsInChildren<Mast>();

                var mastNameDictionary = new Dictionary<string, Mast>();
                var processedSails = new HashSet<Sail>();

                Trace("Found the following masts:");

                foreach (Mast mast in mastList)
                {
                    Trace("-" + mast.name);
                    if (!mastNameDictionary.ContainsKey(mast.name))
                    {
                        mastNameDictionary.Add(mast.name, mast);
                    }
                }
                Trace("-------------------------------------------");

                foreach (Mast mast in mastList)
                {
                    Trace("Processing mast:" + mast.name);

                    // DIAGNOSTIC: Check if the mast "knows" its winches
                    Trace($"DIAGNOSTIC: Mast Blueprint -> ReefWinches: {mast.reefWinch?.Length ?? -1}, MidWinches: {mast.midAngleWinch?.Length ?? -1}, LeftWinches: {mast.leftAngleWinch?.Length ?? -1}, RightWinches: {mast.rightAngleWinch?.Length ?? -1}");

                    Sail[] sails = mast.GetComponentsInChildren<Sail>(); //get all the sails attached to said mast

                    Trace("Mast has the following sails:");
                    foreach (Sail sail in sails)
                    {
                        Trace("-" + sail.name);
                    }

                    // There are some cases where a mast is just an "Extension" of another mast. We need
                    // to treat it as though it's part of the main mast.
                    string possibleExtensionName = mast.name + "_extension"; 
                    if (mastNameDictionary.ContainsKey(possibleExtensionName))
                    {
                        Trace("Mast also has an extension. Adding those sails to be processed.");
                        var extensionSails = mastNameDictionary[possibleExtensionName].GetComponentsInChildren<Sail>();
                        foreach (Sail sail in extensionSails)
                        {
                            Trace("-" + sail.name);
                        }

                        sails = sails.AddRangeToArray(extensionSails);
                    }

                    List<Sail> deferredSquares = new List<Sail>();

                    foreach (Sail sail in sails) {
                        if (processedSails.Contains(sail))
                        {
                            Trace("Skipping already processed sail:" + sail.name);
                            continue;
                        }

                        processedSails.Add(sail);
                        Trace(string.Format("Processing the combination of Mast: {0}, Sail: {1}", mast.name, sail.name));

                        GPButtonRopeWinch halyardCandidate = null;
                        GPButtonRopeWinch sheetCandidate = null;
                        GPButtonRopeWinch portSheetCandidate = null;
                        GPButtonRopeWinch starboardSheetCandidate = null;

                        SailConnections connections = sail.GetComponent<SailConnections>();
                        if (connections == null)
                        {
                            CrewDebugLog.Error("VesselScan", "Sail has no SailConnections component: " + sail.name);
                            continue;
                        }

                        // Log what components we found on this sail
                        Trace($"Sail Capabilities: Reef={connections.reefController != null}, Mid={connections.angleControllerMid != null}, Left={connections.angleControllerLeft != null}, Right={connections.angleControllerRight != null}");

                        // Get winches using physical mapping from Phase 1
                        reefWinchesBySail.TryGetValue(sail, out halyardCandidate);
                        angleWinchesBySail.TryGetValue(sail, out List<GPButtonRopeWinch> candidates);

                        if (candidates != null)
                        {
                            foreach (var w in candidates)
                            {
                                if (w.rope == connections.angleControllerMid) sheetCandidate = w;
                                if (w.rope == connections.angleControllerLeft) portSheetCandidate = w;
                                if (w.rope == connections.angleControllerRight) starboardSheetCandidate = w;
                            }
                        }

                        string nameLower = sail.name.ToLower();

                        // Classification Logic (Square > Dual-Sheet > Single-Sheet)
                        if (sail.squareSail || nameLower.Contains("square"))
                        {
                            Trace("Classified as: SQUARE");

                            if (portSheetCandidate == null || starboardSheetCandidate == null)
                            {
                                // This is one of those squares that is ganged to another square. 
                                Trace("This is a deferred square sail (no sheets found attached physically)");
                                deferredSquares.Add(sail);
                            }
                            else {
                                Trace("This is a primary square sail");

                                DualSheetSail dual = new DualSheetSail(sail, halyardCandidate, portSheetCandidate, starboardSheetCandidate, DualSheetSail.DualSheetSailSubtype.Square, mast.name);
                                rig.Sails.Add(dual);
                                Trace("Successfully added Square sail to map");
                                Trace("---");
                            }
                        }
                        else if (portSheetCandidate != null && starboardSheetCandidate != null) {
                            Trace("Classified as: JIB/GENOA (Dual-Sheeted)");

                            DualSheetSail dual = new DualSheetSail(sail, halyardCandidate, portSheetCandidate, starboardSheetCandidate, DualSheetSail.DualSheetSailSubtype.Jib, mast.name);
                            rig.Sails.Add(dual);
                            Trace("Successfully added Dual-Sheet sail to map");
                        }                            
                        else if (sheetCandidate != null)
                        {
                            Trace("Classified as: SIMPLE (Lateen/Gaff/Junk)");
                            SimpleSail simple = new SimpleSail(sail, halyardCandidate, sheetCandidate, mast.name);
                            rig.Sails.Add(simple);
                            Trace("Successfully added Simple sail to map");
                            Trace("---");
                        }
                        else {
                            Trace("Could not classify sail by physical connections. Skipping.");
                        }

                    }

                    Trace("All sails on this mast have been first-pass-processed.");
                    if (deferredSquares.Count > 0)
                    {
                        Trace("There are " + deferredSquares.Count + " deferred squares that need to be second-pass-processed.");
                    }

                    foreach (Sail deferredSquareSail in deferredSquares)
                    {
                        Trace("Attempting to add deferred square sail:" + deferredSquareSail.name);
                        
                        // Find the primary sail by traversing the mirror components
                        Sail primarySail = FindPrimarySquare(deferredSquareSail);
                        if (primarySail == null)
                        {
                            CrewDebugLog.Warn("VesselScan", "Could not find primary square for deferred sail: " + deferredSquareSail.name);
                            continue;
                        }

                        Trace($"Found Primary Square link: {deferredSquareSail.name} -> {primarySail.name}");

                        reefWinchesBySail.TryGetValue(deferredSquareSail, out GPButtonRopeWinch halyardWinch);
                        angleWinchesBySail.TryGetValue(primarySail, out List<GPButtonRopeWinch> primarySheets);

                        GPButtonRopeWinch portSheetWinch = null;
                        GPButtonRopeWinch starbSheetWinch = null;

                        if (primarySheets != null)
                        {
                            SailConnections primaryConnections = primarySail.GetComponent<SailConnections>();
                            foreach (var w in primarySheets)
                            {
                                if (w.rope == primaryConnections.angleControllerLeft) portSheetWinch = w;
                                if (w.rope == primaryConnections.angleControllerRight) starbSheetWinch = w;
                            }
                        }
                        else
                        {
                            CrewDebugLog.Warn("VesselScan", $"Primary square {primarySail.name} found for {deferredSquareSail.name}, but primary square has no sheets in angleWinchesBySail!");
                        }

                        DualSheetSail dual = new DualSheetSail(deferredSquareSail, halyardWinch, portSheetWinch, starbSheetWinch, DualSheetSail.DualSheetSailSubtype.Square, mast.name);
                        rig.Sails.Add(dual);
                        Trace("Successfully added deferred Square sail to map:" + deferredSquareSail.name);
                    }

                    Trace("-------------------------------------------");
                }
            return rig;
        }

        private static Sail FindPrimarySquare(Sail topsail)
        {
            var mirror = topsail.GetComponent<SquareTopsailAngleMirror>();
            if (mirror == null || mirror.sailBelow == null) return null;

            HingeJoint current = mirror.sailBelow;
            int safety = 0;
            while (current != null)
            {
                if (++safety >= 20) { CrewDebugLog.Warn("VesselScan", $"Exceeded maximum allowed sail stack depth (20) while searching for primary square for '{topsail.name}'. Stack may be circular or too deep."); return null; }
                var nextMirror = current.GetComponent<SquareTopsailAngleMirror>();
                if (nextMirror == null || nextMirror.sailBelow == null)
                {
                    return current.GetComponent<Sail>();
                }
                current = nextMirror.sailBelow;
            }
            return null;
        }

        private static T GetPrivateField<T>(object obj, string fieldName)
            => Traverse.Create(obj).Field(fieldName).GetValue<T>();

        private static Sail findAttachedSailForWinchIfExists(GPButtonRopeWinch winch) => SailOfRope(winch.rope);

        /// <summary>The sail a rope works (its sheet or halyard), or null (an anchor rode, a mooring line, a mod's rope).</summary>
        internal static Sail SailOfRope(RopeController rope)
        {
            // Check for single-sheeted sails
            if (rope is RopeControllerSailAngle)
                return GetPrivateField<Sail>((RopeControllerSailAngle)rope, "sail");
            if (rope is RopeControllerSailReef)
                return GetPrivateField<Sail>((RopeControllerSailReef)rope, "sail");

            // Check for double-sheeted sails
            if (rope is RopeControllerSailAngleJib)
                return GetPrivateField<Sail>(((RopeControllerSailAngleJib)rope).jibAngleMaster, "sail");
            if (rope is RopeControllerSailAngleSquare)
                return GetPrivateField<Sail>(((RopeControllerSailAngleSquare)rope).squareAngleMaster, "sail");

            //Console.WriteLine("Could not determine associated sail");
            return null;
        }
    }
}
