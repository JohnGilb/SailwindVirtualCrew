using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Player and automatic intents, one method each, run as commands: every call is recorded in the trace with
    /// its source, the events it causes are attributed to it, and a refusal is recorded with its reason. Windows
    /// (and later the ledger, the map and the public API) call these instead of changing services directly.
    ///
    /// The services still live in the plugin, so the commands do too; they move into the core with the services
    /// (architecture step 6). Commands are added as player actions are touched; this is the first set.
    /// </summary>
    internal static class CrewCommands
    {
        private static CommandScope Begin(CommandSource source, string name, string detail = null)
        {
            var core = CrewRuntime.Current?.Core;
            // Outside a runtime (unit tests, teardown) commands still work; they are just not recorded.
            return core != null ? core.Commands.Begin(source, name, detail) : new CommandLog(new EventBus()).Begin(source, name, detail);
        }

        // ------------------------------------------------------------------ roster

        private static string ForShip(string vesselKey) =>
            vesselKey == null ? "" : " for " + VirtualCrewManager.Instance.Vessels.DisplayName(vesselKey);

        /// <param name="vesselKey">The ship they will work on (docs/Flotilla.md); null: with the Captain.</param>
        internal static bool HireCrew(CommandSource source, Crewman crewman, string vesselKey = null)
        {
            using (var cmd = Begin(source, "crew.hire", crewman?.Name + ForShip(vesselKey)))
            {
                var mgr = VirtualCrewManager.Instance;
                if (crewman == null) return cmd.Reject("no crewman selected");
                if (!mgr.CanHireCrew(crewman, out string reason, vesselKey)) return cmd.Reject(reason);
                mgr.HireCrew(crewman, vesselKey);
                return true;
            }
        }

        /// <summary>Hire a crewman waiting by a port's trader, in person (in-world hiring).</summary>
        internal static bool HireRecruit(CommandSource source, Crewman crewman, string port, string vesselKey = null)
        {
            using (var cmd = Begin(source, "crew.hire", crewman?.Name + " at " + port + ForShip(vesselKey)))
            {
                var mgr = VirtualCrewManager.Instance;
                if (crewman == null) return cmd.Reject("no crewman selected");
                if (!mgr.CanHireRecruitInPerson(crewman, port, out string reason, vesselKey)) return cmd.Reject(reason);
                mgr.HireRecruitInPerson(crewman, port, vesselKey);
                return true;
            }
        }

        /// <summary>Posts a crewman to one of the Captain's ships, or back with the Captain (null).</summary>
        internal static bool PostCrew(CommandSource source, Crewman crewman, string vesselKey, out string reason)
        {
            using (var cmd = Begin(source, "crew.post", crewman?.Name + (vesselKey == null ? " with the Captain" : ForShip(vesselKey))))
            {
                string from = crewman == null ? null : VirtualCrewManager.Instance.Vessels.PostedVessel(crewman.Id);
                if (from != null && from != vesselKey && FlotillaService.Needs(crewman, from))
                {
                    reason = VirtualCrewManager.Instance.Vessels.DisplayName(from) + " is under way and can't spare them. Stop her first.";
                    return cmd.Reject(reason);
                }
                return VirtualCrewManager.Instance.PostCrew(crewman, vesselKey, out reason) || cmd.Reject(reason);
            }
        }

        // ------------------------------------------------------------------ flotilla

        /// <summary>Tells one of the Captain's other ships what to do (docs/Flotilla.md).</summary>
        /// <param name="heading">The compass heading, for Hold heading.</param>
        /// <param name="days">How long she is to do it, 1-90 days; Follow, and a voyage to a port, have no limit.</param>
        /// <param name="place">The key of the island to go to, for Go to.</param>
        internal static bool FlotillaOrder(CommandSource source, string vesselKey, FlotillaOrderKind kind, float heading, int days, out string reason, string place = null)
        {
            var order = FlotillaService.MakeOrder(vesselKey, kind, heading, days, place, CrewReactions.GameHoursNow);
            using (var cmd = Begin(source, "flotilla.order", FlotillaService.Describe(order) + ForShip(vesselKey)))
                return FlotillaService.Give(vesselKey, order, out reason) || cmd.Reject(reason);
        }

        /// <summary>How the ships that follow arrange themselves: in line or in a wedge (docs/Formations.md).</summary>
        internal static bool SetFlotillaFormation(CommandSource source, FlotillaFormation formation)
        {
            using (Begin(source, "flotilla.formation", FormationRules.Name(formation)))
            {
                FlotillaService.SetFormation(formation);
                return true;
            }
        }

        /// <summary>A ship that follows the flagship into port and found no berth there looks again from where she lies.</summary>
        internal static bool FlotillaComeAlongside(CommandSource source, string vesselKey, out string reason)
        {
            using (var cmd = Begin(source, "flotilla.comeAlongside", ForShip(vesselKey)))
            {
                reason = null;
                var captain = FlotillaService.CaptainOf(vesselKey);
                if (captain == null)
                    reason = "She is not under your orders.";
                else if (!FlotillaService.InSight(vesselKey))
                    reason = "She is out of sight.";
                else if (!captain.ComeAlongside(out string why))
                    reason = char.ToUpperInvariant(why[0]) + why.Substring(1) + ".";
                if (reason != null)
                    return cmd.Reject(reason);
                return true;
            }
        }

        /// <summary>The Followers policy: whether auto-trim eases the flagship's sail so stragglers catch up.</summary>
        internal static bool SetFlotillaKeepTogether(CommandSource source, bool keep)
        {
            using (Begin(source, "flotilla.keepTogether", keep ? "keep together" : "leave stragglers"))
            {
                FlotillaService.SetKeepTogether(keep);
                return true;
            }
        }

        /// <summary>One of the Captain's other ships loads the Captain's cargo on the dock by her (docs/Flotilla.md, Her cargo).</summary>
        internal static bool FlotillaLoad(CommandSource source, string vesselKey, out string reason)
        {
            using (var cmd = Begin(source, "flotilla.load", ForShip(vesselKey)))
                return RemoteCargo.Load(vesselKey, out reason) || cmd.Reject(reason);
        }

        /// <summary>She sells everything aboard that isn't marked KEEP.</summary>
        internal static bool FlotillaSell(CommandSource source, string vesselKey, out string reason)
        {
            using (var cmd = Begin(source, "flotilla.sell", ForShip(vesselKey)))
                return RemoteCargo.SellAll(vesselKey, out reason) || cmd.Reject(reason);
        }

        /// <summary>She stops loading or selling; what is done stays done.</summary>
        internal static bool FlotillaStopCargo(CommandSource source, string vesselKey, out string reason)
        {
            using (var cmd = Begin(source, "flotilla.stop_cargo", ForShip(vesselKey)))
                return RemoteCargo.Stop(vesselKey, out reason) || cmd.Reject(reason);
        }

        /// <summary>Sends an order on paper to a ship out of sight, from the port the flagship lies at (docs/Flotilla.md, Dispatches).</summary>
        /// <param name="join">To come to that port; the rest of the order doesn't count then.</param>
        internal static bool SendDispatch(CommandSource source, string vesselKey, FlotillaOrderKind kind, bool join, float heading, string place, int days, out string reason)
        {
            using (var cmd = Begin(source, "flotilla.dispatch", (join ? "join me" : kind.ToString()) + ForShip(vesselKey)))
            {
                var dispatch = DispatchOffice.Draft(vesselKey, kind, join, heading, place, days, out reason);
                if (dispatch == null) return cmd.Reject(reason);
                DispatchOffice.Send(dispatch);
                return true;
            }
        }

        /// <summary>The port one of the Captain's ships belongs to.</summary>
        internal static bool SetHomePort(CommandSource source, string vesselKey, string place)
        {
            using (var cmd = Begin(source, "flotilla.home", (place ?? "none") + ForShip(vesselKey)))
            {
                if (IslandNaming.FindByKey(place) == null) return cmd.Reject("there is no such place");
                FlotillaHomes.Set(vesselKey, place);
                return true;
            }
        }

        internal static bool FireCrew(CommandSource source, Crewman crewman)
        {
            using (var cmd = Begin(source, "crew.fire", crewman?.Name))
            {
                var mgr = VirtualCrewManager.Instance;
                if (crewman == null || !mgr.Crew.Contains(crewman)) return cmd.Reject("not in the crew");
                mgr.FireCrew(crewman);
                return true;
            }
        }

        // ------------------------------------------------------------------ standing posts

        internal static bool PostPilot(CommandSource source, Crewman pilot)
        {
            using (var cmd = Begin(source, "pilot.post", pilot?.Name))
            {
                var mgr = VirtualCrewManager.Instance;
                if (pilot == null) return cmd.Reject("no pilot available");
                if (pilot.Role != ShipRole.Pilot) return cmd.Reject(pilot.Name + " is not a pilot");
                if (!mgr.IsCrewAssignable(pilot)) return cmd.Reject(pilot.Name + " is not available");
                mgr.StartPilot(pilot);
                return true;
            }
        }

        internal static bool StandDownPilot(CommandSource source)
        {
            using (var cmd = Begin(source, "pilot.stand_down"))
            {
                var mgr = VirtualCrewManager.Instance;
                if (mgr.ActivePilotTask == null) return cmd.Reject("no pilot at the helm");
                mgr.StopPilot();
                return true;
            }
        }

        internal static bool PostLookout(CommandSource source, Crewman lookout)
        {
            using (var cmd = Begin(source, "lookout.post", lookout?.Name))
            {
                var mgr = VirtualCrewManager.Instance;
                if (lookout == null) return cmd.Reject("no lookout available");
                if (lookout.Role != ShipRole.Lookout) return cmd.Reject(lookout.Name + " is not a lookout");
                if (!mgr.IsCrewAssignable(lookout)) return cmd.Reject(lookout.Name + " is not available");
                mgr.StartLookout(lookout);
                return true;
            }
        }

        internal static bool StandDownLookout(CommandSource source)
        {
            using (var cmd = Begin(source, "lookout.stand_down"))
            {
                var mgr = VirtualCrewManager.Instance;
                if (mgr.ActiveLookoutTask == null) return cmd.Reject("no lookout on watch");
                mgr.StopLookout();
                return true;
            }
        }

        /// <summary>
        /// The pilot or lookout leaves their post and goes straight to bed (the Work Requests window's Send to Sleep).
        /// A First Officer posts only crew who are up, so they stay off duty while they sleep, and the watch change
        /// doesn't wake them either (SleepTask.OrderedByPlayer).
        /// </summary>
        internal static bool SendPostToSleep(CommandSource source, Crewman crewman)
        {
            using (var cmd = Begin(source, "post.sleep", crewman?.Name))
            {
                var mgr = VirtualCrewManager.Instance;
                if (crewman == null) return cmd.Reject("nobody on the post");
                if (mgr.ActivePilotTask?.AssignedCrewman == crewman) mgr.StopPilot();
                else if (mgr.ActiveLookoutTask?.AssignedCrewman == crewman) mgr.StopLookout();
                else return cmd.Reject(crewman.Name + " holds no post");
                mgr.AddSleepRequest(crewman, automatic: false);
                if (!(crewman.CurrentTask is SleepTask)) return cmd.Reject(crewman.Name + " could not turn in");
                return true;
            }
        }

        // ------------------------------------------------------------------ maintenance and the task board

        /// <summary>Bail until nearly empty: at a free bilge pump if the ship has one, else with a bucket if one is free, else a mug.</summary>
        internal static bool Bail(CommandSource source, BoatDamage damage)
        {
            var mgr = VirtualCrewManager.Instance;
            var task = damage != null && mgr.Tasks != null ? mgr.NewBailTask(damage) : null;
            using (var cmd = Begin(source, "maintenance.bail", task?.ToolName))
            {
                if (mgr.Tasks == null) return cmd.Reject("no task board");
                if (damage == null) return cmd.Reject("no boat to bail");
                mgr.Tasks.Submit(task);
                return true;
            }
        }

        /// <summary>Swab the decks; at most one swab per deckhand.</summary>
        internal static bool SwabDecks(CommandSource source, CleanableObject cleanable)
        {
            using (var cmd = Begin(source, "maintenance.swab"))
            {
                var mgr = VirtualCrewManager.Instance;
                if (mgr.Tasks == null) return cmd.Reject("no task board");
                if (cleanable == null) return cmd.Reject("this boat has no deck to swab");
                var task = new SwabDecksTask(cleanable);
                if (task.IsDone()) return cmd.Reject("the deck is clean");
                if (mgr.ActiveSwabDecksRequestCount >= mgr.SwabDecksRequestCapacity) return cmd.Reject("every deckhand is already swabbing");
                mgr.Tasks.Submit(task);
                return true;
            }
        }

        /// <summary>Have the quartermaster caulk the hull now, whatever the threshold, with oakum aboard.</summary>
        internal static bool CaulkHull(CommandSource source)
        {
            using (var cmd = Begin(source, "maintenance.caulk"))
            {
                var mgr = VirtualCrewManager.Instance;
                if (mgr.Tasks == null) return cmd.Reject("no task board");
                if (!mgr.Crew.Any(c => c.Role == ShipRole.Quartermaster)) return cmd.Reject("there is no quartermaster aboard");
                if (mgr.Tasks.OfType<CaulkHullTask>().Any()) return cmd.Reject("the quartermaster is already caulking");
                var damage = mgr.CurrentBoatDamage;
                if (damage == null || damage.waterUnitsCapacity <= 0f) return cmd.Reject("this boat has no hull to caulk");
                if (MaintenanceRules.OakumNeeded(damage.hullDamage, damage.oakum, damage.waterUnitsCapacity) <= MaintenanceRules.CaulkMinUnits)
                    return cmd.Reject("the hull is already caulked");
                var oakum = VirtualCrewManager.FindOakumAboard();
                if (oakum == null) return cmd.Reject("there is no oakum aboard");
                mgr.Tasks.Submit(new CaulkHullTask(damage, oakum));
                return true;
            }
        }

        /// <summary>
        /// Ask a quartermaster (the best free one by default) for a resupply: they say what it costs, and the Captain
        /// approves it or not. Nothing is bought by asking.
        /// </summary>
        internal static bool Resupply(CommandSource source, Crewman quartermaster = null)
        {
            using (var cmd = Begin(source, "supplies.ask"))
            {
                string why = QuartermasterSupplyDialog.AskFor(quartermaster ?? VirtualCrewManager.Instance.BestAvailableQuartermaster());
                return why == null || cmd.Reject(why);
            }
        }

        /// <summary>Have the quartermaster put the food lying about the ship into the crates in their care.</summary>
        internal static bool PackLooseFood(CommandSource source)
        {
            using (var cmd = Begin(source, "supplies.pack_food"))
            {
                var mgr = VirtualCrewManager.Instance;
                if (mgr.Tasks == null) return cmd.Reject("no task board");
                if (!mgr.Crew.Any(c => c.Role == ShipRole.Quartermaster)) return cmd.Reject("there is no quartermaster aboard");
                string why = LooseFood.Pack(source);
                return why == null || cmd.Reject(why);
            }
        }

        /// <summary>Light (or put out) every lantern aboard that isn't already so: one board task per lantern.</summary>
        internal static bool Lanterns(CommandSource source, bool light)
        {
            using (var cmd = Begin(source, light ? "lanterns.light" : "lanterns.extinguish"))
            {
                var mgr = VirtualCrewManager.Instance;
                if (mgr.Tasks == null) return cmd.Reject("no task board");
                var tasks = mgr.NewLanternTasks(light);
                if (tasks.Count == 0) return cmd.Reject(light ? "every lantern is lit or ordered" : "every lantern is out or ordered");
                mgr.AddLanternTasks(tasks);
                return true;
            }
        }

        /// <summary>Look for lanterns low on fuel now, as the quartermaster does hourly (developer button).</summary>
        internal static int ScanLanternRefills(CommandSource source)
        {
            using (Begin(source, "lanterns.refill_scan"))
                return VirtualCrewManager.Instance.ForceLanternRefillScan();
        }

        /// <summary>Cast off that side's lines if any are tied, else tie them to the nearest cleats: one task per line.</summary>
        internal static bool Moor(CommandSource source, MooringSide side)
        {
            var mgr = VirtualCrewManager.Instance;
            bool unmoor = mgr.CanAddUnmooringRequest(side);
            using (var cmd = Begin(source, unmoor ? "mooring.cast_off" : "mooring.tie", side.ToString()))
            {
                if (mgr.Tasks == null) return cmd.Reject("no task board");
                if (mgr.HasPendingMooringRequest(side)) return cmd.Reject("the " + side + " lines are already being worked");
                if (!unmoor && !mgr.CanAddMooringRequest(side)) return cmd.Reject("no " + side + " line can reach a cleat");
                mgr.AddMooringOrUnmooringRequests(side);
                return true;
            }
        }

        /// <summary>
        /// Heave the vessel in to the dock: the deckhands shorten the lines leading toward it until the hull lies close
        /// alongside, then tend them against tide and swell.
        /// </summary>
        internal static bool HeaveIn(CommandSource source)
        {
            using (var cmd = Begin(source, "mooring.heave_in"))
            {
                var mgr = VirtualCrewManager.Instance;
                if (mgr.Tasks == null) return cmd.Reject("no task board");
                if (!mgr.Crew.Any(mgr.IsDeckhandCapable)) return cmd.Reject("no deckhand aboard");
                if (!HeaveInOperation.TryStart(out _, out string why)) return cmd.Reject(why);
                return true;
            }
        }

        /// <summary>
        /// Shove the unmoored vessel off the dock on that side: a two-second push to the other side, to give her room to
        /// set sail.
        /// </summary>
        internal static bool ShoveOff(CommandSource source, MooringSide side)
        {
            using (var cmd = Begin(source, "mooring.shove_off", side.ToString()))
            {
                var mgr = VirtualCrewManager.Instance;
                if (mgr.Tasks == null) return cmd.Reject("no task board");
                if (!mgr.Crew.Any(mgr.IsDeckhandCapable)) return cmd.Reject("no deckhand aboard");
                if (!SailwindVirtualCrew.ShoveOff.TryStart(side, out string why)) return cmd.Reject(why);
                return true;
            }
        }

        /// <summary>Make sail, cast off, shove off and take her out to open water (docs/Departure.md).</summary>
        internal static bool PutToSea(CommandSource source)
        {
            using (var cmd = Begin(source, "ship.put_to_sea"))
            {
                var order = PutToSeaOrder.Current;
                if (order == null) return cmd.Reject("no crew");
                return order.TryGive(out string why) || cmd.Reject(why);
            }
        }

        /// <summary>Withdraws <see cref="PutToSea"/>: still tied up, she stays so; off the quay, the pilot holds her heading.</summary>
        internal static bool BelayPutToSea(CommandSource source)
        {
            using (var cmd = Begin(source, "ship.belay_put_to_sea"))
            {
                var order = PutToSeaOrder.Current;
                if (order == null || !order.Active) return cmd.Reject("the crew aren't putting to sea");
                order.Cancel("the Captain belayed it");
                return true;
            }
        }

        /// <summary>
        /// A deckhand swims the anchor out to a spot on the water, and the crew haul the ship to it (docs/Kedging.md). When
        /// the anchor can't go there, the deckhand says why.
        /// </summary>
        internal static bool Kedge(CommandSource source, UnityEngine.Vector3 spotWorld)
        {
            using (var cmd = Begin(source, "kedge.start"))
            {
                if (KedgeOperation.TryStart(source, spotWorld, out string reason, out string why)) return true;
                if (reason != null) KedgeOperation.Refuse(null, reason);
                return cmd.Reject(why);
            }
        }

        /// <summary>Stops kedging: an anchor on its way out comes back, one that is down stays down.</summary>
        internal static bool StopKedging(CommandSource source)
        {
            using (var cmd = Begin(source, "kedge.stop"))
            {
                var op = KedgeOperation.Current;
                if (op == null || op.Over) return cmd.Reject("she isn't being kedged");
                op.StopByOrder();
                return true;
            }
        }

        /// <summary>
        /// All stop (man overboard): the autopilot lets go, every set sail is furled and the anchor dropped. Returns
        /// the tasks it put on the board (none for sails already furled or winches already being worked).
        /// </summary>
        internal static List<CrewTask> StopShip(CommandSource source)
        {
            var submitted = new List<CrewTask>();
            using (var cmd = Begin(source, "ship.stop"))
            {
                var mgr = VirtualCrewManager.Instance;
                if (mgr.Tasks == null)
                {
                    cmd.Reject("no task board");
                    return submitted;
                }

                PutToSeaOrder.Current?.Cancel("all stop", strike: false);
                if (Ap != null && Ap.autopilotEngaged)
                    Ap.Disengage();
                KedgeOperation.Current?.DropEverything("all stop");
                // Mods' operations are asked to stop too; kedging has just been dealt with its own way.
                foreach (var op in mgr.Operations?.Running.Where(o => !(o is KedgeOperation)).ToList() ?? new List<Api.CrewOperation>())
                    op.Stop("all stop");

                foreach (var sail in mgr.AllSails.ToList())
                {
                    if (sail is StowedSail || sail.getRealSail() == null || sail.getHalyardWinch() == null)
                        continue;
                    var furl = new SailWorkTask(sail, "Halyard Reef", new WinchTarget(sail.getHalyardWinch(), 0f));
                    mgr.AddWorkRequest(furl);
                    if (furl.Board != null)
                        submitted.Add(furl);
                }

                var anchors = mgr.AnchorWinches;
                if (anchors != null && anchors.Count > 0)
                {
                    var drop = new SailWorkTask(null, "Drop Anchor",
                        anchors.Where(w => w != null).Select(w => new WinchTarget(w, 1f)).ToArray());
                    mgr.AddWorkRequest(drop);
                    if (drop.Board != null)
                        submitted.Add(drop);
                }
                return submitted;
            }
        }

        /// <summary>The freshest free steward comes over to talk philosophy while time passes.</summary>
        internal static bool StewardPhilosophy(CommandSource source)
        {
            using (var cmd = Begin(source, "steward.philosophy"))
            {
                var mgr = VirtualCrewManager.Instance;
                if (!mgr.CanStartStewardPhilosophy()) return cmd.Reject("no free steward, or already talking");
                mgr.StartStewardPhilosophy();
                return mgr.ActiveStewardPhilosophyTask != null || cmd.Reject("the steward could not start");
            }
        }

        /// <summary>
        /// The steward brews coffee or tea (a LiquidType index) in the galley and brings the Captain a mugful
        /// (docs/Galley.md). The steward says it's coming, or why it can't be made.
        /// </summary>
        internal static bool StewardBrew(CommandSource source, int liquid)
        {
            using (var cmd = Begin(source, "steward.brew", StewardOrderDialog.ItemName(liquid)))
            {
                string result = StewardOrderDialog.Order(null, liquid, source);
                return result == "ordered" || cmd.Reject(StewardOrderDialog.MissingText(result));
            }
        }

        /// <summary>Cancel any task on the board (the Work Requests window's X).</summary>
        internal static bool CancelTask(CommandSource source, CrewTask task)
        {
            using (var cmd = Begin(source, "task.cancel", task?.Label))
            {
                if (task == null || task.Status == CrewTaskStatus.Finished) return cmd.Reject("already finished");
                task.Board.Cancel(task, "cancelled by " + source);
                return true;
            }
        }

        // ------------------------------------------------------------------ autopilot

        private static Autopilot Ap => Autopilot.Instance;

        /// <summary>Hold a heading; <paramref name="heading"/> in the autopilot's convention (see Autopilot.GetCompassHeading).</summary>
        internal static bool SetHeading(CommandSource source, float heading) => BringRoundTo(source, heading, HeadingManoeuvre.None);

        /// <summary>The same, coming round to it as <paramref name="manoeuvre"/> says whatever the Changing Tack policy.</summary>
        internal static bool BringRoundTo(CommandSource source, float heading, HeadingManoeuvre manoeuvre)
        {
            string order = Format(PilotController.Normalize(heading + 90f));
            using (Begin(source, "autopilot.heading", manoeuvre == HeadingManoeuvre.None ? order : order + " (" + manoeuvre.ToString().ToLowerInvariant() + ")"))
            {
                Ap.OrderHeading(heading, manoeuvre);
                Ap.PublishOrderIfChanged();
                return true;
            }
        }

        internal static bool AdjustHeading(CommandSource source, float delta)
        {
            using (var cmd = Begin(source, "autopilot.adjust_heading", Signed(delta)))
            {
                if (!Ap.hasPlayerSelection) return cmd.Reject("no order to adjust");
                Ap.AdjustPlayerTarget(delta);
                Ap.PublishOrderIfChanged();
                return true;
            }
        }

        /// <summary>Hold an apparent wind angle off the bow (negative: wind on the port side).</summary>
        internal static bool SetWindAngle(CommandSource source, float angle)
        {
            using (Begin(source, "autopilot.wind_angle", Signed(angle)))
            {
                Ap.SetWindAngleTarget(angle);
                Ap.PublishOrderIfChanged();
                return true;
            }
        }

        internal static bool AdjustWindAngle(CommandSource source, float delta)
        {
            using (var cmd = Begin(source, "autopilot.adjust_wind_angle", Signed(delta)))
            {
                if (!Ap.holdWindAngle) return cmd.Reject("not holding a wind angle");
                Ap.AdjustWindAngleMagnitude(delta);
                Ap.PublishOrderIfChanged();
                return true;
            }
        }

        internal static bool ClearOrder(CommandSource source)
        {
            using (Begin(source, "autopilot.clear"))
            {
                Ap.ResetPilotingOrder();
                Ap.PublishOrderIfChanged();
                return true;
            }
        }

        internal static bool EngageAutopilot(CommandSource source)
        {
            using (var cmd = Begin(source, "autopilot.engage"))
            {
                if (!Ap.hasPlayerSelection) return cmd.Reject("no heading ordered");
                if (Ap.steeringWheel == null) return cmd.Reject("no helm found");
                if (VirtualCrewManager.Instance.Pilot == null) return cmd.Reject("no pilot in the crew");
                Ap.Engage();
                return true;
            }
        }

        /// <summary>The pilot takes the wheel the Captain let go of (Captain Response) and holds the heading she is on.</summary>
        internal static bool TakeHelmBack(CommandSource source)
        {
            float heading = Ap.GetCurrentHeading();
            using (Begin(source, "autopilot.take_back", Format(PilotController.Normalize(heading + 90f))))
            {
                // One AutopilotOrderChanged for both, which the pilot answers ("steady on ...").
                Ap.OrderHeading(heading, HeadingManoeuvre.None, captains: false);
                Ap.Engage();
                return true;
            }
        }

        internal static bool DisengageAutopilot(CommandSource source)
        {
            using (var cmd = Begin(source, "autopilot.disengage"))
            {
                if (!Ap.autopilotEngaged) return cmd.Reject("autopilot is not engaged");
                Ap.Disengage();
                return true;
            }
        }

        /// <summary>Make for an island; with <paramref name="dock"/>, dock there before handing command back.</summary>
        internal static bool SetDestination(CommandSource source, string key, string name, float latitude, float longitude, DockingGoal? dock = null)
        {
            using (var cmd = Begin(source, "autopilot.destination", name + (dock == null ? "" : ", docking: " + dock)))
            {
                // First, since she may be as near already as the autopilot goes by itself.
                var docking = CrewRuntime.Current?.Docking;
                docking?.Give(key, name, dock);
                if (!Ap.SetDestination(key, name, latitude, longitude))
                {
                    docking?.Give(null, null, null);
                    return cmd.Reject("could not plot a course to " + name);
                }
                Ap.PublishOrderIfChanged();
                return true;
            }
        }

        /// <summary>Make for the land the lookout is tracking, whatever they see afterwards; <paramref name="name"/> is what to call it.</summary>
        internal static bool SetDestinationMark(CommandSource source, string key, string name)
        {
            using (var cmd = Begin(source, "autopilot.destination_mark", name))
            {
                CrewRuntime.Current?.Docking?.Give(null, null, null);
                if (!Ap.SetDestinationMark(key, name))
                    return cmd.Reject("could not steer for " + name);
                Ap.PublishOrderIfChanged();
                return true;
            }
        }

        internal static bool ClearDestination(CommandSource source)
        {
            using (var cmd = Begin(source, "autopilot.clear_destination"))
            {
                if (!Ap.HasDestination) return cmd.Reject("no destination set");
                Ap.ClearDestination();
                Ap.PublishOrderIfChanged();
                return true;
            }
        }

        private static string Format(float degrees) => degrees.ToString("000.0", System.Globalization.CultureInfo.InvariantCulture);
        private static string Signed(float degrees) => degrees.ToString("+0.#;-0.#;0", System.Globalization.CultureInfo.InvariantCulture);
    }
}
