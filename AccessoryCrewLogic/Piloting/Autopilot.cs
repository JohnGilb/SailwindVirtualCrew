using System.Collections.Generic;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The autopilot: finds the helm, keeps the pilot task in step with the order, steers with the heading
    /// controller (heading, wind angle or destination orders), hands over at shift changes and saves its order.
    /// Moved out of PilotingWindow, which is now a view over it; this runs whether or not the window exists.
    /// </summary>
    internal sealed class Autopilot
    {
        internal static Autopilot Instance => CrewRuntime.Current?.Autopilot;

        public PilotingSaveData GetPilotingSaveData()
        {
            return new PilotingSaveData
            {
                autopilotEngaged = autopilotEngaged,
                hasPlayerSelection = hasPlayerSelection,
                holdWindAngle = holdWindAngle,
                playerSelectedHeading = playerSelectedHeading,
                playerSelectedWindAngle = playerSelectedWindAngle,
                holdDestination = holdDestination,
                destinationKey = destinationKey,
                destinationName = destinationName,
                destinationLatitude = destinationLatitude,
                destinationLongitude = destinationLongitude,
                destinationAwaitingPilot = holdDestination && destinationAwaitingPilot,
                destinationIsMark = holdDestination && destinationIsMark,
                docking = holdDestination ? DockingOrder.Current?.Saved : null,
                leaving = PutToSeaOrder.Current?.Saved,
                pilotCrewId = VirtualCrewManager.Instance.ActivePilotTask?.AssignedCrewman?.Id,
                windResponseArmed = windResponseArmed,
                closeToWindUntil = _closeOrder.Until ?? 0,
                manoeuvre = (int)_manoeuvre,
                manoeuvreSide = _manoeuvreSide
            };
        }

        public void RestorePilotingSaveData(PilotingSaveData data)
        {
            restoredPilotPending = false;
            restoredPilotCrewId = null;

            _dockingHeading = null;
            Tacking?.Abandon("a game was loaded");
            _heldHelm = null;
            DockingOrder.Current?.Restore(data?.destinationKey, data?.destinationName, data != null && data.holdDestination ? data.docking : null);
            PutToSeaOrder.Current?.Restore(data?.leaving);
            if (data == null || !data.hasPlayerSelection)
            {
                ResetPilotingOrder();
                return;
            }

            // The pilot task itself isn't saved; put the same pilot back on the helm once the helm is found.
            restoredPilotPending = data.autopilotEngaged || !string.IsNullOrEmpty(data.pilotCrewId);
            restoredPilotCrewId = data.pilotCrewId;

            playerSelectedHeading = PilotController.Normalize(data.playerSelectedHeading);
            playerSelectedWindAngle = Mathf.Clamp(data.playerSelectedWindAngle, -179f, 179f);
            hasPlayerSelection = true;
            holdWindAngle = data.holdWindAngle && !data.holdDestination;
            holdDestination = data.holdDestination;
            destinationKey = data.destinationKey;
            _markOffset = null;
            destinationAvoiding = null;
            _avoidSide = 0;
            destinationName = data.destinationName;
            destinationLatitude = data.destinationLatitude;
            destinationLongitude = data.destinationLongitude;
            destinationBeating = false;
            destinationSighted = false;
            destinationAwaitingPilot = holdDestination && data.destinationAwaitingPilot;
            destinationIsMark = holdDestination && data.destinationIsMark;
            nextDestinationEvalTime = 0f;
            autopilotEngaged = data.autopilotEngaged;
            ClearWindResponse();
            windResponseArmed = !holdWindAngle && !holdDestination && data.windResponseArmed;
            if (!holdDestination)
                _closeOrder.Restore(data.closeToWindUntil);
            if (!holdDestination && data.manoeuvreSide != 0)
            {
                _manoeuvre = (HeadingManoeuvre)data.manoeuvre;
                _manoeuvreSide = data.manoeuvreSide > 0 ? 1 : -1;
            }
            restoredOrderPending = true;
            restoredAutopilotPending = autopilotEngaged;
            pilotHeadingError = ComputePilotError();

            if (holdDestination)
                UpdateDestinationTarget(updateOnly: false);
            else if (holdWindAngle)
                UpdateWindAngleTarget(updateOnly: false);
            else
                AimHeadingOrder(updateOnly: false);
        }

        internal readonly PilotController controller = new PilotController();

        // Helm components
        internal GPButtonSteeringWheel steeringWheel;

        // The wheel's private lock flag: while set, the game stops pulling the wheel back toward the rudder and
        // takes currentInput as the helm order. Set directly, since the game's own Lock/Unlock play a sound and log.
        private static readonly AccessTools.FieldRef<GPButtonSteeringWheel, bool> WheelHeld =
            AccessTools.FieldRefAccess<GPButtonSteeringWheel, bool>("locked");
        internal bool  autopilotEngaged   = false;
        internal float helmSearchCooldown = 0f;
        internal PilotTask observedPilotTask;

        // Player order vs pilot's best attempt
        internal float playerSelectedHeading;
        internal float playerSelectedWindAngle;
        internal float pilotHeadingError;
        internal bool  hasPlayerSelection = false;
        internal bool  holdWindAngle = false;
        internal bool  restoredOrderPending = false;
        internal bool  restoredAutopilotPending = false;
        internal bool  restoredPilotPending = false;
        internal string restoredPilotCrewId;
        internal Transform headingBoat;
        internal bool hasFilteredHeading = false;
        internal float filteredHeading = 0f;
        internal int headingFrame = -1;
        internal float cachedHeading = 0f;

        // Destination order from the First Officer: the pilot re-aims at a plotted island
        // every few seconds, bearing off the wind when the island lies dead to windward.
        internal bool   holdDestination = false;
        internal string destinationKey;
        internal string destinationName;
        internal float  destinationLatitude;
        internal float  destinationLongitude;
        // The destination is the land the lookout was tracking when it was ordered (LookoutMark), not a plotted island:
        // it has no charted position (latitude and longitude are 0), and the pilot steers for the land itself.
        internal bool   destinationIsMark = false;
        /// <summary>The mark she steers for, from its island's transform: fixed when first steered for, so another piece
        /// of scattered land coming into sight doesn't turn her. Not saved; worked out again after a load.</summary>
        private Vector3? _markOffset;
        internal bool   destinationBeating = false;
        // True while the Lookout has the island in sight and is calling its live position.
        internal bool   destinationSighted = false;
        // True while the destination stands with nobody at the helm: the next pilot posted engages and steers for it.
        internal bool   destinationAwaitingPilot = false;
        internal float  nextDestinationEvalTime = 0f;
        internal const float DestinationEvalIntervalSeconds = 5f;
        // Roughly 900 m in globe degrees (world units / 9000); close enough to hand back to the player.
        internal const float DestinationArrivalDegrees = 0.1f;
        // A course change this big while steering for a destination is announced (AutopilotRerouted).
        internal const float RerouteAnnounceDegrees = 20f;
        // Matches WindAngleUtils: an apparent wind under 10 degrees off the bow is "Ahead".
        internal const float AheadWindAngleDegrees = 10f;
        // Steering for a destination, the pilot never points closer than this to the apparent wind: an island
        // nearer the wind than this is beaten for at this angle. Closer, and the ship stalls into irons. The Pilot's
        // Wind Response policy sets it, in compass points (3, 33.75 degrees, when it ignores the wind).
        internal static float DestinationMinWindAngleDegrees =>
            VirtualCrewManager.Instance?.Settings.Pilot.ClosestWindDegrees
            ?? PilotSettings.DefaultClosestWindPoints * FirstOfficerSettings.DegreesPerPoint;
        // Beating, the island must lie this far past the limit across the wind before the pilot changes tack for it.
        internal const float TackHysteresisDegrees = FirstOfficerSettings.DegreesPerPoint;
        // The First Officer's Changing Tack policy: wear (the long way round) rather than tack.
        internal static bool DestinationWear => VirtualCrewManager.Instance?.Settings.FirstOfficer.DestinationWear ?? false;
        // True while wearing: running off downwind before the turn up onto the new tack.
        internal bool destinationWearing = false;
        // Which of the Navigator's positions the course was last worked from, to log the change.
        private bool _steeringByReckoning;
        internal const float WearEvalIntervalSeconds = 1f;
        // The charted land she is keeping clear of on the way, or null; and the side of the destination she turned to for it
        // (1 right, -1 left), which she keeps to while it stands in the way and for a while after (game seconds): beating
        // round it, one tack may look clear for a moment.
        internal string destinationAvoiding;
        private int _avoidSide;
        private float _avoidSideUntil;
        private const float AvoidSideSeconds = 300f;
        // Once the pilot orders a tack or wear, they see it through for this long (game seconds): no turning back
        // half-way because the island's bearing wavered, and no changing back once across.
        internal const float TackCommitSeconds = 60f;
        private int _tackCommitSide;
        private float _tackCommitUntil = float.NegativeInfinity;

        // The Pilot's Wind Response policy, for heading orders: when the wind heads her, the pilot keeps her this many
        // points off it (0 ignores the wind). Only a heading that has stood clear of the limit is defended, so the
        // Captain may still order her up into the wind, for as long as the pilot puts up with it (CloseWindOrder).
        internal static int WindResponsePoints => VirtualCrewManager.Instance?.Settings.Pilot.WindResponsePoints ?? 0;
        // The heading order has stood clear of the limit since it was given.
        internal bool windResponseArmed = false;
        // The pilot is off the ordered heading because of the wind (beating, tacking or wearing back to it).
        internal bool windResponseActive = false;
        internal float nextWindResponseEvalTime = 0f;
        internal const float WindResponseEvalIntervalSeconds = 2f;
        // The course the wind response last steered, for announcing its own course changes.
        private float _windResponseHeading;

        // Compass circle

        // PID values
        internal float kp = 0.1f;
        internal float ki = 0.0f;
        internal float kd = 0.05f;
        internal const float HeadingFilterSeconds = 0.25f;

        /// <summary>Runs every frame whether or not any window is shown (CrewRuntime system "Autopilot").</summary>
        internal void Tick()
        {
            _steeredThisFrame = false;
            TickSteering();
            if (!_steeredThisFrame)
            {
                TickDrowsiness(null, 0f);
                helmBalance.Reset();
                ForgetTack();
            }
            CrewNavigationCoordinator.Instance?.SetPilotHandsOnWheel(VirtualCrewManager.Instance.ActivePilotTask, autopilotEngaged);
            PublishOrderIfChanged();
        }

        // ------------------------------------------------------------------ the drowsy pilot

        /// <summary>An exhausted pilot left at the helm nods off now and then (see <see cref="PilotDrowsiness"/>).</summary>
        internal readonly PilotDrowsiness drowsiness = new PilotDrowsiness();
        private bool _steeredThisFrame;

        /// <summary>
        /// The hour's average rudder while the pilot holds one course, for the weather/lee helm report
        /// (look.pilot.helm). Forgotten whenever no crew pilot steers a frame.
        /// </summary>
        internal readonly HelmBalanceTracker helmBalance = new HelmBalanceTracker();
        private string _drowsyPilotId;

        /// <summary>The exhausted pilot steering now, whose microsleeps the Captain can poke them out of; else null.</summary>
        internal Crewman DrowsyPilot =>
            drowsiness.Active ? VirtualCrewManager.Instance?.ActivePilotTask?.AssignedCrewman : null;

        /// <summary>02:00 to 06:00 local time, when microsleeps come more often.</summary>
        internal static bool SmallHours => Sun.sun != null && Sun.sun.localTime >= 2f && Sun.sun.localTime < 6f;

        /// <summary>
        /// Advances the pilot's drowsiness with this frame's controller <paramref name="command"/> (<paramref name="pilot"/>
        /// null when nobody is steering) and returns the command for the wheel: the sagging one while they're asleep.
        /// </summary>
        private float TickDrowsiness(Crewman pilot, float command)
        {
            bool active = pilot != null && pilot.IsExhausted;
            if (active && _drowsyPilotId != pilot.Id)
                drowsiness.Reset();
            _drowsyPilotId = active ? pilot.Id : null;

            var ev = drowsiness.Tick(Time.deltaTime, active, SmallHours, command);
            controller.GainScaleP = drowsiness.GainScaleP;
            controller.GainScaleD = drowsiness.GainScaleD;
            if (ev != DrowseEvent.None && pilot != null)
            {
                CrewDebugLog.Info("Autopilot", "Drowsy pilot " + pilot.Name + ": " + ev
                    + (ev == DrowseEvent.FellAsleep ? " for " + drowsiness.PhaseLeft.ToString("0.0") + " s, wheel sagging to " + drowsiness.Slump.ToString("0.00") : "")
                    + (ev == DrowseEvent.Steadied ? ", next in " + drowsiness.NextSleepIn.ToString("0") + " s" : ""));
                HelmDrowsiness.On(pilot, ev);
            }
            return drowsiness.Asleep ? Mathf.Clamp(drowsiness.Command, -1f, 1f) : command;
        }

        /// <summary>
        /// The Captain pokes the drowsy pilot: awake now, steering normally, and no microsleep for a minute. Returns
        /// the phase they were in (Inactive when there's no drowsy pilot to poke).
        /// </summary>
        internal PilotDrowsiness.Phase PokePilot()
        {
            var was = drowsiness.Poke(SmallHours);
            controller.GainScaleP = drowsiness.GainScaleP;
            controller.GainScaleD = drowsiness.GainScaleD;
            if (was != PilotDrowsiness.Phase.Inactive)
                CrewDebugLog.Info("Autopilot", "Captain poked the drowsy pilot (" + was + "); next microsleep in "
                    + drowsiness.NextSleepIn.ToString("0") + " s");
            return was;
        }

        // ------------------------------------------------------------------ player commands (CrewCommands)

        internal bool CanEngage => hasPlayerSelection && steeringWheel != null && VirtualCrewManager.Instance.Pilot != null;

        internal void Engage()
        {
            // Taken up now: the time the pilot puts up with an order too near the wind counts from here.
            if (!autopilotEngaged && _closeOrder.Standing)
                _closeOrder.Begin(CrewReactions.GameHoursNow);
            autopilotEngaged = true;
            PublishOrderIfChanged();
        }

        internal void Disengage()
        {
            ReleaseWheel();
            autopilotEngaged = false;
            // Ordered off: a destination left standing without a pilot no longer engages the next one.
            destinationAwaitingPilot = false;
            _captain.Forget();
            PublishOrderIfChanged();
        }

        // ------------------------------------------------------------------ order events

        private string _publishedMode;
        private string _publishedManoeuvre;
        private double _publishedValue;
        private string _publishedDestination;
        private string _publishedDestinationKey;
        private bool _publishedEngaged;

        internal string OrderMode => holdDestination ? "destination" : SteeredOut ? "departure" : holdWindAngle ? "wind" : hasPlayerSelection ? "heading" : "none";

        /// <summary>Publishes AutopilotOrderChanged when the order or engagement differs from the last one published,
        /// whoever changed it (a command, the pilot leaving, the player grabbing the wheel).</summary>
        internal void PublishOrderIfChanged()
        {
            string mode = OrderMode;
            // Headings as compass bearings (the controller's convention is 90 degrees off; see GetCompassHeading).
            double value = mode == "wind" ? playerSelectedWindAngle : mode == "heading" ? PilotController.Normalize(playerSelectedHeading + 90f) : 0;
            string destination = mode == "destination" ? destinationName : null;
            string destinationKeyNow = mode == "destination" ? destinationKey : null;
            // The end of a manoeuvre is no news; the start of one is, though the order's value may be the same.
            string manoeuvre = _manoeuvre == HeadingManoeuvre.None ? null : _manoeuvre.ToString().ToLowerInvariant();
            // An order too near the wind is remarked on once the pilot is steering it, even if it is the same as before.
            var close = autopilotEngaged ? _closeNews : null;
            if (close == null && (manoeuvre == null || manoeuvre == _publishedManoeuvre) && mode == _publishedMode && System.Math.Abs(value - _publishedValue) < 0.05 && destination == _publishedDestination
                && destinationKeyNow == _publishedDestinationKey
                && autopilotEngaged == _publishedEngaged)
                return;
            _publishedMode = mode;
            _publishedManoeuvre = manoeuvre;
            _publishedValue = value;
            _publishedDestination = destination;
            _publishedDestinationKey = destinationKeyNow;
            _publishedEngaged = autopilotEngaged;
            if (autopilotEngaged)
                _closeNews = null;
            string cause = autopilotEngaged ? null : _disengageCause;
            _disengageCause = null;
            CrewRuntime.Publish(new AutopilotOrderChanged { Mode = mode, Value = System.Math.Round(value, 1), Destination = destination, DestinationKey = destination != null ? destinationKey : null, Engaged = autopilotEngaged, Manoeuvre = manoeuvre, Cause = cause, CloseToWind = close?.How, PointsCloser = close?.PointsCloser ?? 0 });
        }

        // Why the autopilot let go, for the next AutopilotOrderChanged: "player_wheel" when the Captain took the wheel,
        // "shipyard" when the boat went into a shipyard berth.
        private string _disengageCause;

        private void TickSteering()
        {
            SyncActivePilotTask();

            // A wheel stops being the helm when the shipyard swaps it for another (the brig's two helm options) or
            // the crew move to another of the player's boats. Let it go so the search below finds the new one.
            if (steeringWheel != null && !IsWheelOnActiveBoat(steeringWheel))
                DropWheel();

            // Helm search runs regardless of window visibility.
            helmSearchCooldown -= Time.deltaTime;
            if (steeringWheel == null && helmSearchCooldown <= 0f)
            {
                FindHelmComponents();
                helmSearchCooldown = 2f;
            }

            if (restoredPilotPending && steeringWheel != null)
                RestorePilotAssignment();

            TickCaptainAtHelm();

            if (!autopilotEngaged)
            {
                // However the autopilot let go, the player (or nobody) gets the game's own rudder back.
                _helmHeldBy = null;
                RestoreRudderSpring();
                return;
            }

            if (steeringWheel == null)
            {
                if (restoredAutopilotPending)
                    return;

                autopilotEngaged = false;
                return;
            }

            // Only an assigned pilot may steer. Without one (e.g. just after loading a save) the helm
            // would keep turning while the window shows no pilot and the pilot is free to go to sleep.
            if (VirtualCrewManager.Instance.ActivePilotTask == null)
            {
                if (restoredPilotPending)
                    return;

                ReleaseWheel();
                autopilotEngaged = false;
                return;
            }

            restoredAutopilotPending = false;

            // In the shipyard the boat is held still in the edit berth, so the pilot would put the helm hard over
            // chasing a heading it can never reach. Switching the rudder option then rebuilds the hinge around that
            // deflection, and the rudder stays off centre for good (see RudderOptionSwitchPatches).
            if (GameState.currentShipyard != null)
            {
                ReleaseWheel();
                RudderOptionSwitchPatches.Centre(steeringWheel.attachedRudder ? steeringWheel.attachedRudder.GetComponent<Rudder>() : null);
                autopilotEngaged = false;
                _disengageCause = "shipyard";
                return;
            }

            if (holdWindAngle)
                UpdateWindAngleTarget(updateOnly: true);

            if (holdDestination && Time.time >= nextDestinationEvalTime)
                UpdateDestinationTarget(updateOnly: true);

            if (!holdDestination && !holdWindAngle && hasPlayerSelection && !SteeredOut && Time.time >= nextWindResponseEvalTime)
                AimHeadingOrder(updateOnly: true);

            if (!controller.TargetHeading.HasValue)
            {
                autopilotEngaged = false;
                return;
            }

            // Disengage if the player grabs the wheel.
            if (steeringWheel.IsCliked() || steeringWheel.IsStickyClicked())
            {
                ReleaseWheel();
                autopilotEngaged = false;
                _disengageCause = "player_wheel";
                return;
            }

            // Another mod holds the helm (docs/CrewApi.md, Control holds): the pilot lets go and stands by, still
            // engaged, and takes it again when the hold ends.
            if (HelmHeld())
            {
                ReleaseWheel();
                return;
            }

            ConsiderTack();
            ApplyStiffRudder();

            // Turn rate straight from the ship's rigidbody (deg/s, positive = heading increasing) rather than
            // differencing headings, which adds lag and frame-step noise.
            float? headingRate = shipRigidbody != null ? shipRigidbody.angularVelocity.y * Mathf.Rad2Deg : (float?)null;

            // Going astern the rudder works the other way: the pilot reverses the wheel.
            if (controller.UpdateSternway(GetForwardSpeed()))
                CrewDebugLog.Info("Autopilot", controller.Astern
                    ? "Ship has sternway; pilot reverses the helm."
                    : "Ship has headway again; pilot steers normally.");

            float output  = controller.Tick(GetCurrentHeading(), Time.deltaTime, headingRate);
            float command = Mathf.Clamp(output, -1f, 1f);
            _steeredThisFrame = true;
            _lastHelm = controller.TargetHeading;
            SampleHelmBalance(command);
            command = TickDrowsiness(VirtualCrewManager.Instance.ActivePilotTask.AssignedCrewman, command);

            WheelHeld(steeringWheel) = true;

            // The command is a share of the rudder's full travel; the wheel turns gearRatio degrees per rudder degree.
            float rudderDegrees = command * steeringWheel.attachedRudder.limits.max;
            steeringWheel.currentInput = rudderDegrees * steeringWheel.gearRatio;
        }

        /// <summary>
        /// Feeds the helm balance with this frame's rudder (the controller's, before any drowsy sag). A positive
        /// command turns the heading down (the controller's error is current minus target), so with the wind on the
        /// starboard side (a positive apparent angle) it turns the bow away from the wind. Head to wind there is no
        /// weather side, so those frames are left out.
        /// </summary>
        private void SampleHelmBalance(float command)
        {
            float wind = GetApparentWindAngle();
            // Astern the rudder's sign means the opposite, and weather helm says nothing: leave those frames out.
            if (Mathf.Abs(wind) < 10f || !controller.TargetHeading.HasValue || controller.Astern)
                return;
            float rudderDegrees = command * steeringWheel.attachedRudder.limits.max;
            float bearAway = rudderDegrees * Mathf.Sign(wind);
            helmBalance.Sample(CrewReactions.GameHoursNow, controller.TargetHeading.Value, bearAway);
        }

        private readonly CaptainAtHelm _captain = new CaptainAtHelm();

        /// <summary>
        /// The pilot steps back from the wheel to their rest spot while the Captain steers, and returns to it once the
        /// Captain has let go for a moment or orders the autopilot on again. Under the Captain Response policy they then
        /// take the wheel (<see cref="TakeHelmBack"/>), else they stand by it until told to resume. A wheel the Captain left
        /// locked (right click) stays the Captain's: they are holding a turn.
        /// </summary>
        private void TickCaptainAtHelm()
        {
            var task = VirtualCrewManager.Instance.ActivePilotTask;
            if (task == null || steeringWheel == null)
            {
                _captain.Forget();
                return;
            }

            bool holding = steeringWheel.IsCliked() || steeringWheel.IsStickyClicked();
            // Steering, the pilot holds the wheel by the game's lock too: only without them is it the Captain's.
            bool locked = !autopilotEngaged && WheelHeld(steeringWheel);
            if (_captain.Tick(holding, locked, Time.time))
                TakeHelmBack();

            bool captainHasHelm = holding
                || (!autopilotEngaged && _captain.Steering)
                || _helmHeldBy != null;
            CrewNavigationCoordinator.Instance?.SetPilotStandAside(task, captainHasHelm);
        }

        /// <summary>
        /// The Captain has let go of the wheel: the pilot takes it, for the heading the ship is on or what the Captain ordered
        /// while steering. Not while there is nothing to steer for (moored, at anchor, in a shipyard), or when someone else
        /// sees to the helm.
        /// </summary>
        private void TakeHelmBack()
        {
            var manager = VirtualCrewManager.Instance;
            if (autopilotEngaged || !manager.Settings.Pilot.TakesHelmBack)
                return;
            string why = GameState.currentlyLoading || GameState.currentShipyard != null ? "in a shipyard or loading"
                : _helmHeldBy != null ? "another mod has the helm"
                : KedgeOperation.Current != null && !KedgeOperation.Current.Over ? "kedging"
                : PutToSeaOrder.Current?.Active ?? false ? "putting to sea"
                : VirtualCrewManager.IsCurrentBoatMooredOrAnchored() ? "moored or at anchor"
                : null;
            if (why != null)
            {
                CrewDebugLog.Debug("Piloting", "The Captain let go of the wheel; the pilot leaves it: " + why + ".");
                return;
            }
            CrewDebugLog.Info("Piloting", "The Captain let go of the wheel; the pilot takes it"
                + (_captain.Ordered && hasPlayerSelection ? " and follows the order given meanwhile." : " and holds her present heading."));
            var source = CommandSource.Crew("pilot");
            if (_captain.Ordered && hasPlayerSelection)
                CrewCommands.EngageAutopilot(source);
            else
                CrewCommands.TakeHelmBack(source);
        }

        private string _helmHeldBy;

        /// <summary>Whether a mod's block on the helm keeps the pilot off it; logs when that starts and ends.</summary>
        private bool HelmHeld()
        {
            var hold = Api.CrewControls.BlockerFor(Api.ControlKey.Helm, CommandSource.Crew("pilot"));
            string by = hold?.HolderId;
            if (by != _helmHeldBy)
            {
                CrewDebugLog.Info("Autopilot", by != null
                    ? "Pilot stands by: " + Api.CrewControls.Describe(hold) + "."
                    : "The helm is free again (" + _helmHeldBy + "); the pilot takes it.");
                _helmHeldBy = by;
            }
            return by != null;
        }

        internal void FindHelmComponents()
        {
            var worldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!worldBoat) return;

            var rudder = worldBoat.GetComponentInChildren<Rudder>();
            if (rudder == null) return;
            // Only this boat's live wheels: a refit leaves the other helm option in place, switched off.
            foreach (var wheel in worldBoat.GetComponentsInChildren<GPButtonSteeringWheel>())
            {
                if (!wheel.attachedRudder || wheel.attachedRudder.GetComponent<Rudder>() != rudder) continue;
                steeringWheel = wheel;
                shipRigidbody = rudder.shipRigidbody;
                return;
            }
        }

        private static bool IsWheelOnActiveBoat(GPButtonSteeringWheel wheel)
        {
            if (!wheel || !wheel.gameObject.activeInHierarchy)
                return false;
            var worldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
            // No active boat (between loads): keep the wheel rather than churn.
            return !worldBoat || wheel.transform.IsChildOf(worldBoat);
        }

        /// <summary>Lets go of a wheel that is no longer the helm and searches again at once.</summary>
        private void DropWheel()
        {
            ReleaseWheel();
            steeringWheel = null;
            shipRigidbody = null;
            helmSearchCooldown = 0f;
        }

        internal void RestorePilotAssignment()
        {
            restoredPilotPending = false;
            var manager = VirtualCrewManager.Instance;
            if (manager.ActivePilotTask == null)
            {
                // Saves from before pilotCrewId was stored fall back to the freshest pilot.
                var pilot = !string.IsNullOrEmpty(restoredPilotCrewId)
                    ? manager.Crew.Find(c => c.Id == restoredPilotCrewId)
                    : manager.FreshestCrewman(ShipRole.Pilot);
                manager.StartPilot(pilot);
            }
            restoredPilotCrewId = null;

            if (manager.ActivePilotTask != null)
                return;

            // Pilot is gone, exhausted or asleep. A First Officer's destination stands for the next pilot posted;
            // any other restored order is dropped rather than steered unmanned.
            if (holdDestination && manager.HasFirstOfficer)
            {
                ReleaseWheel();
                autopilotEngaged = false;
                restoredAutopilotPending = false;
                destinationAwaitingPilot = true;
                return;
            }
            ResetPilotingOrder();
        }

        /// <summary>
        /// Keeps the rudder amidships with nobody steering, while she is hauled on her anchor (KedgeOperation): call every
        /// frame, then ReleaseWheel. False once the Captain takes the wheel or the autopilot is engaged: they have it then.
        /// </summary>
        internal bool HoldAmidships()
        {
            if (steeringWheel == null || autopilotEngaged)
                return false;
            if (steeringWheel.IsCliked() || steeringWheel.IsStickyClicked())
            {
                ReleaseWheel();
                return false;
            }
            WheelHeld(steeringWheel) = true;
            steeringWheel.currentInput = Mathf.MoveTowards(steeringWheel.currentInput, 0f, WheelReturnRate * Time.deltaTime);
            return true;
        }

        // Degrees of wheel a second.
        private const float WheelReturnRate = 180f;

        internal void ReleaseWheel()
        {
            RestoreRudderSpring();
            if (steeringWheel != null)
                WheelHeld(steeringWheel) = false;
        }

        // ------------------------------------------------------------------ crew helm dynamics
        // While a crew pilot steers, the rudder hinge is made stiff. The game's spring (50, damper 10 on a 1 kg
        // rudder) makes the rudder swing after the wheel, about 0.22 s behind, which cancelled the controller's
        // damping. The game's values come back whenever the autopilot lets go (player at the wheel, nobody at
        // the helm) and at teardown.
        internal const float StiffRudderSpring = 10000f;
        internal const float StiffRudderDamper = 200f;
        internal Rigidbody shipRigidbody;
        private HingeJoint stiffenedHinge;
        private float originalSpring, originalDamper;

        /// <summary>
        /// The ship's speed along her bow (m/s, negative = sternway), as the rudder itself reckons it: the game's
        /// Rudder flips its turning moment on the sign of this same value.
        /// </summary>
        private float GetForwardSpeed()
        {
            HingeJoint hinge = steeringWheel != null ? steeringWheel.attachedRudder : null;
            Rudder rudder = hinge != null ? hinge.GetComponent<Rudder>() : null;
            if (rudder != null)
                return rudder.shipForwardVelocity;
            if (shipRigidbody != null)
                return shipRigidbody.transform.InverseTransformDirection(shipRigidbody.velocity).z;
            return 0f;
        }

        internal float ForwardSpeed => GetForwardSpeed();

        /// <summary>The docking rules are giving the pilot their heading.</summary>
        internal bool DockingSteers => _dockingHeading.HasValue;

        private void ApplyStiffRudder()
        {
            HingeJoint hinge = steeringWheel != null ? steeringWheel.attachedRudder : null;
            if (hinge == null) return;
            if (stiffenedHinge != hinge)
            {
                RestoreRudderSpring();
                stiffenedHinge = hinge;
                Vector2 own = RudderSprings.Of(hinge);
                originalSpring = own.x;
                originalDamper = own.y;
            }
            JointSpring spring = hinge.spring;
            if (spring.spring == StiffRudderSpring && spring.damper == StiffRudderDamper) return;
            spring.spring = StiffRudderSpring;
            spring.damper = StiffRudderDamper;
            hinge.spring = spring;
        }

        /// <summary>Puts the game's own rudder spring back if a crew pilot stiffened it. Safe to call any time.</summary>
        internal void RestoreRudderSpring()
        {
            if (stiffenedHinge == null) return;
            JointSpring spring = stiffenedHinge.spring;
            spring.spring = originalSpring;
            spring.damper = originalDamper;
            stiffenedHinge.spring = spring;
            stiffenedHinge = null;
        }

        internal void SyncActivePilotTask()
        {
            var manager = VirtualCrewManager.Instance;
            PilotTask activePilotTask = manager.ActivePilotTask;
            if (observedPilotTask == activePilotTask)
                return;

            observedPilotTask = activePilotTask;
            // A handover keeps the order whether or not the autopilot is engaged; engagement itself is left as it was.
            bool preserveOrder = manager.ShouldPreservePilotOrderForShiftHandoff(activePilotTask)
                && hasPlayerSelection;
            if (!preserveOrder && restoredOrderPending && hasPlayerSelection && activePilotTask != null)
                preserveOrder = true;
            restoredOrderPending = false;
            manager.ClearPilotShiftHandoff(activePilotTask);

            // The First Officer's destination outlasts the pilot who was steering for it: a pilot stood down
            // (asleep, exhausted, dismissed) leaves the order standing, and the next one posted takes it up.
            bool keepDestination = holdDestination && manager.HasFirstOfficer
                && (autopilotEngaged || destinationAwaitingPilot);

            if (activePilotTask == null && keepDestination)
            {
                if (!destinationAwaitingPilot)
                    CrewDebugLog.Info("Autopilot", "Pilot stood down; holding destination '" + destinationName + "' for the next pilot.");
                ReleaseWheel();
                autopilotEngaged = false;
                restoredAutopilotPending = false;
                destinationAwaitingPilot = true;
                _disengageCause = "no_pilot";
                return;
            }

            if (activePilotTask != null && keepDestination)
            {
                bool resume = destinationAwaitingPilot;
                destinationAwaitingPilot = false;
                RetargetPilotOrderForNewPilot();
                if (resume && holdDestination)
                {
                    CrewDebugLog.Info("Autopilot", activePilotTask.AssignedCrewman?.Name + " takes the helm for '" + destinationName + "'.");
                    autopilotEngaged = true;
                    // The helm may not be found yet (just loaded, a refit): wait for it rather than let go.
                    restoredAutopilotPending = steeringWheel == null;
                }
                return;
            }

            destinationAwaitingPilot = false;

            if (preserveOrder)
            {
                RetargetPilotOrderForNewPilot();
                return;
            }

            ResetPilotingOrder();
        }

        internal void RetargetPilotOrderForNewPilot()
        {
            pilotHeadingError = ComputePilotError();
            if (SteeredOut)
                AimDocking(updateOnly: false);
            else if (holdDestination)
                UpdateDestinationTarget(updateOnly: false);
            else if (holdWindAngle)
                UpdateWindAngleTarget(updateOnly: false);
            else
                AimHeadingOrder(updateOnly: false);
        }

        internal void ResetPilotingOrder()
        {
            controller.ClearTarget();
            _heldHelm = null;
            hasPlayerSelection = false;
            holdWindAngle = false;
            ClearDestination();
            ClearWindResponse();
            windResponseArmed = false;
            restoredOrderPending = false;
            restoredAutopilotPending = false;
            pilotHeadingError = 0f;

            if (autopilotEngaged)
            {
                ReleaseWheel();
                autopilotEngaged = false;
            }
        }

        internal float GetCurrentHeading()
        {
            if (headingFrame == Time.frameCount)
                return cachedHeading;

            var worldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!worldBoat)
            {
                ResetHeadingFilter();
                headingFrame = Time.frameCount;
                cachedHeading = 0f;
                return cachedHeading;
            }

            if (headingBoat != worldBoat)
            {
                ResetHeadingFilter();
                headingBoat = worldBoat;
            }

            float raw;
            if (autopilotEngaged && shipRigidbody != null && worldBoat.IsChildOf(shipRigidbody.transform)
                && TryHeadingFromForward(shipRigidbody.rotation * (Quaternion.Inverse(shipRigidbody.transform.rotation) * worldBoat.rotation) * Vector3.forward, out raw))
            {
                // A crew pilot steers from the rigidbody's physics pose, unfiltered: the boat transform is
                // interpolated between physics steps, and the old 0.25 s filter cost the controller its damping.
                // The filtered path below stays for display while the player or nobody has the helm.
                filteredHeading = raw;
                hasFilteredHeading = true;
                headingFrame = Time.frameCount;
                cachedHeading = PilotController.Normalize(raw);
                return cachedHeading;
            }

            if (!TryHeadingFromForward(worldBoat.transform.forward, out raw))
                raw = hasFilteredHeading ? filteredHeading : 0f;

            if (!hasFilteredHeading)
            {
                filteredHeading = raw;
                hasFilteredHeading = true;
            }
            else
            {
                float alpha = 1f - Mathf.Exp(-Time.deltaTime / HeadingFilterSeconds);
                filteredHeading = Mathf.LerpAngle(filteredHeading, raw, alpha);
            }

            headingFrame = Time.frameCount;
            cachedHeading = PilotController.Normalize(filteredHeading);
            return cachedHeading;
        }

        internal float GetCompassHeading()
        {
            return PilotController.Normalize(GetCurrentHeading() + 90f);
        }

        internal float GetApparentWindAngle()
        {
            return WindAngleUtils.TryGetApparentWindAngle(out float angle) ? angle : 0f;
        }

        internal bool TryGetSailInfoApparentWind(out Vector3 apparentWind)
        {
            return WindAngleUtils.TryGetSailInfoApparentWind(out apparentWind);
        }

        /// <summary>The true wind (world, horizontal) and the boat's speed through the water, as the apparent wind is made from.</summary>
        internal bool TryGetTrueWind(out Vector3 trueWind, out float boatSpeed)
        {
            trueWind = Wind.currentWind;
            trueWind.y = 0f;
            var body = GetSailInfoBoatRigidbody(GetSailInfoBoatTransform());
            Vector3 velocity = body != null ? body.velocity : Vector3.zero;
            velocity.y = 0f;
            boatSpeed = velocity.magnitude;
            return trueWind.sqrMagnitude >= 0.001f;
        }

        internal Transform GetSailInfoBoatTransform()
        {
            return WindAngleUtils.GetSailInfoBoatTransform();
        }

        internal Rigidbody GetSailInfoBoatRigidbody(Transform boat)
        {
            return WindAngleUtils.GetSailInfoBoatRigidbody(boat);
        }

        internal static string Cardinal(float heading)
        {
            string[] dirs =
            {
                "N", "NNE", "NE", "ENE",
                "E", "ESE", "SE", "SSE",
                "S", "SSW", "SW", "WSW",
                "W", "WNW", "NW", "NNW"
            };
            int index = Mathf.RoundToInt(heading / 22.5f) % dirs.Length;
            return dirs[index];
        }

        internal static string FormatWindAngle(float angle)
        {
            if (Mathf.Abs(angle) < 0.5f) return "000.0 Ahead";
            return $"{Mathf.Abs(angle):000.0} {(angle > 0f ? "Stbd" : "Port")}";
        }

        internal static string FormatWindAngleCoarse(float angle)
        {
            return WindAngleUtils.FormatWindAngleCoarse(angle);
        }

        internal static string FormatTarget(float heading, float windAngle, bool windHold)
        {
            if (DeveloperMode.IsEnabled)
                return windHold ? FormatWindAngle(windAngle) : $"{heading:000.0}";

            return windHold ? FormatWindAngleCoarse(windAngle) : Cardinal(heading + 90f);
        }

        // The crew's own order, not the Captain's: nothing for the pilot to remark on.
        internal void SetPlayerTarget(float heading) => OrderHeading(heading, HeadingManoeuvre.None, captains: false);

        // Stores the player's ordered heading and asks the pilot to steer their best attempt, coming round to it as
        // manoeuvre says, or with None by the Changing Tack policy.
        internal void OrderHeading(float heading, HeadingManoeuvre manoeuvre, bool captains = true)
        {
            // As SetDestination: pick up a pilot who was just put on the helm (Take My Heading posts one),
            // or the task change resets this order on the next frame.
            SyncActivePilotTask();
            playerSelectedHeading = PilotController.Normalize(heading);
            hasPlayerSelection    = true;
            holdWindAngle         = false;
            ClearDestination();
            pilotHeadingError     = ComputePilotError();
            if (captains)
                _captain.NoteOrder();
            NoteHelmOrder();
            NewHeadingOrder();
            BeginManoeuvre(manoeuvre);
            NoteIfCloseToWind(captains);
            if (holdWindAngle)
                UpdateWindAngleTarget(updateOnly: false);
            else
                AimHeadingOrder(updateOnly: false);
        }

        internal void SetWindAngleTarget(float angle)
        {
            SyncActivePilotTask();
            playerSelectedWindAngle = Mathf.Clamp(angle, -179f, 179f);
            hasPlayerSelection      = true;
            holdWindAngle           = true;
            ClearDestination();
            ClearWindResponse();
            _captain.NoteOrder();
            NoteHelmOrder();
            pilotHeadingError       = ComputePilotError();
            NoteIfCloseToWind(captains: true);
            UpdateWindAngleTarget(updateOnly: false);
        }

        internal void AdjustPlayerTarget(float delta)
        {
            if (!hasPlayerSelection) return;
            // A manual nudge takes the helm off the destination and holds the adjusted heading.
            bool wasDestination = holdDestination;
            ClearDestination();
            _captain.NoteOrder();
            NoteHelmOrder();
            if (holdWindAngle)
            {
                playerSelectedWindAngle = Mathf.Clamp(playerSelectedWindAngle + delta, -179f, 179f);
                ClearWindResponse();
                NoteIfCloseToWind(captains: true);
                UpdateWindAngleTarget(updateOnly: false);
            }
            else
            {
                // Nudged off the wind response, the nudge is from the course she's actually steering.
                float from = windResponseActive && !wasDestination ? _windResponseHeading : playerSelectedHeading;
                playerSelectedHeading = PilotController.Normalize(from + delta);
                pilotHeadingError = ComputePilotError();
                NewHeadingOrder();
                // With the Wind Response off a nudge is just steered.
                if (WindResponsePoints > 0)
                    BeginManoeuvre(HeadingManoeuvre.None);
                NoteIfCloseToWind(captains: true);
                AimHeadingOrder(updateOnly: false);
            }
        }

        internal void AdjustWindAngleMagnitude(float delta)
        {
            float sign = playerSelectedWindAngle < 0f ? -1f : 1f;
            float magnitude = Mathf.Clamp(Mathf.Abs(playerSelectedWindAngle) + delta, 20f, 170f);
            SetWindAngleTarget(sign * magnitude);
        }

        internal void UpdateWindAngleTarget(bool updateOnly)
        {
            if (!TryGetSailInfoApparentWind(out Vector3 apparentWind)) return;

            // The pilot has put up with the Captain's angle long enough: the order is the policy's limit from now on.
            float limit = WindResponsePoints * FirstOfficerSettings.DegreesPerPoint;
            float? fallingOffFrom = null;
            if (limit > 0f && _closeOrder.TakeLapse(CrewReactions.GameHoursNow))
            {
                _manoeuvre = HeadingManoeuvre.None;
                if (Mathf.Abs(playerSelectedWindAngle) < limit)
                {
                    CrewDebugLog.Info("Piloting", "Held " + playerSelectedWindAngle.ToString("0") + " degrees off the wind for "
                        + CloseWindOrder.PatienceHours.ToString("0") + " hours; falling off to " + limit.ToString("0") + ".");
                    fallingOffFrom = playerSelectedHeading;
                    playerSelectedWindAngle = playerSelectedWindAngle < 0f ? -limit : limit;
                }
            }

            Vector3 targetForward = ForwardForApparentWindAngle(apparentWind, playerSelectedWindAngle);
            // Wearing round to it, she runs off first, without the pilot's heading error.
            if (StepManoeuvre(targetForward) == ManoeuvreStep.RunOff
                && TryHullForwardToHelmHeading(ForwardForApparentWindAngle(apparentWind, 180f), out float downwind))
            {
                SteerTo(downwind, updateOnly);
                return;
            }
            if (!TryHullForwardToHelmHeading(targetForward, out float heading)) return;

            playerSelectedHeading = heading;
            if (fallingOffFrom.HasValue)
                AnnounceReroute(new AutopilotRerouted
                {
                    From = System.Math.Round(PilotController.Normalize(fallingOffFrom.Value + 90f), 1),
                    To = System.Math.Round(PilotController.Normalize(heading + 90f), 1),
                    Reason = "headed",
                    PatienceOver = true,
                });

            // Closer to the wind than the policy likes, there's no room for the pilot's error.
            float helmHeading = PilotController.Normalize(playerSelectedHeading + (_closeOrder.Standing ? 0f : pilotHeadingError));
            SteerTo(helmHeading, updateOnly);
        }

        // SailInfo reports AWA as SignedAngle(-boat.forward, apparentWind, up).
        // Solve that equation directly for boat.forward:
        //   apparentWind = Rotate(desiredAwa) * -forward
        //   forward = -Rotate(-desiredAwa) * apparentWind
        internal static Vector3 ForwardForApparentWindAngle(Vector3 apparentWind, float windAngle)
        {
            Vector3 forward = -(Quaternion.AngleAxis(-windAngle, Vector3.up) * apparentWind.normalized);
            forward.y = 0f;
            return forward;
        }

        // Converts a desired hull direction (in the SailInfo boat's frame, which apparent wind is
        // measured against) into a helm heading measured from the world boat's forward.
        internal bool TryHullForwardToHelmHeading(Vector3 hullForward, out float heading)
        {
            heading = 0f;
            hullForward.y = 0f;
            if (hullForward.sqrMagnitude < 0.001f) return false;

            Transform sailInfoBoat = GetSailInfoBoatTransform();
            Transform worldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (sailInfoBoat != null && worldBoat != null)
            {
                float sailInfoHeading;
                float worldHeading;
                if (!TryHeadingFromForward(sailInfoBoat.forward, out sailInfoHeading)
                    || !TryHeadingFromForward(worldBoat.transform.forward, out worldHeading))
                    return false;

                float headingDelta = Mathf.DeltaAngle(sailInfoHeading, worldHeading);
                hullForward = Quaternion.AngleAxis(headingDelta, Vector3.up) * hullForward;
            }

            return TryHeadingFromForward(hullForward, out heading);
        }

        // For the diagnostic log: the player's standing order to the pilot, or null when the helm
        // is not being held. When holding a wind angle this is the wind angle, not a heading.
        // Headings are compass bearings, as the snapshots' hdg (the helm convention is 90 degrees off).
        internal float? DiagnosticOrderedHeading => controller.TargetHeading.HasValue
            ? (holdWindAngle ? playerSelectedWindAngle : PilotController.Normalize(playerSelectedHeading + 90f))
            : (float?)null;
        internal bool DiagnosticHoldsWindAngle => controller.TargetHeading.HasValue && holdWindAngle;

        public bool HasDestination => holdDestination;
        public string DestinationName => destinationName;

        /// <summary>
        /// The compass course the order comes to now (the Crew API's PilotOrder.CourseDegrees): the heading ordered, the
        /// one the wind angle or the destination works out to, the wind response's bear-away, or the docking rules'
        /// heading. Without the pilot's own steering error, which stays hidden. Null with no order.
        /// </summary>
        internal float? IntendedCourse =>
            _dockingHeading.HasValue && (holdDestination || SteeredOut) ? PilotController.Normalize(_dockingHeading.Value)
            : !hasPlayerSelection ? (float?)null
            : PilotController.Normalize((windResponseActive && !holdDestination && !holdWindAngle ? _windResponseHeading : playerSelectedHeading) + 90f);

        // Orders the active pilot to steer for a plotted island and engages the autopilot.
        public bool SetDestination(string key, string name, float latitude, float longitude)
        {
            // Pick up a pilot who was just put on the helm first, so the task change
            // doesn't reset the new order on the next frame.
            SyncActivePilotTask();
            var manager = VirtualCrewManager.Instance;
            if (manager.ActivePilotTask == null
                || (!manager.TryGetNavigatorPosition(out _, out _)
                    && !manager.TryGetLookoutSightedIsland(key, out _)))
                return false;

            TakeDestination(key, name, latitude, longitude, isMark: false);
            return true;
        }

        /// <summary>
        /// Orders the active pilot to steer for the land the lookout is tracking and engages the autopilot. The lookout
        /// needs to see it only now: having seen where it lies, the crew keep making for it (docs/LookoutDestination.md).
        /// </summary>
        internal bool SetDestinationMark(string key, string name)
        {
            SyncActivePilotTask();
            if (VirtualCrewManager.Instance.ActivePilotTask == null || !DockingSurvey.FindIsland(key))
                return false;
            TakeDestination(key, name, 0f, 0f, isMark: true);
            return true;
        }

        private void TakeDestination(string key, string name, float latitude, float longitude, bool isMark)
        {
            destinationKey       = key;
            destinationName      = string.IsNullOrEmpty(name) ? "Island" : name;
            destinationLatitude  = latitude;
            destinationLongitude = longitude;
            destinationIsMark    = isMark;
            _markOffset          = null;
            destinationAvoiding  = null;
            _avoidSide           = 0;
            holdDestination      = true;
            _dockingHeading      = null;
            _captain.NoteOrder();
            NoteHelmOrder();
            destinationBeating   = false;
            ClearWindResponse();
            _tackCommitUntil     = float.NegativeInfinity;
            holdWindAngle        = false;
            hasPlayerSelection   = true;
            pilotHeadingError    = ComputePilotError();
            UpdateDestinationTarget(updateOnly: false);

            if (steeringWheel != null && holdDestination)
                autopilotEngaged = true;
        }

        public void ClearDestination()
        {
            holdDestination = false;
            destinationIsMark = false;
            _dockingHeading = null;
            destinationAwaitingPilot = false;
            destinationBeating = false;
            destinationWearing = false;
            destinationAvoiding = null;
            _avoidSide = 0;
            _tackCommitUntil = float.NegativeInfinity;
            destinationSighted = false;
        }

        // The hull's compass heading ordered by the docking rules, while she is being sailed in to a berth at the destination.
        private float? _dockingHeading;

        /// <summary>
        /// Docking at the destination: steer this compass heading instead of making for the island, until the next one or the
        /// destination is cleared. The pilot sees the marks they steer by, so their compass error doesn't come into it, and the
        /// rules already keep her off the wind.
        /// </summary>
        internal void SteerDocking(float hullHeading)
        {
            if (!holdDestination) return;
            bool first = !_dockingHeading.HasValue;
            _leaving = false;
            _dockingHeading = hullHeading;
            // Going in to a berth the route says where she turns: the helm doesn't wait for the sails (DockingOrder has
            // them got ready ahead).
            if (first && HoldingForTack) Tacking.Withdraw("docking");
            UpdateDestinationTarget(updateOnly: !first);
        }

        /// <summary>The run in to the berth is off for now: make for the destination again.</summary>
        internal void EndDockingHeading()
        {
            if (_leaving || !_dockingHeading.HasValue) return;
            _dockingHeading = null;
            if (!holdDestination) return;
            pilotHeadingError = ComputePilotError();
            UpdateDestinationTarget(updateOnly: false);
        }

        // The docking rules' heading comes from the order to put to sea, which needs no destination.
        private bool _leaving;

        /// <summary>The crew are steering her out of harbour (<see cref="SteerOut"/>). Any other order to the pilot ends it.</summary>
        internal bool SteeredOut => _leaving && _dockingHeading.HasValue;

        /// <summary>
        /// Leaving harbour: steer this compass heading, as <see cref="SteerDocking"/>, with or without a destination. One that is
        /// set stands, and is made for once <see cref="EndSteerOut"/> is called.
        /// </summary>
        internal void SteerOut(float hullHeading)
        {
            bool first = !SteeredOut;
            if (first)
            {
                SyncActivePilotTask();
                holdWindAngle = false;
                hasPlayerSelection = true;
                NewHeadingOrder();
                if (HoldingForTack) Tacking.Withdraw("putting to sea");
            }
            _leaving = true;
            _dockingHeading = hullHeading;
            AimDocking(updateOnly: !first);
        }

        /// <summary>She is out, or the crew have given it up: on to the destination if there is one, else she holds her heading.</summary>
        internal void EndSteerOut()
        {
            if (!SteeredOut) return;
            _leaving = false;
            _dockingHeading = null;
            if (holdDestination)
            {
                pilotHeadingError = ComputePilotError();
                UpdateDestinationTarget(updateOnly: false);
            }
            else
                OrderHeading(playerSelectedHeading, HeadingManoeuvre.None, captains: false);
            PublishOrderIfChanged();
        }

        private void AimDocking(bool updateOnly)
        {
            pilotHeadingError = 0f;
            destinationBeating = destinationWearing = false;
            destinationAvoiding = null;
            nextDestinationEvalTime = Time.time + DestinationEvalIntervalSeconds;
            if (!TryHullForwardToHelmHeading(Quaternion.Euler(0f, _dockingHeading.Value, 0f) * Vector3.forward, out float heading)) return;
            playerSelectedHeading = heading;
            SteerTo(heading, updateOnly);
        }

        // Leaves the next evaluation time alone when there's no fix or heading, so it retries next frame.
        internal void UpdateDestinationTarget(bool updateOnly)
        {
            if (_dockingHeading.HasValue)
            {
                AimDocking(updateOnly);
                return;
            }

            var manager = VirtualCrewManager.Instance;
            Vector3 toDestination;
            Transform worldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (destinationIsMark)
            {
                destinationSighted = false;
                var mark = DockingSurvey.FindIsland(destinationKey);
                if (worldBoat == null || !mark || !GameState.playing || GameState.currentlyLoading)
                {
                    // Loading: the ship and the islands may not be in their places yet, and she could seem to have arrived.
                    nextDestinationEvalTime = Time.time + 1f;
                    return;
                }
                if (LookoutMark.Reached(mark, worldBoat.position))
                {
                    Arrive("within " + LookoutMark.ArrivalMetres.ToString("0") + " m of the shore");
                    return;
                }
                if (!_markOffset.HasValue)
                    _markOffset = ScatteredLand.PositionOf(mark, worldBoat.position) - mark.transform.position;
                toDestination = (mark.transform.position + _markOffset.Value - worldBoat.position) / 9000f;
                toDestination.y = 0f;
            }
            else if (worldBoat != null && manager.TryGetLookoutSightedIsland(destinationKey, out Vector3 islandWorld))
            {
                // Once the Lookout has the island in sight, they call its bearing and range on each
                // evaluation. Globe degrees are world units / 9000, so scale to match the fix path.
                if (!destinationSighted)
                    CrewDebugLog.Debug("Piloting", "Lookout has destination '" + destinationName + "' in sight.");
                destinationSighted = true;
                // The same spot as the chart's, off the port, which on a big island can be 2 km from its middle.
                islandWorld = Coastlines.AnchorOf(IslandNaming.FindByKey(destinationKey), islandWorld);
                toDestination = (islandWorld - worldBoat.position) / 9000f;
                toDestination.y = 0f;
            }
            else
            {
                // Otherwise the course is worked from where the Navigator puts her, not the ship's true position:
                // their dead reckoning when it runs later than the last fix (it moves on with each chip log reading),
                // else that fix (which only moves on when a new measurement comes in).
                destinationSighted = false;
                if (!manager.TryGetNavigatorPosition(out float fixLatitude, out float fixLongitude, out bool reckoned))
                    return;
                if (reckoned != _steeringByReckoning)
                {
                    _steeringByReckoning = reckoned;
                    CrewDebugLog.Debug("Piloting", "Steering for '" + destinationName + "' by the Navigator's "
                        + (reckoned ? "dead reckoning" : "last fix") + " (" + fixLatitude.ToString("0.000") + ", " + fixLongitude.ToString("0.000") + ").");
                }

                // Globe coords are world position / 9000, so lat/lon deltas map straight onto world Z/X.
                toDestination = new Vector3(destinationLongitude - fixLongitude, 0f, destinationLatitude - fixLatitude);
            }

            // Under orders to dock there, the crew take over instead; until their plan is ready she stands on.
            bool near = !destinationIsMark && toDestination.magnitude <= DestinationArrivalDegrees;
            if (near && DockingOrder.Current != null && DockingOrder.Current.TakesOver(destinationKey))
            {
                if (!holdDestination) return;
            }
            else if (near)
            {
                Arrive(destinationSighted ? "Lookout sighting" : "Navigator's fix");
                return;
            }

            // Charted land in the way, the destination's own included when the way in is from another side.
            bool ashore = false;
            var lands = near ? null : LandsOnTheWay(worldBoat, toDestination, out ashore);
            if (ashore)
            {
                Arrive("off its shore");
                return;
            }

            Vector3 desiredForward = toDestination.normalized;
            destinationBeating = false;
            destinationWearing = false;
            bool changingTack = false;
            bool steerByWind = false;
            bool byWind = TryDecideWindCourse(desiredForward, DestinationMinWindAngleDegrees, out WindCourse wind);
            bool avoiding = TryAvoidLand(lands, toDestination, byWind, wind, out Vector3 clearForward);
            if (avoiding)
            {
                desiredForward = clearForward;
                byWind = TryDecideWindCourse(desiredForward, DestinationMinWindAngleDegrees, out wind);
            }
            if (byWind)
            {
                CommitTack(wind, "for '" + destinationName + "'");
                desiredForward = wind.Forward;
                destinationBeating = wind.Course == DestinationCourse.Beat;
                destinationWearing = wind.Course == DestinationCourse.Wear;
                changingTack = wind.ChangingTack;
                steerByWind = wind.SteerByWind;
            }

            if (!TryHullForwardToHelmHeading(desiredForward, out float heading)) return;

            // While wearing, look again soon: the second course change is due as soon as she has run off far enough.
            nextDestinationEvalTime = Time.time + (destinationWearing ? WearEvalIntervalSeconds : DestinationEvalIntervalSeconds);
            // A course change of its own while steering for the destination (not the first aim): the pilot says so.
            if (updateOnly && Mathf.Abs(Mathf.DeltaAngle(playerSelectedHeading, heading)) >= RerouteAnnounceDegrees)
                AnnounceReroute(new AutopilotRerouted
                {
                    Destination = destinationName,
                    DestinationKey = destinationKey,
                    From = System.Math.Round(PilotController.Normalize(playerSelectedHeading + 90f), 1),
                    To = System.Math.Round(PilotController.Normalize(heading + 90f), 1),
                    Reason = destinationWearing ? "wear" : changingTack ? "tack" : avoiding ? "land" : destinationBeating ? "wind" : "course",
                });
            playerSelectedHeading = heading;
            // Along a shore the pilot steers by the land, not the compass: their error, always to the same side, would
            // carry her in.
            steerByWind |= avoiding;
            // Close-hauled, the pilot steers by the wind (the luff of the sails), not the compass: their
            // heading error would otherwise put the bow inside the no-go zone.
            float helmHeading = PilotController.Normalize(playerSelectedHeading + (steerByWind ? 0f : pilotHeadingError));
            SteerTo(helmHeading, updateOnly);
        }

        /// <summary>
        /// The charted land she could foul on the way. <paramref name="arrived"/>: the destination itself lies inside its own
        /// shores (the middle of a big island) and she is off them, as near as she can get.
        /// </summary>
        private List<ChartedLand> LandsOnTheWay(Transform worldBoat, Vector3 toDestination, out bool arrived)
        {
            arrived = false;
            if (worldBoat == null)
                return null;
            Vector2? ship = null;
            // With the destination in sight, the chart is read from it: better than any fix.
            if (destinationSighted)
                ship = new Vector2(destinationLongitude - toDestination.x, destinationLatitude - toDestination.z);
            else if (VirtualCrewManager.Instance.TryGetNavigatorPosition(out float latitude, out float longitude))
                ship = new Vector2(longitude, latitude);

            Vector3 goal = toDestination * 9000f;
            var lands = ChartedWaters.Around(worldBoat.position, ship, destinationKey, destinationIsMark, goal, out ChartedLand own);
            if (own == null)
                return lands;
            own.ApproachBerth = LandAvoidance.ApproachBerth(own, goal.x, goal.z, DestinationArrivalDegrees * 9000f);
            if (own.ApproachBerth > 0)
                return lands;
            // No way in to it from any side: make for it until its shore is close.
            lands.Remove(own);
            bool docking = DockingOrder.Current != null && DockingOrder.Current.TakesOver(destinationKey);
            arrived = !docking && LandAvoidance.DistanceFromShip(own) <= LookoutMark.ArrivalMetres;
            return lands;
        }

        /// <summary>
        /// Projects the course the wind allows her for the destination; when it fouls charted land, gives the one nearest the
        /// destination's bearing that passes clear and that she can sail.
        /// </summary>
        private bool TryAvoidLand(List<ChartedLand> lands, Vector3 toDestination, bool byWind, WindCourse wind, out Vector3 forward)
        {
            forward = toDestination.normalized;
            string was = destinationAvoiding;
            destinationAvoiding = null;
            if (Time.time >= _avoidSideUntil)
                _avoidSide = 0;
            if (lands == null || lands.Count == 0)
                return false;

            float goalBearing = BearingOf(toDestination);
            float planned = goalBearing;
            float range = Mathf.Min(ChartedWaters.LookAhead, (toDestination.magnitude - DestinationArrivalDegrees) * 9000f);
            var weather = new AvoidanceWind();
            if (byWind && TryGetTrueWind(out Vector3 trueWind, out _) && GetSailInfoBoatTransform() is Transform hull)
            {
                weather.Known = true;
                weather.From = BearingOf(-trueWind);
                weather.ShipHeading = BearingOf(hull.forward);
                weather.Limit = wind.TrueLimit;
                weather.Hysteresis = TackHysteresisDegrees;
                // The sails are being got ready for a tack, or she is going round.
                weather.OnlySide = (Tacking?.Active ?? false) ? Tacking.NewSide : 0;
                if (wind.Course == DestinationCourse.Beat)
                {
                    planned = BearingOf(wind.Forward);
                    range = Mathf.Min(range, ChartedWaters.BeatLookAhead);
                }
            }

            if (!LandAvoidance.TryAvoid(lands, goalBearing, planned, range, weather, _avoidSide, out double bearing, out ChartedLand land))
            {
                if (was != null)
                    CrewDebugLog.Debug("Piloting", "Clear of " + was + "; making for '" + destinationName + "' again.");
                return false;
            }

            destinationAvoiding = land.Name;
            _avoidSideUntil = Time.time + AvoidSideSeconds;
            float offset = Mathf.DeltaAngle(goalBearing, (float)bearing);
            if (Mathf.Abs(offset) >= 1f)
                _avoidSide = offset > 0f ? 1 : -1;
            // A tack being seen through gives way to land in front of her.
            if (weather.Known && Mathf.DeltaAngle((float)bearing, (float)weather.From) * _tackCommitSide < 0f)
                _tackCommitUntil = float.NegativeInfinity;
            if (was != destinationAvoiding)
                CrewDebugLog.Debug("Piloting", "Charted land on the way to '" + destinationName + "': keeping clear of " + land.Name
                    + " (" + LandAvoidance.DistanceFromShip(land).ToString("0") + " m off), bearing " + planned.ToString("0")
                    + " -> " + bearing.ToString("0") + ".");
            forward = Quaternion.Euler(0f, (float)bearing, 0f) * Vector3.forward;
            return true;
        }

        private static float BearingOf(Vector3 direction) => Mathf.Repeat(Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg, 360f);

        /// <summary>Arrived: hold the last course and leave the approach to the player.</summary>
        private void Arrive(string how)
        {
            CrewDebugLog.Debug("Piloting", "Arrived near destination '" + destinationName + "' (" + how + ").");
            var arrived = new AutopilotArrived { Destination = destinationName, DestinationKey = destinationKey, LookoutMark = destinationIsMark };
            ClearDestination();
            CrewRuntime.Publish(arrived);
        }

        // ------------------------------------------------------------------ the wind's say in a course

        /// <summary>What the wind makes of a course for some goal (<see cref="TryDecideWindCourse"/>).</summary>
        internal struct WindCourse
        {
            public DestinationCourse Course;
            /// <summary>The hull direction to steer: the goal itself, close-hauled at the limit, or dead downwind.</summary>
            public Vector3 Forward;
            /// <summary>The tack to beat on or come round onto, else the goal's side of the wind.</summary>
            public int Side;
            /// <summary>The goal's angle off the true wind, and the limit as a true-wind angle at her speed.</summary>
            public float GoalAngle, TrueLimit;
            /// <summary>Steer by the luff of the sails, without the pilot's heading error, which could carry her inside the limit.</summary>
            public bool SteerByWind;
            public bool ChangingTack => Course == DestinationCourse.Tack || Course == DestinationCourse.Wear;
            /// <summary>The goal lies clear of the limit.</summary>
            public bool GoalClear => Mathf.Abs(GoalAngle) >= TrueLimit;
        }

        /// <summary>
        /// Decides how to make for <paramref name="goalForward"/> (a hull direction) when she may point no closer than
        /// <paramref name="limit"/> degrees to the apparent wind: straight for it, beating on the tack she's on, or
        /// changing tack (wearing under the First Officer's Changing Tack policy). Shared by destination orders and
        /// the Pilot's Wind Response for heading orders. False with no wind to judge by.
        /// </summary>
        internal bool TryDecideWindCourse(Vector3 goalForward, float limit, out WindCourse result)
        {
            result = default(WindCourse);
            result.Forward = goalForward;
            if (!TryGetSailInfoApparentWind(out Vector3 apparentWind) || !TryGetTrueWind(out Vector3 trueWind, out float boatSpeed)
                || !(GetSailInfoBoatTransform() is Transform sailInfoBoat))
                return false;

            // The choice is made against the true wind (DestinationSteering): the apparent wind moves as she turns,
            // so measured against it a turn could undo its own reason. The policy's limit is in apparent wind, so
            // it becomes the true-wind angle of that close-hauled course at her speed.
            float trueLimit = DestinationSteering.TrueWindLimit(limit, boatSpeed, trueWind.magnitude);
            float goalAngle = Vector3.SignedAngle(-goalForward, trueWind.normalized, Vector3.up);
            float boatAngle = Vector3.SignedAngle(-sailInfoBoat.forward, trueWind.normalized, Vector3.up);
            // A tack or wear ordered within TackCommitSeconds holds: she goes on round, and doesn't change back.
            // With tack orders that is from getting the sails ready until she is round.
            int committedSide = (Tacking?.Active ?? false) ? Tacking.NewSide : Time.time < _tackCommitUntil ? _tackCommitSide : 0;
            result.Course = DestinationSteering.Decide(goalAngle, boatAngle, trueLimit, TackHysteresisDegrees,
                DestinationWear, AheadWindAngleDegrees, out result.Side, committedSide);
            result.GoalAngle = goalAngle;
            result.TrueLimit = trueLimit;

            // Near the limit, the pilot's heading error could carry the bow inside it.
            result.SteerByWind = Mathf.Abs(goalAngle) < trueLimit + Mathf.Abs(pilotHeadingError);
            switch (result.Course)
            {
                case DestinationCourse.Beat:
                    // The goal is in the no-go zone (or not far enough out of it across the wind): beat with the apparent
                    // wind at the limit, on the tack she's already on.
                    result.Forward = ForwardForApparentWindAngle(apparentWind, result.Side * limit);
                    result.SteerByWind = true;
                    break;
                case DestinationCourse.Wear:
                    // Wear instead of tacking: first run off dead downwind (the long way round, away from the wind). Once
                    // she has turned far enough that the short way to the goal passes astern, Decide says Direct and the
                    // pilot heads straight for it: two course changes, no state.
                    result.Forward = ForwardForApparentWindAngle(apparentWind, 180f);
                    result.SteerByWind = true;
                    break;
                // Tack: straight for the goal now, and the short way round puts the bow through the wind.
            }
            return true;
        }

        /// <summary>Once the pilot orders a tack or wear, they see it through for <see cref="TackCommitSeconds"/>.</summary>
        private void CommitTack(WindCourse course, string forWhat)
        {
            if (!course.ChangingTack || Time.time < _tackCommitUntil)
                return;
            _tackCommitSide = course.Side;
            _tackCommitUntil = Time.time + TackCommitSeconds;
            CrewDebugLog.Debug("Piloting", (course.Course == DestinationCourse.Wear ? "Wearing" : "Tacking") + " " + forWhat
                + " onto the " + (course.Side > 0 ? "starboard" : "port") + " side of the wind; committed for "
                + TackCommitSeconds.ToString("0") + " s.");
        }

        // ------------------------------------------------------------------ tack orders (docs/TackStandingOrders.md)

        private static TackDirector Tacking => VirtualCrewManager.Instance?.Tack;

        private static bool HoldingForTack => Tacking?.HoldsHelm ?? false;

        // The helm the orders call for, while the pilot holds her old course until the sails are ready.
        private float? _heldHelm;
        // The helm steered last frame: the course to hold.
        private float? _lastHelm;
        // A change of tack to announce, waiting until the helm goes over.
        private AutopilotRerouted _heldNews;
        private bool _newHelmOrder;

        /// <summary>The helm's one way to a new target: while the sails are got ready for a tack it waits.</summary>
        private void SteerTo(float helmHeading, bool updateOnly)
        {
            if (HoldingForTack)
                _heldHelm = helmHeading;
            else if (updateOnly)
                controller.UpdateTarget(helmHeading);
            else
                controller.SetTarget(helmHeading);
        }

        /// <summary>A change of tack is called when the helm goes over, which may be a while after it's decided.</summary>
        private void AnnounceReroute(AutopilotRerouted news)
        {
            if (news.Reason == "tack")
                _heldNews = news;
            else
                CrewRuntime.Publish(news);
        }

        private void NoteHelmOrder()
        {
            _newHelmOrder = true;
            Tacking?.OnHelmOrder();
        }

        /// <summary>
        /// Every steered frame, before the wheel is worked: if the helm's target takes her bow through the wind, whoever
        /// ordered it, the First Officer's tack orders come first and the pilot holds the course she was on.
        /// </summary>
        private void ConsiderTack()
        {
            var tack = Tacking;
            if (tack == null) return;
            bool newOrder = _newHelmOrder;
            _newHelmOrder = false;
            float target = _heldHelm ?? controller.TargetHeading.Value;
            bool docking = _dockingHeading.HasValue;

            if (tack.Active)
            {
                // The docking rules may think better of a turn at any time; on the way to a tack they haven't turned yet.
                if ((newOrder || docking && !tack.PreparingAhead) && !KeepsTacking(target, tack.NewSide))
                {
                    tack.Withdraw(docking ? "the docking rules steer another way" : "a new helm order");
                    _heldNews = null;
                }
            }
            else if (_heldHelm.HasValue || !TurnsThroughTheWind(target, holdWindAngle, out int side))
            {
            }
            else if (docking)
                tack.BeginAtOnce(side); // a turn through the wind that wasn't seen coming
            else if (tack.TryBegin(side))
            {
                float now = GetCurrentHeading();
                _heldHelm = target;
                // A helm she isn't near is no course to hold: she was still turning.
                controller.UpdateTarget(_lastHelm.HasValue && Mathf.Abs(Mathf.DeltaAngle(_lastHelm.Value, now)) < 15f ? _lastHelm.Value : now);
            }

            if (tack.HoldsHelm) return;
            if (_heldHelm.HasValue)
            {
                controller.UpdateTarget(_heldHelm.Value);
                _heldHelm = null;
                // The commitment to see it through counts from the helm going over.
                if (tack.Active)
                {
                    _tackCommitSide = tack.NewSide;
                    _tackCommitUntil = Time.time + TackCommitSeconds;
                }
            }
            if (_heldNews != null)
            {
                CrewRuntime.Publish(_heldNews);
                _heldNews = null;
            }
        }

        // Nobody steered this frame. What was ordered is the target again, for whoever takes the helm up.
        private void ForgetTack()
        {
            if (_heldHelm.HasValue && controller.TargetHeading.HasValue)
                controller.UpdateTarget(_heldHelm.Value);
            _heldHelm = null;
            _lastHelm = null;
            _heldNews = null;
        }

        // Turning the short way to this helm heading puts the bow through the wind. A heading or destination must lie across
        // the true wind too, which doesn't move as she turns; an ordered wind angle is an apparent one to begin with.
        private bool TurnsThroughTheWind(float helmHeading, bool windAngle, out int newSide)
        {
            newSide = 0;
            if (!TryGetSailInfoApparentWind(out Vector3 apparent) || !TryWindAngles(helmHeading, apparent, out float boat, out float goal)
                || !TackSequence.IsTack(boat, goal))
                return false;
            newSide = goal > 0f ? 1 : -1;
            return windAngle || (TryGetTrueWind(out Vector3 trueWind, out _)
                && TryWindAngles(helmHeading, trueWind, out float trueBoat, out float trueGoal)
                && TackSequence.IsTack(trueBoat, trueGoal) && trueGoal * newSide > 0f);
        }

        // The helm heading still lies on the tack she is bound for, the way she is going round.
        private bool KeepsTacking(float helmHeading, int newSide)
        {
            if (!TryGetSailInfoApparentWind(out Vector3 apparent) || !TryWindAngles(helmHeading, apparent, out float boat, out float goal))
                return true;
            return goal * newSide > 0f && (boat * newSide >= 0f || TackSequence.IsTack(boat, goal, 0f));
        }

        // Her bow's angle off a wind, and that of a helm heading: positive with the wind to starboard.
        private bool TryWindAngles(float helmHeading, Vector3 wind, out float boat, out float goal)
        {
            boat = goal = 0f;
            if (!(GetSailInfoBoatTransform() is Transform hull) || !TryHelmHeadingToHullForward(helmHeading, out Vector3 forward))
                return false;
            boat = Vector3.SignedAngle(-hull.forward, wind.normalized, Vector3.up);
            goal = Vector3.SignedAngle(-forward, wind.normalized, Vector3.up);
            return true;
        }

        // ------------------------------------------------------------------ one-time manoeuvres (docs/CommandWheelExtensions.md)

        // The tack or wear that brings her round to the Captain's order, until she is on the side of the wind it lies on.
        private HeadingManoeuvre _manoeuvre;
        private int _manoeuvreSide;

        /// <summary>The short way to this heading, ordered now, would take the bow through the wind.</summary>
        internal bool WouldTurnThroughTheWind(float heading) => TurnsThroughTheWind(PilotController.Normalize(heading), false, out _);

        /// <summary>
        /// A new heading order that lies across the wind: how she comes round to it, as ordered or by the Changing Tack policy.
        /// Under the Pilot's Wind Response she always starts at once: the margin the response wants before it changes tack by
        /// itself (<see cref="TackHysteresisDegrees"/>) is for a wind that wavers, not for the Captain's word, and a heading
        /// too near the wind is the Captain's to order (<see cref="NoteIfCloseToWind"/>). With the response off, an ordered
        /// tack or wear to a heading too near the wind becomes close-hauled on the new tack (an order to hold that wind
        /// angle), and one nobody asked to tack or wear for is steered as given.
        /// </summary>
        private void BeginManoeuvre(HeadingManoeuvre ordered)
        {
            bool responds = WindResponsePoints > 0;
            if (ordered == HeadingManoeuvre.None && !DestinationWear && !responds)
                return;
            if (!TurnsThroughTheWind(playerSelectedHeading, false, out int side) || !TryGetTrueWind(out Vector3 trueWind, out float boatSpeed)
                || !TryWindAngles(playerSelectedHeading, trueWind, out _, out float goal))
                return;

            float limit = DestinationMinWindAngleDegrees;
            bool tooNear = !responds && Mathf.Abs(goal) < DestinationSteering.TrueWindLimit(limit, boatSpeed, trueWind.magnitude);
            if (ordered == HeadingManoeuvre.None && tooNear)
                return;
            _manoeuvre = ordered != HeadingManoeuvre.None ? ordered : DestinationWear ? HeadingManoeuvre.Wear : HeadingManoeuvre.Tack;
            _manoeuvreSide = side;
            if (tooNear)
            {
                holdWindAngle = true;
                playerSelectedWindAngle = side * limit;
            }
            CrewDebugLog.Info("Piloting", _manoeuvre + " ordered onto the " + (side > 0 ? "starboard" : "port") + " side of the wind"
                + (ordered == HeadingManoeuvre.None ? " (Changing Tack policy)" : "")
                + (tooNear ? "; " + Cardinal(playerSelectedHeading + 90f) + " is too near the wind, so close-hauled at " + limit.ToString("0") + " degrees." : "."));
        }

        /// <summary>What the manoeuvre calls for now, the order being to steer <paramref name="goalForward"/>; ends it once she is round.</summary>
        private ManoeuvreStep StepManoeuvre(Vector3 goalForward)
        {
            if (_manoeuvre == HeadingManoeuvre.None)
                return ManoeuvreStep.Done;
            // No wind to judge by just now: the manoeuvre stands.
            if (!TryGetTrueWind(out Vector3 trueWind, out _) || !(GetSailInfoBoatTransform() is Transform hull))
                return ManoeuvreStep.SteerForGoal;
            // A wind angle lies on its own side of the wind, whatever the apparent wind does as she turns.
            float goal = holdWindAngle ? playerSelectedWindAngle : Vector3.SignedAngle(-goalForward, trueWind.normalized, Vector3.up);
            float boat = Vector3.SignedAngle(-hull.forward, trueWind.normalized, Vector3.up);
            var step = HeadingManoeuvres.Next(_manoeuvre, _manoeuvreSide, goal, boat, AheadWindAngleDegrees);
            if (step == ManoeuvreStep.Done)
            {
                CrewDebugLog.Info("Piloting", _manoeuvre + " over, the wind " + boat.ToString("0") + " degrees off the bow.");
                _manoeuvre = HeadingManoeuvre.None;
            }
            return step;
        }

        // ------------------------------------------------------------------ orders too near the wind

        // The Captain ordered her closer to the wind than the Wind Response policy allows: steered as given for a while.
        private readonly CloseWindOrder _closeOrder = new CloseWindOrder();

        // What the pilot has to say about it, until it is published with the order.
        private sealed class CloseNews
        {
            internal string How; // "hold", "tack" or "wear"
            internal double PointsCloser;
        }
        private CloseNews _closeNews;

        /// <summary>
        /// A new heading or wind angle order, before it is steered: if it lies inside the Wind Response policy's limit it
        /// stands for <see cref="CloseWindOrder.PatienceHours"/>, and the pilot warns the Captain who gave it.
        /// </summary>
        private void NoteIfCloseToWind(bool captains)
        {
            _closeOrder.Clear();
            _closeNews = null;
            float limit = WindResponsePoints * FirstOfficerSettings.DegreesPerPoint;
            if (limit <= 0f || !TryGetSailInfoApparentWind(out Vector3 wind))
                return;

            // A heading is judged against the true wind, as the response itself does; a wind angle is an apparent one.
            float ordered, orderedHeading;
            if (holdWindAngle)
            {
                ordered = playerSelectedWindAngle;
                if (!TryHullForwardToHelmHeading(ForwardForApparentWindAngle(wind, ordered), out orderedHeading))
                    return;
            }
            else
            {
                if (!TryGetTrueWind(out wind, out float boatSpeed) || !TryWindAngles(playerSelectedHeading, wind, out _, out ordered))
                    return;
                orderedHeading = playerSelectedHeading;
                limit = DestinationSteering.TrueWindLimit(limit, boatSpeed, wind.magnitude);
            }
            if (Mathf.Abs(ordered) >= limit)
                return;

            _closeOrder.Begin(CrewReactions.GameHoursNow);
            string how = _manoeuvre == HeadingManoeuvre.Wear ? "wear"
                : TurnsThroughTheWind(orderedHeading, holdWindAngle, out _) ? "tack" : "hold";
            float steered = autopilotEngaged && controller.TargetHeading.HasValue ? controller.TargetHeading.Value : GetCurrentHeading();
            double closer = TryWindAngles(steered, wind, out _, out float was) ? CloseWindOrder.PointsCloser(was, ordered) : 0;
            if (captains)
                _closeNews = new CloseNews { How = how, PointsCloser = closer };
            CrewDebugLog.Info("Piloting", "Ordered " + ordered.ToString("0") + " degrees off the wind, inside the Wind Response's "
                + limit.ToString("0") + " (" + how + ", " + closer.ToString("0.#") + " points closer); held for "
                + CloseWindOrder.PatienceHours.ToString("0") + " hours.");
        }

        // ------------------------------------------------------------------ Wind Response (heading orders)

        /// <summary>A new heading order from the Captain: judged afresh, so one given into the wind is steered as given for a while.</summary>
        private void NewHeadingOrder()
        {
            ClearWindResponse();
            windResponseArmed = false;
        }

        private void ClearWindResponse()
        {
            windResponseActive = false;
            _closeOrder.Clear();
            _closeNews = null;
            _manoeuvre = HeadingManoeuvre.None;
            _tackCommitUntil = float.NegativeInfinity;
            nextWindResponseEvalTime = 0f;
        }

        /// <summary>
        /// The Pilot's Wind Response policy changed: the pilot steers by the new limit at once. A heading order that already
        /// stood clear stays defended (so moving the limit while she's bearing off doesn't swing her back into the wind);
        /// one that hasn't is armed if it stands clear of the new limit.
        /// </summary>
        internal void OnWindResponsePolicyChanged()
        {
            if (holdDestination || holdWindAngle || !hasPlayerSelection || SteeredOut)
                return;
            if (VirtualCrewManager.Instance.ActivePilotTask != null)
                AimHeadingOrder(updateOnly: true);
        }

        /// <summary>
        /// Aims the helm for the Captain's heading order. Under the Wind Response policy, once the ordered heading has
        /// stood clear of the policy's limit, a wind that heads her is met as a destination's is: she beats on the tack
        /// she's on at the limit, and comes back to the ordered heading (tacking for it, if it has come clear on the other
        /// side) once the wind allows. A heading ordered inside the limit is steered as given for
        /// <see cref="CloseWindOrder.PatienceHours"/>, and is then met the same way.
        /// The ordered heading itself (<see cref="playerSelectedHeading"/>) never changes.
        /// </summary>
        internal void AimHeadingOrder(bool updateOnly)
        {
            nextWindResponseEvalTime = Time.time + WindResponseEvalIntervalSeconds;
            // Ordered closer to the wind than the policy likes, there's no room for the pilot's error.
            float helmHeading = PilotController.Normalize(playerSelectedHeading + (_closeOrder.Standing ? 0f : pilotHeadingError));
            bool wasActive = windResponseActive;
            windResponseActive = false;

            bool patienceOver = WindResponsePoints > 0 && _closeOrder.TakeLapse(CrewReactions.GameHoursNow);
            if (patienceOver)
            {
                CrewDebugLog.Info("Piloting", "Held too near the wind for " + CloseWindOrder.PatienceHours.ToString("0")
                    + " hours; the Wind Response takes over.");
                windResponseArmed = true;
                _manoeuvre = HeadingManoeuvre.None; // head to wind she may never have come round
            }

            // Ordered to tack or wear, that comes before the Wind Response until she is round.
            bool manoeuvred = _manoeuvre != HeadingManoeuvre.None;
            if (manoeuvred && TryHelmHeadingToHullForward(playerSelectedHeading, out Vector3 goalForward))
            {
                var step = StepManoeuvre(goalForward);
                if (step != ManoeuvreStep.Done)
                {
                    if (step == ManoeuvreStep.RunOff && TryGetSailInfoApparentWind(out Vector3 apparentWind)
                        && TryHullForwardToHelmHeading(ForwardForApparentWindAngle(apparentWind, 180f), out float downwind))
                    {
                        helmHeading = downwind;
                        windResponseActive = true; // off the ordered heading: a nudge is from the course she steers
                    }
                    nextWindResponseEvalTime = Time.time + WearEvalIntervalSeconds;
                    _windResponseHeading = helmHeading;
                    SteerTo(helmHeading, updateOnly);
                    return;
                }
                // Round: the order as any other, and nothing for the pilot to announce.
                wasActive = false;
            }

            int points = WindResponsePoints;
            if (points > 0 && TryHelmHeadingToHullForward(playerSelectedHeading, out Vector3 orderedForward)
                && TryDecideWindCourse(orderedForward, points * FirstOfficerSettings.DegreesPerPoint, out WindCourse wind))
            {
                if (_closeOrder.Standing)
                {
                    // The Captain's word stands for now.
                }
                else if (!windResponseArmed && wind.GoalClear)
                {
                    windResponseArmed = true;
                    CrewDebugLog.Debug("Piloting", "Wind Response: heading " + Cardinal(playerSelectedHeading + 90f)
                        + " stands clear of " + points + " points off the wind; the pilot will keep her off if it heads her.");
                }
                if (windResponseArmed)
                {
                    CommitTack(wind, "back to the ordered heading");
                    // Beating or wearing she steers the wind's course; tacking back, the ordered heading itself.
                    windResponseActive = wind.Course != DestinationCourse.Direct;
                    // Close to the wind the pilot steers by the luff, not the compass: no heading error.
                    if (wind.SteerByWind)
                        helmHeading = playerSelectedHeading;
                    if (windResponseActive && wind.Course != DestinationCourse.Tack
                        && TryHullForwardToHelmHeading(wind.Forward, out float course))
                        helmHeading = course;
                    if (wind.Course == DestinationCourse.Wear)
                        nextWindResponseEvalTime = Time.time + WearEvalIntervalSeconds;
                    AnnounceWindResponse(wasActive, wind, helmHeading, updateOnly, patienceOver);
                }
            }
            _windResponseHeading = helmHeading;

            // Without the policy (or before the heading has stood clear) the helm stays where the order put it; only a
            // response starting, steering or ending moves it.
            if (!updateOnly || windResponseActive || wasActive || windResponseArmed || manoeuvred)
                SteerTo(helmHeading, updateOnly);
        }

        // The pilot says so when the wind response turns her: headed (bearing off), freed (back on the order), a tack
        // or a wear. Only the response's own course changes are announced, not the Captain's order.
        private void AnnounceWindResponse(bool wasActive, WindCourse wind, float helmHeading, bool updateOnly, bool patienceOver)
        {
            if (!updateOnly)
                return;
            float turn = Mathf.Abs(Mathf.DeltaAngle(_windResponseHeading, helmHeading));
            string reason = null;
            if (wind.Course == DestinationCourse.Tack || wind.Course == DestinationCourse.Wear)
                reason = turn >= RerouteAnnounceDegrees ? (wind.Course == DestinationCourse.Wear ? "wear" : "tack") : null;
            else if (windResponseActive && !wasActive)
                reason = "headed";
            else if (!windResponseActive && wasActive)
                reason = "freed";
            if (reason == null)
                return;
            CrewDebugLog.Info("Piloting", "Wind Response (" + WindResponsePoints + " points): " + reason + ", "
                + Cardinal(_windResponseHeading + 90f) + " -> " + Cardinal(helmHeading + 90f)
                + " (ordered " + Cardinal(playerSelectedHeading + 90f) + ").");
            AnnounceReroute(new AutopilotRerouted
            {
                From = System.Math.Round(PilotController.Normalize(_windResponseHeading + 90f), 1),
                To = System.Math.Round(PilotController.Normalize(helmHeading + 90f), 1),
                Reason = reason,
                PatienceOver = patienceOver && reason == "headed",
            });
        }

        // The inverse of TryHullForwardToHelmHeading: a helm heading as a hull direction in the SailInfo boat's frame.
        internal bool TryHelmHeadingToHullForward(float helmHeading, out Vector3 hullForward)
        {
            // HeadingFromHorizontalForward measures from world +Z, turning about +Y: forward = (sin h, 0, cos h).
            hullForward = Quaternion.AngleAxis(helmHeading, Vector3.up) * Vector3.forward;
            Transform sailInfoBoat = GetSailInfoBoatTransform();
            Transform worldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (sailInfoBoat != null && worldBoat != null)
            {
                if (!TryHeadingFromForward(sailInfoBoat.forward, out float sailInfoHeading)
                    || !TryHeadingFromForward(worldBoat.transform.forward, out float worldHeading))
                    return false;
                hullForward = Quaternion.AngleAxis(-Mathf.DeltaAngle(sailInfoHeading, worldHeading), Vector3.up) * hullForward;
            }
            return true;
        }

        // Returns a random heading error based on the pilot's Intelligence.
        // Range = +/- (7 - Intelligence): lower Intelligence → larger potential error.
        internal float ComputePilotError()
        {
            var pilot = VirtualCrewManager.Instance.Pilot;
            if (pilot == null) return 0f;
            float range = Mathf.Max(0f, (6f - pilot.Intelligence) * 2f);
            return Random.Range(-range, range);
        }

        internal static bool TryHeadingFromForward(Vector3 forward, out float heading)
        {
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.001f)
            {
                heading = 0f;
                return false;
            }

            heading = HeadingFromHorizontalForward(forward.normalized);
            return true;
        }

        internal static float HeadingFromHorizontalForward(Vector3 forward)
        {
            return PilotController.Normalize(
                Vector3.SignedAngle(forward, Vector3.forward, -Vector3.up));
        }

        internal void ResetHeadingFilter()
        {
            headingBoat = null;
            hasFilteredHeading = false;
            headingFrame = -1;
            cachedHeading = 0f;
        }

    }
}
