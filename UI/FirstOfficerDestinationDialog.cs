using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Setting a destination through the First Officer, in person (the conversation of <see cref="NavigatorMapDialog"/>).
    /// Looking at a First Officer offers the key ("set a destination"). The First Officer asks which region, then
    /// which island, from the islands the navigator has charted or can place (<see cref="ChartDestinations"/>; and that can be steered for now: a full fix aboard,
    /// or the island in the lookout's sight). Where the Captain's soundings show a place to dock, they also ask when to hand
    /// command back: near the island, or only once docked there. Then the First Officer calls the pilot and the
    /// navigator by name, the navigator gives the initial heading, and the pilot acknowledges it.
    /// <para>
    /// While the lookout on watch is tracking land, the first question also offers to make for that
    /// (docs/LookoutDestination.md), navigator or not: the lookout then points it out in the navigator's place.
    /// </para>
    /// <para>
    /// Made fast, the crew put to sea first (docs/Departure.md): the First Officer says so, and calls the pilot and the
    /// navigator once she is out. The window's orders go the same way (<see cref="PutToSeaFirst(ChartIsland, DockingGoal?, Action)"/>).
    /// </para>
    /// </summary>
    internal sealed class FirstOfficerDestinationDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "Piloting";
        /// <summary>Seconds between one speaker finishing and the next starting, in the order exchange.</summary>
        private const float TurnPause = 0.5f;

        private sealed class Choice
        {
            public ChartIsland Island;
            public ChartRegion Region;
            /// <summary>Placed only to a zone: the order makes for its middle.</summary>
            public bool Zone;
            public string Text => Island.DisplayName + (Zone ? " (estimated position)" : "");
        }

        private static FirstOfficerDestinationDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._officer != null;

        /// <summary>The destination the last exchange ordered, so the navigator's usual course bark doesn't repeat it.</summary>
        internal static string Ordered { get; private set; }
        private static float _orderedAt = -100f;
        internal static bool JustOrdered(string destination) =>
            destination != null && destination == Ordered && Time.unscaledTime - _orderedAt < 15f;

        private Crewman _officer;
        private List<Choice> _choices = new List<Choice>();
        private List<ChartRegion> _regions = new List<ChartRegion>();
        private ChartRegion? _region;
        /// <summary>What the lookout was tracking when the Captain was asked: the last answer to the first question. Null when nothing.</summary>
        private LookoutMark _mark;
        /// <summary>The island picked, while the First Officer asks when to hand command back.</summary>
        private ChartIsland _island;
        private int _choice;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;
        private List<KitButton> _buttons;
        private string _hint;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "FirstOfficerDestinationDialog", this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        private static KeyboardShortcut Key => CrewKeys.Primary;
        private static string KeyName => Key.MainKey == KeyCode.None ? "?" : Key.MainKey.ToString();

        // ------------------------------------------------------------------ look and key

        private void Update()
        {
            _hint = null;
            if (_officer == null)
            {
                TickLook();
                return;
            }
            if (ConversationRules.MustEnd || !VirtualCrewManager.Instance.Crew.Contains(_officer))
            {
                Close();
                return;
            }
            if (ConversationRules.Leaving)
            {
                Cancel();
                return;
            }
            TickAsking();
        }

        private void TickLook()
        {
            var mgr = VirtualCrewManager.Instance;
            if (!ConversationRules.CanOffer(mgr))
                return;
            var c = CrewChats.LookedAt(mgr);
            if (c == null || c.Role != ShipRole.ChiefOfficer || (c.CurrentTask?.IsRest ?? false))
                return;
            // One of their docking charts in hand goes back to them, as a navigator's to a navigator.
            var chart = NavigatorMapService.HeldMap();
            bool returns = DockingSketches.IsDockingChart(chart);
            string what = returns ? "return the chart" : "set a destination";
            Action asked = returns ? (Action)(() => TakeBack(c, chart)) : () => Ask(c);
            _hint = KeyName + " " + what;
            CrewLookHint.Show(c, KeyName, what, asked);
            if (Key.MainKey != KeyCode.None && Key.IsDown())
                asked();
        }

        private static void TakeBack(Crewman officer, NavigatorMapItem chart)
        {
            if (NavigatorMapService.Instance.ReturnMap(chart)) Say(officer, "fo.docking_chart.return", CrewChats.Situation());
        }

        // ------------------------------------------------------------------ open and close

        /// <summary>
        /// The Captain asks <paramref name="officer"/> for a destination: the questions open, or the First Officer
        /// says why not. Returns what happened, for logs and the harness.
        /// </summary>
        internal static string AskFor(Crewman officer) => _instance == null ? "no dialog" : _instance.Ask(officer);

        private string Ask(Crewman officer)
        {
            var mgr = VirtualCrewManager.Instance;
            if (officer == null || _officer != null || !ConversationRules.CanBegin)
                return "busy";
            bool navigator = mgr.Crew.Any(c => c.Role == ShipRole.Navigator), pilot = mgr.Crew.Any(c => c.Role == ShipRole.Pilot);
            var mark = LookoutMark.Current();
            if (pilot && !navigator && mark == null && mgr.Lookout != null)
                return Say(officer, "fo.dest.mark.nothing", CrewChats.Situation().Set("lookout", mgr.Lookout.Name));
            if (!pilot || !navigator && mark == null)
                return Say(officer, "fo.dest.nocrew", CrewChats.Situation().Set("missing", !navigator && mark == null ? "navigator" : "pilot"));

            var plotted = navigator ? ChartDestinations.All(mgr.NavigatorLog) : new List<ChartDestination>();
            if (plotted.Count == 0 && mark == null)
                return Say(officer, "fo.dest.nofix", CrewChats.Situation());
            bool hasFix = mgr.TryGetNavigatorPosition(out _, out _);
            _choices = plotted
                .Where(i => hasFix || mgr.TryGetLookoutSightedIsland(i.Island.Key, out _))
                .Select(i => new Choice { Island = i.Island, Region = RegionOf(i.RegionKey), Zone = i.Zone })
                .ToList();
            if (_choices.Count == 0 && mark == null)
                return Say(officer, "fo.dest.noposition", CrewChats.Situation());
            _mark = mark;
            _regions = ChartRegions.Present(_choices, ch => ch.Region);

            _officer = officer;
            _region = null;
            _island = null;
            _choice = 0;
            _controls.Take();
            Changed();
            Say(officer, _regions.Count > 0 ? "fo.dest.ask.region" : "fo.dest.ask.mark", CrewChats.Situation());
            CrewDebugLog.Debug(Phase, "Asking " + officer.Name + " for a destination (" + _choices.Count + " islands in "
                + _regions.Count + " regions" + (mark != null ? ", and the lookout's " + mark.Key + ", " + mark.Description : "") + ").");
            return "asking region";
        }

        private void Close()
        {
            _controls.GiveBack();
            _officer = null;
            _region = null;
            _mark = null;
            _island = null;
            _choices = new List<Choice>();
            _regions = new List<ChartRegion>();
            _buttons = null;
            if (_window) _window.Hide();
        }

        private void Cancel()
        {
            var officer = _officer;
            Close();
            if (officer != null) Say(officer, "fo.dest.cancel", CrewChats.Situation());
        }

        /// <summary>The conversation moved on: the window shows the new question.</summary>
        private void Changed()
        {
            _shape++;
            if (_window) _window.Show();
        }

        // ------------------------------------------------------------------ asking

        private string Question => _region == null ? (_regions.Count > 0 ? "Which region, " + CrewSpeech.Title + "?" : "Where to, " + CrewSpeech.Title + "?")
            : _island == null ? "Which island?"
            : "When shall we return command to you, " + CrewSpeech.Title + "?";

        private List<string> Options => _region == null
            ? _regions.Select(ChartRegions.Name)
                .Concat(_mark != null ? new[] { "Let's aim for what the lookout is tracking (" + _mark.Description + ")" } : new string[0]).ToList()
            : _island == null ? Islands(_region.Value).Select(ch => ch.Text).ToList()
            : DockingSurvey.HandBacks(_island.Key).Select(DockingSurvey.HandBackName).ToList();

        private List<Choice> Islands(ChartRegion region) =>
            _choices.Where(ch => ch.Region == region).OrderBy(ch => ch.Island.DisplayName).ToList();

        private void TickAsking()
        {
            int n = Options.Count;
            if (n == 0)
                return;
            _choice = ConversationRules.Moved(_choice, n);
            if (ConversationRules.Answering())
                Answer(_choice);
            else if (ConversationRules.GoingBack())
                Back();
        }

        private void Answer(int choice)
        {
            if (_region == null)
            {
                if (_mark != null && choice == _regions.Count)
                {
                    var officer = _officer;
                    var mark = _mark;
                    Close();
                    if (!PutToSeaFirst(officer, mark, () => OrderMark(officer, mark)))
                        OrderMark(officer, mark);
                    return;
                }
                if (choice < 0 || choice >= _regions.Count) return;
                _region = _regions[choice];
                _choice = 0;
                Changed();
                Say(_officer, "fo.dest.ask.island", CrewChats.Situation().Set("region", ChartRegions.Name(_region.Value)));
                return;
            }
            if (_island != null)
            {
                var goals = DockingSurvey.HandBacks(_island.Key);
                if (choice < 0 || choice >= goals.Count) return;
                Send(_island, goals[choice]);
                return;
            }
            var islands = Islands(_region.Value);
            if (choice < 0 || choice >= islands.Count) return;
            var island = islands[choice].Island;
            if (DockingSurvey.HandBacks(island.Key).Count < 2)
            {
                Send(island, null);
                return;
            }
            _island = island;
            _choice = 0;
            Changed();
            Say(_officer, "fo.dest.ask.handback", CrewChats.Situation().Set("destination", island.DisplayName));
        }

        private void Send(ChartIsland island, DockingGoal? dock)
        {
            var officer = _officer;
            Close();
            if (!PutToSeaFirst(officer, island, dock, () => Order(officer, island, dock)))
                Order(officer, island, dock);
        }

        private void Back()
        {
            if (_region == null)
            {
                Cancel();
                return;
            }
            if (_island != null)
            {
                _choice = Math.Max(0, Islands(_region.Value).FindIndex(ch => ch.Island == _island));
                _island = null;
                Changed();
                return;
            }
            _choice = Math.Max(0, _regions.IndexOf(_region.Value));
            _region = null;
            Changed();
        }

        // ------------------------------------------------------------------ the order

        /// <summary>
        /// Made fast, or already putting to sea, the First Officer's order for <paramref name="island"/> waits until she is
        /// out. False when there is no need to go out first, and the order is to be given now.
        /// <paramref name="otherwise"/> gives it when they can't put to sea after all (the Captain is told why).
        /// </summary>
        private bool PutToSeaFirst(Crewman officer, ChartIsland island, DockingGoal? dock, Action otherwise) =>
            PutToSeaFirst(officer, island.Key, island.DisplayName,
                () => CrewCommands.SetDestination(CommandSource.Player("First Officer"), island.Key, island.DisplayName, island.Latitude, island.Longitude, dock),
                fo =>
                {
                    var mgr = VirtualCrewManager.Instance;
                    if (!mgr.TryGetNavigatorPosition(out _, out _) && !mgr.TryGetLookoutSightedIsland(island.Key, out _)) return false;
                    Order(fo, island, dock, underWay: true);
                    return true;
                }, otherwise);

        private bool PutToSeaFirst(Crewman officer, LookoutMark mark, Action otherwise) =>
            PutToSeaFirst(officer, mark.Key, mark.DestinationName,
                () => CrewCommands.SetDestinationMark(CommandSource.Player("First Officer"), mark.Key, mark.DestinationName),
                fo =>
                {
                    mark.SightAgain();
                    OrderMark(fo, mark, underWay: true);
                    return true;
                }, otherwise);

        /// <summary>The same for the Set Destination window, whose orders are given without a word when she is at sea.</summary>
        internal static bool PutToSeaFirst(ChartIsland island, DockingGoal? dock, Action otherwise) =>
            _instance != null && _instance.PutToSeaFirst(VirtualCrewManager.Instance.FirstOfficer, island, dock, otherwise);

        internal static bool PutToSeaFirst(LookoutMark mark, Action otherwise) =>
            _instance != null && _instance.PutToSeaFirst(VirtualCrewManager.Instance.FirstOfficer, mark, otherwise);

        private static bool PutToSeaFirst(Crewman officer, string key, string name, Func<bool> give, Func<Crewman, bool> onceOut, Action otherwise)
        {
            var order = PutToSeaOrder.Current;
            if (order == null) return false;
            // Bound for the island she is tied up at, there is nothing to go out for.
            if (!order.Active && (!DockingOrder.TiedUp() || DockingSurvey.IslandHere(out _) == key)) return false;
            // Ashore on leave, all hands return first.
            ShoreLeave.RecallThen(() =>
            {
                if (!GiveAndPutToSea(order, officer, key, name, give, onceOut)) otherwise();
            }, "Set Destination");
            return true;
        }

        private static bool GiveAndPutToSea(PutToSeaOrder order, Crewman officer, string key, string name, Func<bool> give, Func<Crewman, bool> onceOut)
        {
            var mgr = VirtualCrewManager.Instance;
            var source = CommandSource.Player("First Officer");
            if (mgr.ActivePilotTask == null)
                CrewCommands.PostPilot(source, mgr.FreshestCrewman(ShipRole.Pilot));
            // The destination first: the way out is planned for the side it lies on, and the pilot makes for it once she is out.
            Ordered = name;
            _orderedAt = Time.unscaledTime;
            if (!give() || !BoundFor(key))
            {
                Ordered = null;
                return false;
            }
            if (!order.Active && !CrewCommands.PutToSea(source)) return false;
            order.OnceOut = () =>
            {
                var fo = officer != null && mgr.Crew.Contains(officer) && ChatterSystem.CanTalk(officer) ? officer
                    : mgr.FirstOfficers.FirstOrDefault(ChatterSystem.CanTalk);
                return CrewSpeech.Enabled && fo != null && BoundFor(key) && onceOut(fo);
            };

            bool tied = DockingOrder.TiedUp();
            var ctx = CrewChats.Situation().Set("destination", name).Set("tied", tied ? "yes" : "no");
            if (CrewSpeech.Enabled && officer != null && !(officer.CurrentTask?.IsRest ?? false))
            {
                var said = new List<string>();
                Speak(officer, "fo.dest.depart", ctx, 0f, said);
                CrewDebugLog.Debug(Phase, "order: " + string.Join(" | ", said.ToArray()));
            }
            else
                DockingOrder.Call("fo.dest.depart", ctx, (tied ? "The crew will cast off and make open water, then head for " : "Once in open water, the crew will head for ") + name + ".",
                    ShipRole.ChiefOfficer, ShipRole.Pilot);
            return true;
        }

        private static bool BoundFor(string key)
        {
            var ap = Autopilot.Instance;
            return ap != null && ap.HasDestination && ap.destinationKey == key;
        }

        /// <summary>
        /// The First Officer orders the course for <paramref name="island"/>: the pilot is posted if nobody steers,
        /// the First Officer calls the pilot and navigator and the navigator gives the heading; only then is the
        /// destination set (so the pilot turns when told) and the pilot acknowledges the heading they take.
        /// <paramref name="underWay"/>: just out of harbour, with the pilot making for it already.
        /// </summary>
        private string Order(Crewman officer, ChartIsland island, DockingGoal? dock, bool underWay = false)
        {
            var mgr = VirtualCrewManager.Instance;
            var source = CommandSource.Player("First Officer");
            if (!mgr.TryGetNavigatorPosition(out _, out _) && !mgr.TryGetLookoutSightedIsland(island.Key, out _))
                return Say(officer, "fo.dest.noposition", CrewChats.Situation());
            if (mgr.ActivePilotTask == null)
                CrewCommands.PostPilot(source, mgr.FreshestCrewman(ShipRole.Pilot));

            var pilot = mgr.Pilot ?? mgr.FreshestCrewman(ShipRole.Pilot);
            var navigator = mgr.Navigator;
            bool navigatorAnswers = navigator != null && ChatterSystem.CanTalk(navigator);

            var ctx = CrewChats.Situation().Set("destination", island.DisplayName);
            if (pilot != null) ctx.Set("pilot", pilot.Name);
            if (navigator != null) ctx.Set("navigator", navigator.Name);
            ctx.Set("navigator_answers", navigatorAnswers ? "yes" : "no");
            if (TryInitialCourse(island, out double bearing, out double miles))
                ctx.Set("direction", CompassWords.Point16(bearing)).Set("distance", Math.Round(miles).ToString("0"));

            var said = new List<string>();
            float at = Speak(officer, "fo.dest.order", ctx, 0f, said);
            if (navigatorAnswers)
                at = Speak(navigator, "fo.dest.heading", ctx, at + TurnPause, said);
            StartCoroutine(SetCourseAfter(at + TurnPause, officer, pilot, island.DisplayName, underWay ? island.Key : null, () =>
            {
                Ordered = island.DisplayName;
                _orderedAt = Time.unscaledTime;
                if (CrewCommands.SetDestination(source, island.Key, island.DisplayName, island.Latitude, island.Longitude, dock))
                    return true;
                Ordered = null;
                return false;
            }, "fo.dest.noposition", "fo.dest.ack", ctx));
            string text = "order: " + string.Join(" | ", said.ToArray());
            CrewDebugLog.Debug(Phase, text);
            return text;
        }

        /// <summary>
        /// The First Officer orders the course for the land the lookout is tracking: they call the pilot and the lookout,
        /// the lookout points it out, and only then is it the destination and the pilot acknowledges it. The mark is the
        /// one the Captain chose, whatever the lookout has seen since. <paramref name="underWay"/> as for <see cref="Order"/>.
        /// </summary>
        private string OrderMark(Crewman officer, LookoutMark mark, bool underWay = false)
        {
            var mgr = VirtualCrewManager.Instance;
            var source = CommandSource.Player("First Officer");
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (boat != null && LookoutMark.Reached(DockingSurvey.FindIsland(mark.Key), boat.position))
                return Say(officer, "fo.dest.mark.close", CrewChats.Situation());
            if (mgr.ActivePilotTask == null)
                CrewCommands.PostPilot(source, mgr.FreshestCrewman(ShipRole.Pilot));

            var pilot = mgr.Pilot ?? mgr.FreshestCrewman(ShipRole.Pilot);
            var lookout = mgr.Lookout;
            bool lookoutAnswers = lookout != null && ChatterSystem.CanTalk(lookout);

            var ctx = CrewChats.Situation().Set("direction", mark.Direction).Set("named", mark.Named ? "yes" : "no")
                .Set("lookout_answers", lookoutAnswers ? "yes" : "no");
            if (mark.Named) ctx.Set("island", mark.Name);
            if (pilot != null) ctx.Set("pilot", pilot.Name);
            if (lookout != null) ctx.Set("lookout", lookout.Name);

            var said = new List<string>();
            float at = Speak(officer, "fo.dest.mark.order", ctx, 0f, said);
            if (lookoutAnswers)
                at = Speak(lookout, "fo.dest.mark.sighting", ctx, at + TurnPause, said);
            StartCoroutine(SetCourseAfter(at + TurnPause, officer, pilot, mark.DestinationName, underWay ? mark.Key : null,
                () => CrewCommands.SetDestinationMark(source, mark.Key, mark.DestinationName), "fo.dest.mark.nopilot", "fo.dest.mark.ack", ctx));
            string text = "order: " + string.Join(" | ", said.ToArray());
            CrewDebugLog.Debug(Phase, text);
            return text;
        }

        /// <summary>
        /// Once the heading has been given: <paramref name="give"/> sets the destination and the pilot acknowledges it
        /// (<paramref name="ackKey"/>); if it can't be set, the First Officer says why not (<paramref name="failKey"/>).
        /// With <paramref name="underWayFor"/> the pilot is making for that land already: nothing is set, and nothing more is
        /// said if the Captain has ordered otherwise meanwhile.
        /// </summary>
        private static System.Collections.IEnumerator SetCourseAfter(float seconds, Crewman officer, Crewman pilot, string destination, string underWayFor, Func<bool> give,
            string failKey, string ackKey, LineContext ctx)
        {
            yield return new WaitForSecondsRealtime(seconds);
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null)
                yield break;
            if (underWayFor != null && (!BoundFor(underWayFor) || !Autopilot.Instance.autopilotEngaged))
                yield break;
            if (underWayFor == null && !give())
            {
                Say(officer, failKey, CrewChats.Situation());
                yield break;
            }
            if (underWayFor == null)
                CrewDebugLog.Debug(Phase, officer.Name + " set destination '" + destination + "'.");

            // The heading the pilot actually takes: the island's bearing, or the close-hauled course when it's upwind.
            var ap = Autopilot.Instance;
            bool beating = ap != null && ap.destinationBeating;
            ctx.Set("beating", beating ? "yes" : "no");
            if (ap != null)
                ctx.Set("heading", CompassWords.Point16(PilotController.Normalize(ap.playerSelectedHeading + 90f)));
            pilot = mgr.Pilot ?? pilot;
            if (pilot != null && ChatterSystem.CanTalk(pilot))
            {
                var said = new List<string>();
                Speak(pilot, ackKey, ctx, 0f, said);
                CrewDebugLog.Debug(Phase, "order: " + string.Join(" | ", said.ToArray()));
            }
        }

        /// <summary>
        /// The navigator's initial course to the island: from the boat when the lookout has it in sight, else from
        /// the dead reckoning or last fix aboard, whichever is later (the same sources the pilot steers by).
        /// </summary>
        private static bool TryInitialCourse(ChartIsland island, out double bearing, out double miles)
        {
            var mgr = VirtualCrewManager.Instance;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (boat != null && mgr.TryGetLookoutSightedIsland(island.Key, out Vector3 world))
            {
                Vector3 to = world - boat.position;
                to.y = 0f;
                bearing = ShipWatch.Bearing(to);
                miles = to.magnitude / 9000f * NavigatorMapRules.MilesPerDegree;
                return true;
            }
            if (mgr.TryGetNavigatorPosition(out float lat, out float lon))
            {
                bearing = NavigatorMapRules.Bearing(lat, lon, island.Latitude, island.Longitude);
                miles = NavigatorMapRules.DistanceMiles(lat, lon, island.Latitude, island.Longitude);
                return true;
            }
            bearing = miles = 0;
            return false;
        }

        // ------------------------------------------------------------------ regions

        internal static ChartRegion RegionOf(ChartIsland island) => RegionOf(island?.Key);

        internal static ChartRegion RegionOf(string islandKey) => IslandNaming.RegionOf(islandKey);

        // ------------------------------------------------------------------ speech
        // The whole exchange is yelled (loud): heard and shown wherever the Captain is, so a pilot at a helm the deck
        // test puts on another deck from the Captain still answers.

        private static float Speak(Crewman c, string key, LineContext ctx, float delay, List<string> said)
        {
            var line = CrewSpeech.Picker.Pick(key, ctx.WithSpeaker(c, CrewSpeech.IsFemale(c)));
            if (line == null)
            {
                said.Add(c.Name + ": no line in [" + key + "] fits");
                return delay;
            }
            said.Add(c.Name + ": " + line.Text);
            return ChatterSystem.SayParts(c, line.Parts, key, delay, loud: true);
        }

        private static string Say(Crewman c, string key, LineContext ctx)
        {
            if (c == null) return "nobody";
            string result = ChatterSystem.TrySay(c, key, ctx, 1.0, null, 0, force: true, loud: true);
            CrewDebugLog.Debug(Phase, key + " " + c.Name + ": " + result);
            return result;
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => ConversationRules.Title(_officer, "First Officer", "Destination");
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 520f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            if (_officer == null)
                return;
            window.Question(body, Question);
            _buttons = window.Options(body, Options, i =>
            {
                _choice = i;
                Answer(i);
            });
        }

        void IConversationView.Refresh(ConversationWindow window) => window.Choose(_buttons, _choice);

        void IConversationView.CloseClicked() => Cancel();

        // ------------------------------------------------------------------ harness

        /// <summary>Harness: where the dialog is ("closed", "region (choice 0): Al'Ankh, Aestrin", "island ...").</summary>
        internal static string State() =>
            _instance == null ? "no dialog" :
            _instance._officer == null ? "closed" + (_instance._hint != null ? " (hint: " + _instance._hint + ")" : "") :
            (_instance._region == null ? "region" : _instance._island != null ? "hand back at " + _instance._island.DisplayName
                : "island in " + ChartRegions.Name(_instance._region.Value))
                + " (choice " + _instance._choice + "): " + string.Join(", ", _instance.Options.ToArray());

        /// <summary>Harness: open the questions with the First Officer, as the key does.</summary>
        internal static string HarnessAsk() => AskFor(VirtualCrewManager.Instance?.FirstOfficer);

        /// <summary>Harness: answer the current question with option <paramref name="choice"/>.</summary>
        internal static string HarnessAnswer(int choice)
        {
            if (_instance == null || _instance._officer == null) return State();
            _instance._choice = choice;
            _instance.Answer(choice);
            return State();
        }

        internal static string HarnessCancel()
        {
            _instance?.Cancel();
            return State();
        }
    }
}
