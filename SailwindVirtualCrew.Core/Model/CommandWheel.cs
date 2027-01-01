using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>Which wheel a looked-at sail gets.</summary>
    public enum WheelSailKind
    {
        /// <summary>One sheet (gaff, lateen, spanker): Hard to Let Fly.</summary>
        SingleSheet,
        /// <summary>Port and starboard sheets, no Ahead (jibs, staysails); Trim and Let Fly either side of the top.</summary>
        Jib,
        /// <summary>Port and starboard sheets with Ahead at the bottom.</summary>
        Square,
        /// <summary>
        /// A Breathing Lateens lateen: the single-sheet orders, Dip, then yard pitch and sheet ease, each set of
        /// orders in a group of its own (<see cref="WheelOption.Group"/>; Dip stands alone).
        /// </summary>
        Lateen,
    }

    /// <summary>What colours a slice's rim.</summary>
    public enum WheelRim
    {
        None,
        Port,
        Starboard,
        /// <summary>A grey from black (Hard, shade 0) to white (Let Fly, shade 1).</summary>
        Shade,
    }

    /// <summary>A crew role an option needs before it is offered.</summary>
    public enum WheelRequirement
    {
        None,
        /// <summary>Someone aboard who takes deckhand work (sails).</summary>
        Deckhand,
        /// <summary>A pilot at the helm or one who can be posted there.</summary>
        Pilot,
    }

    public enum WheelAction
    {
        Halyard,
        SimpleSheet,
        DualSheet,
        /// <summary>A deckhand reads the wind and trims the jib's sheets (the crew window's Trim).</summary>
        JibTrim,
        /// <summary>Breathing Lateens yard pitch: 0 peak lowered (horizontal), 1 peak raised (vertical).</summary>
        LateenPitch,
        /// <summary>Breathing Lateens sheet ease: 0 sheeted flat, 1 fully eased (scooped).</summary>
        LateenEase,
        /// <summary>Breathing Lateens: dip the yard across the mast to the other side.</summary>
        LateenDip,
        TakeMyHeading,
        /// <summary>Tie that side's lines, or cast them off if tied (<see cref="WheelOption.Starboard"/> picks the side).</summary>
        Moor,
        /// <summary>Moored: the deckhands shorten the lines to bring the hull close alongside the dock.</summary>
        HeaveIn,
        /// <summary>Push the ship off the dock on that side (<see cref="WheelOption.Starboard"/> picks it).</summary>
        ShoveOff,
        /// <summary>Moored: make sail, cast off, shove off and take her out to open water (docs/Departure.md).</summary>
        PutToSea,
        BelayPutToSea,
        /// <summary>Drop the anchor (<see cref="WheelOption.Target"/> 1) or raise it (0).</summary>
        Anchor,
        FurlAll,
        /// <summary>Every sail is furled: set them all full.</summary>
        DeployAll,
        SellCargo,
        /// <summary>Sell only what a trade plan bought to be sold at this port.</summary>
        SellPlan,
        LoadCargo,
        /// <summary>The quartermaster has the deckhands bring the food on a Terra Incognita island aboard.</summary>
        ScavengeIsland,
        /// <summary>The lookout on watch gives their full report (every landmass in sight, one to a line).</summary>
        LookoutReport,
        /// <summary>The pilot at the helm gives their full report (heading, wind, and the destination when holding for one).</summary>
        PilotReport,
        /// <summary>The navigator gives their full report (fix, log speed, course made good, and the destination).</summary>
        NavigatorReport,
        /// <summary>The supercargo gives their full report (the trade cargo aboard, what was paid for it and its weight).</summary>
        SupercargoReport,
        /// <summary>The Captain tells the crew they're going for a swim: no man-overboard rescue for a while.</summary>
        GoForSwim,
        /// <summary>The whole crew go ashore on leave (docs/ShoreLeave.md).</summary>
        ShoreLeave,
        /// <summary>Shore leave ends: everyone back aboard.</summary>
        AllHandsReturn,
        /// <summary>Take the Captain's heading bow through the wind, whatever the Changing Tack policy.</summary>
        TackToHeading,
        /// <summary>Take it the long way round, stern through the wind, whatever the policy.</summary>
        WearToHeading,
        /// <summary>Opens the wheel of crew reports (<see cref="WheelOption.Children"/>).</summary>
        Reports,
        /// <summary>On a secondary wheel: back to the wheel it came from.</summary>
        Back,
        /// <summary>A deckhand swims the anchor out to the water looked at, and the crew haul her to it (docs/Kedging.md).</summary>
        KedgeHere,
        StopKedging,
        /// <summary>Orders for the ship of the flotilla looked at (<see cref="CommandWheel.FlotillaOptions"/>).</summary>
        FlotillaFollow,
        FlotillaStop,
        FlotillaReturnHome,
        FlotillaLoad,
        FlotillaSell,
        /// <summary>She stops loading or selling.</summary>
        FlotillaStopCargo,
    }

    /// <summary>Where an option asks to sit on a wheel that is arranged (<see cref="CommandWheel.Arrange"/>).</summary>
    public enum WheelPlace
    {
        /// <summary>Wherever there is room.</summary>
        Anywhere,
        Top,
        Right,
        Bottom,
        Left,
    }

    /// <summary>What a mooring side can do now.</summary>
    public enum WheelMooring
    {
        None,
        Moor,
        Unmoor,
    }

    /// <summary>What the anchor can do now.</summary>
    public enum WheelAnchor
    {
        None,
        Drop,
        Raise,
    }

    /// <summary>What the shore leave slot offers now.</summary>
    public enum WheelShoreLeave
    {
        None,
        /// <summary>Moored, or anchored where the crew can land: give the crew leave.</summary>
        Give,
        /// <summary>The crew are on leave: call them back.</summary>
        Recall,
    }

    /// <summary>The ship as the open-view wheel needs to know it; filled in by the plugin when the wheel opens.</summary>
    public sealed class OpenViewState
    {
        public WheelMooring PortMooring;
        public WheelMooring StarboardMooring;
        public WheelAnchor Anchor;
        /// <summary>Moored, with no heave already under way: the lines can be hove in.</summary>
        public bool CanHeaveIn;
        /// <summary>Not moored, with a bollard close beside the hull to port: she can be shoved off from it.</summary>
        public bool CanShoveOffPort;
        /// <summary>The same, to starboard.</summary>
        public bool CanShoveOffStarboard;
        /// <summary>Made fast where the Captain has a sounding, with the crew to take her out to sea.</summary>
        public bool CanPutToSea;
        /// <summary>The crew are putting to sea.</summary>
        public bool PuttingToSea;
        /// <summary>Any sail is set at all (partly or fully).</summary>
        public bool AnySailSet;
        /// <summary>There are sails aboard to set, and every one is furled.</summary>
        public bool AllSailsFurled;
        /// <summary>Moored with a supercargo aboard, and cargo aboard the trader nearby would buy.</summary>
        public bool CanSell;
        /// <summary>Some of that cargo was bought by a trade plan to be sold here: All and Plan are offered over Sell Cargo.</summary>
        public bool CanSellPlan;
        /// <summary>Moored with a supercargo aboard, and the player's cargo on the dock to load.</summary>
        public bool CanLoad;
        /// <summary>
        /// Moored or anchored with a quartermaster awake, looking at a Terra Incognita island with food on it to
        /// bring aboard.
        /// </summary>
        public bool CanScavenge;
        /// <summary>A lookout is on watch, to give a report.</summary>
        public bool LookoutOnWatch;
        /// <summary>A pilot is at the helm, to give a report.</summary>
        public bool PilotOnDuty;
        /// <summary>A navigator is aboard and awake, to give a report.</summary>
        public bool NavigatorAwake;
        /// <summary>A supercargo is aboard and awake, to give a report.</summary>
        public bool SupercargoAwake;
        /// <summary>The player is looking down at open water (nothing solid between them and the waves).</summary>
        public bool LookingAtSea;
        /// <summary>
        /// The short way to the heading looked at takes the bow through the wind (and she is free to turn): Tack and
        /// Wear are offered over Take My Heading.
        /// </summary>
        public bool HeadingAcrossWind;
        /// <summary>The heading looked at, for the captions ("south-west").</summary>
        public string HeadingName;
        /// <summary>Shore leave: offered, under way (orders that need crew aboard are not offered then), or neither.</summary>
        public WheelShoreLeave ShoreLeave;
        /// <summary>The anchor is stowed and the ship still, and the Captain is looking at water: the anchor can be taken out there.</summary>
        public bool CanKedge;
        /// <summary>How far from the bow the anchor will go (metres).</summary>
        public float KedgeDistance;
        /// <summary>What keeps it from going where the Captain looked, when it goes short of there or past it.</summary>
        public KedgeLimit KedgeLimit;
        /// <summary>Why the anchor can't be taken out that way; the order is still offered, and says so.</summary>
        public KedgeRefusal KedgeRefusal;
        /// <summary>The ship is being kedged (or the anchor is on its way out).</summary>
        public bool Kedging;
    }

    /// <summary>One slice of the command wheel and the order it gives.</summary>
    public sealed class WheelOption
    {
        public string Id;
        /// <summary>First line of the label (big when it is a short fraction).</summary>
        public string Top;
        /// <summary>Second line of the label.</summary>
        public string Sub;
        /// <summary>Both lines at the same size (a phrase rather than a value and its side).</summary>
        public bool EvenLines;
        /// <summary>The order as the caption and the log say it ("Sheet 3/4 port").</summary>
        public string Order;
        /// <summary>The order in the crew window's words, for the task's name ("1/2 Port", "Let Fly", "Reef").</summary>
        public string Short;
        public WheelRim Rim;
        public float Shade;
        public WheelRequirement Requires;
        public WheelAction Action;
        /// <summary>Halyard: 0 reefed, 1 fully set. Simple sheet: 0 hard, 1 let fly. Dual sheet: the port sheet.</summary>
        public float Target;
        /// <summary>Dual sheet: the starboard sheet.</summary>
        public float StarboardTarget;
        /// <summary>Moor, Shove Off: the starboard side.</summary>
        public bool Starboard;
        /// <summary>Where it asks to sit on an arranged wheel.</summary>
        public WheelPlace Place;
        /// <summary>
        /// Related orders: options with the same group sit next to each other on an arranged wheel, and a run of
        /// neighbouring slices in one group is drawn inside one shared border.
        /// </summary>
        public string Group;
        /// <summary>
        /// How much of the wheel its slice takes beside the others (2: twice an ordinary one). Worked out by
        /// <see cref="CommandWheel.ArrangeTopToBottom"/>, never set by hand.
        /// </summary>
        public float Share { get; internal set; } = 1f;
        /// <summary>Variants of this order on smaller slices outside its own, anticlockwise end first; null for none.</summary>
        public List<WheelOption> Outer;
        /// <summary>The orders on the secondary wheel this slice opens; null when it gives an order itself.</summary>
        public List<WheelOption> Children;

        /// <summary>Worked by holding the cursor on it: releasing the button there gives no order.</summary>
        public bool Hold => Children != null || Action == WheelAction.Back;
    }

    /// <summary>
    /// The hold-right-click command wheel's contents and geometry, with no Unity in it: which orders a target offers,
    /// how the slices reflow when some cannot be carried out, which slice the cursor picks, and which slice matches
    /// a sail's current trim. Angles are degrees clockwise from straight up, as the player sees the screen.
    /// </summary>
    public static class CommandWheel
    {
        /// <summary>Seconds the button is held before the wheel opens.</summary>
        public const float OpenDelaySeconds = 0.5f;

        /// <summary>A halyard at least this far out counts as fully set (the top slice then offers Reef).</summary>
        public const float FullySetThreshold = 0.98f;

        /// <summary>How close the sheets must be to an option's targets for that option to be marked as current.</summary>
        public const float CurrentTolerance = 0.06f;

        /// <summary>No index: the cursor is on the centre (Cancel), or the wheel is empty.</summary>
        public const int Cancel = -1;

        private static readonly string[] Fractions = { "1/4", "1/2", "3/4" };

        // ------------------------------------------------------------------ contents

        /// <summary>
        /// Every order for a sail of this kind, clockwise from the top, before availability is applied.
        /// <paramref name="halyardSet"/> is how far the sail is set (0 reefed, 1 fully set).
        /// Without <paramref name="quarters"/> a square sail has no 1/4 and 3/4 positions: as pictures they look alike on
        /// a yard that turns only a little (<see cref="SailPictures.NineSteps"/>).
        /// </summary>
        public static List<WheelOption> SailOptions(WheelSailKind kind, float halyardSet, bool quarters = true)
        {
            var list = new List<WheelOption> { ReefOrDeploy(halyardSet) };
            if (kind == WheelSailKind.Lateen)
            {
                // The vanilla lateen's orders, Dip on its own, then pitch and ease: three groups round the wheel.
                list = SailOptions(WheelSailKind.SingleSheet, halyardSet);
                foreach (var option in list)
                    option.Group = SailGroup;
                list.Add(new WheelOption
                {
                    Id = "dip", Top = "DIP", Sub = "YARD", Order = "Dip the yard", Short = "Dip Yard",
                    Requires = WheelRequirement.Deckhand, Action = WheelAction.LateenDip,
                });
                list.Add(Lateen(WheelAction.LateenPitch, "pitch_h", "HORIZ.", "PITCH", "Pitch: horizontal", "Horizontal", 0f));
                for (int i = 0; i < 3; i++)
                    list.Add(Lateen(WheelAction.LateenPitch, "pitch_" + (i + 1), Fractions[i], "PITCH", "Pitch: " + Fractions[i], Fractions[i], (i + 1) * 0.25f));
                list.Add(Lateen(WheelAction.LateenPitch, "pitch_v", "VERT.", "PITCH", "Pitch: vertical", "Vertical", 1f));
                list.Add(Lateen(WheelAction.LateenEase, "ease_flat", "FLAT", "EASE", "Ease: flat", "Flat", 0f));
                for (int i = 0; i < 3; i++)
                    list.Add(Lateen(WheelAction.LateenEase, "ease_" + (i + 1), Fractions[i], "EASE", "Ease: " + Fractions[i], Fractions[i], (i + 1) * 0.25f));
                list.Add(Lateen(WheelAction.LateenEase, "ease_scoop", "SCOOPED", "EASE", "Ease: scooped", "Scooped", 1f));
                return list;
            }
            if (kind == WheelSailKind.SingleSheet)
            {
                list.Add(Simple("hard", "HARD", "SHEET", "Sheet hard", "Hard", 0f));
                for (int i = 0; i < 3; i++)
                    list.Add(Simple("ease" + (i + 1), Fractions[i], "EASED", "Ease sheet to " + Fractions[i], Fractions[i], (i + 1) * 0.25f));
                list.Add(Simple("fly", "LET", "FLY", "Let fly", "Let Fly", 1f));
                return list;
            }

            // Starboard runs clockwise from the top (Full, 3/4, 1/2, 1/4); port mirrors it counter-clockwise, so
            // in clockwise order port comes 1/4, 1/2, 3/4, Full. A square sail puts Ahead between them at the bottom.
            // A jib puts Trim to the right of the top slice and Let Fly to its left, which keeps the sides mirrored.
            if (kind == WheelSailKind.Jib)
                list.Add(new WheelOption
                {
                    Id = "trim", Top = "TRIM", Sub = "SAIL", Order = "Trim", Short = "Trim",
                    Requires = WheelRequirement.Deckhand, Action = WheelAction.JibTrim,
                });
            int by = kind == WheelSailKind.Square && !quarters ? 2 : 1;
            for (int step = 4; step >= 1; step -= by)
                list.Add(Dual(kind, starboard: true, step));
            if (kind == WheelSailKind.Square)
                list.Add(new WheelOption
                {
                    Id = "ahead", Top = "AHEAD", Sub = "SQUARE", Order = "Square ahead", Short = "Ahead",
                    Requires = WheelRequirement.Deckhand, Action = WheelAction.DualSheet, Target = 0.5f, StarboardTarget = 0.5f,
                });
            for (int step = by; step <= 4; step += by)
                list.Add(Dual(kind, starboard: false, step));
            if (kind == WheelSailKind.Jib)
                list.Add(new WheelOption
                {
                    Id = "fly", Top = "LET", Sub = "FLY", Order = "Let fly", Short = "Let Fly", Rim = WheelRim.Shade, Shade = 1f,
                    Requires = WheelRequirement.Deckhand, Action = WheelAction.DualSheet, Target = 1f, StarboardTarget = 1f,
                });
            return list;
        }

        /// <summary>
        /// Orders when the player is looking at nothing in particular, in priority order (the first placed first when
        /// <see cref="Arrange"/> settles a clash): Take My Heading on top; mooring each side on its own side; the
        /// anchor on the left when no line can be tied or cast off; Furl All Sail at the bottom when any sail is set,
        /// or Deploy All Sails there when every sail is furled;
        /// moored with a supercargo, Sell Cargo (when there is cargo to sell) and Load Cargo (when there is cargo on
        /// the dock) side by side wherever there is room; Scavenge Island, held fast with a quartermaster awake and
        /// looking at a Terra Incognita island with food on it, wherever there is room; Heave In, when moored, wherever there is room;
        /// Put to Sea, when moored in sounded waters, wherever there is room, and Belay Departure while the crew are at it;
        /// Shove Off, with every line off and a bollard close beside her, next to that side's mooring;
        /// Reports, on the right, opening a wheel of the Lookout's (on watch), Pilot's (at the helm), Navigator's and Supercargo's
        /// (awake), or the report itself when there is only one (<see cref="Available"/>);
        /// looking down at the sea, "I'm going for a swim" wherever there is room (it needs no crew role: it tells the
        /// crew not to fish the Captain out); Shore Leave, when the crew can go ashore, wherever there is room, or All
        /// Hands Return on top while they are ashore (then only mooring, the anchor and the swim are offered besides);
        /// looking at the sea with the anchor stowed and the ship still, Kedge Here wherever there is room, and while she
        /// is being kedged Stop Kedging instead, in place of the anchor too.
        /// </summary>
        public static List<WheelOption> OpenViewOptions(OpenViewState state)
        {
            state = state ?? new OpenViewState();
            // Crew ashore: nobody aboard to take the helm, furl, heave in, trade or keep a lookout. Mooring and the
            // anchor are still offered: those orders wait for the crew to come back first.
            bool ashore = state.ShoreLeave == WheelShoreLeave.Recall;
            var list = new List<WheelOption>();
            if (!ashore)
                list.Add(new WheelOption
                {
                    Id = "heading", Top = "TAKE MY", Sub = "HEADING", EvenLines = true, Order = "Take my heading",
                    Requires = WheelRequirement.Pilot, Action = WheelAction.TakeMyHeading, Place = WheelPlace.Top,
                    Outer = state.HeadingAcrossWind ? AcrossWind(state.HeadingName) : null,
                });
            if (state.PortMooring != WheelMooring.None)
                list.Add(Mooring(state.PortMooring, starboard: false));
            if (state.StarboardMooring != WheelMooring.None)
                list.Add(Mooring(state.StarboardMooring, starboard: true));
            if (state.PortMooring == WheelMooring.None && state.StarboardMooring == WheelMooring.None && state.Anchor != WheelAnchor.None && !state.Kedging)
            {
                bool drop = state.Anchor == WheelAnchor.Drop;
                list.Add(new WheelOption
                {
                    Id = drop ? "anchor_drop" : "anchor_raise", Top = drop ? "DROP" : "RAISE", Sub = "ANCHOR",
                    Order = drop ? "Drop anchor" : "Raise anchor", Short = drop ? "Drop Anchor" : "Raise Anchor",
                    Requires = WheelRequirement.Deckhand, Action = WheelAction.Anchor, Target = drop ? 1f : 0f, Place = WheelPlace.Left,
                });
            }
            if (state.AnySailSet && !ashore)
                list.Add(new WheelOption
                {
                    Id = "furl_all", Top = "FURL ALL", Sub = "SAIL", EvenLines = true, Order = "Furl all sail", Short = "Reef",
                    Requires = WheelRequirement.Deckhand, Action = WheelAction.FurlAll, Place = WheelPlace.Bottom,
                });
            else if (state.AllSailsFurled && !ashore)
                list.Add(new WheelOption
                {
                    Id = "deploy_all", Top = "DEPLOY", Sub = "ALL SAILS", EvenLines = true, Order = "Deploy all sails", Short = "Full",
                    Requires = WheelRequirement.Deckhand, Action = WheelAction.DeployAll, Place = WheelPlace.Bottom,
                });
            if (state.CanHeaveIn && !ashore)
                list.Add(new WheelOption
                {
                    Id = "heave_in", Top = "HEAVE", Sub = "IN", EvenLines = true, Order = "Heave in",
                    Requires = WheelRequirement.Deckhand, Action = WheelAction.HeaveIn,
                });
            if (state.PuttingToSea)
                list.Add(new WheelOption
                {
                    Id = "belay_put_to_sea", Top = "BELAY", Sub = "DEPARTURE", EvenLines = true, Order = "Belay departure",
                    Action = WheelAction.BelayPutToSea,
                });
            else if (state.CanPutToSea && !ashore)
                list.Add(new WheelOption
                {
                    Id = "put_to_sea", Top = "PUT", Sub = "TO SEA", EvenLines = true, Order = "Put to sea",
                    Requires = WheelRequirement.Deckhand, Action = WheelAction.PutToSea,
                });
            if (state.CanShoveOffPort && !ashore)
                list.Add(ShoveOff(starboard: false));
            if (state.CanShoveOffStarboard && !ashore)
                list.Add(ShoveOff(starboard: true));
            if (state.CanSell && !ashore)
                list.Add(new WheelOption
                {
                    Id = "sell_cargo", Top = "SELL", Sub = "CARGO", EvenLines = true, Order = "Sell cargo",
                    Action = WheelAction.SellCargo, Group = "cargo",
                    Outer = state.CanSellPlan ? AllOrPlan() : null,
                });
            if (state.CanLoad && !ashore)
                list.Add(new WheelOption
                {
                    Id = "load_cargo", Top = "LOAD", Sub = "CARGO", EvenLines = true, Order = "Load cargo",
                    Requires = WheelRequirement.Deckhand, Action = WheelAction.LoadCargo, Group = "cargo",
                });
            if (state.CanScavenge && !ashore)
                list.Add(new WheelOption
                {
                    Id = "scavenge_island", Top = "SCAVENGE", Sub = "ISLAND", EvenLines = true, Order = "Scavenge island",
                    Requires = WheelRequirement.Deckhand, Action = WheelAction.ScavengeIsland,
                });
            var reports = new List<WheelOption>();
            if (state.LookoutOnWatch && !ashore)
                reports.Add(new WheelOption
                {
                    Id = "lookout_report", Top = "LOOKOUT", Sub = "REPORT", EvenLines = true, Order = "Lookout report",
                    Action = WheelAction.LookoutReport,
                });
            if (state.PilotOnDuty && !ashore)
                reports.Add(new WheelOption
                {
                    Id = "pilot_report", Top = "PILOT", Sub = "REPORT", EvenLines = true, Order = "Pilot report",
                    Action = WheelAction.PilotReport,
                });
            if (state.NavigatorAwake && !ashore)
                reports.Add(new WheelOption
                {
                    Id = "navigator_report", Top = "NAVIGATOR", Sub = "REPORT", EvenLines = true, Order = "Navigator report",
                    Action = WheelAction.NavigatorReport,
                });
            if (state.SupercargoAwake && !ashore)
                reports.Add(new WheelOption
                {
                    Id = "supercargo_report", Top = "SUPERCARGO", Sub = "REPORT", EvenLines = true, Order = "Supercargo report",
                    Action = WheelAction.SupercargoReport,
                });
            if (reports.Count > 0)
                list.Add(new WheelOption
                {
                    Id = "reports", Top = "REPORTS", Sub = "", Order = "Reports: hold here to open",
                    Action = WheelAction.Reports, Place = WheelPlace.Right, Children = reports,
                });
            if (state.LookingAtSea)
                list.Add(new WheelOption
                {
                    Id = "swim", Top = "GOING FOR", Sub = "A SWIM", EvenLines = true, Order = "I'm going for a swim",
                    Action = WheelAction.GoForSwim,
                });
            if (state.Kedging)
                list.Add(new WheelOption
                {
                    Id = "kedge_stop", Top = "STOP", Sub = "KEDGING", EvenLines = true, Order = "Stop kedging",
                    Action = WheelAction.StopKedging,
                    // The anchor's own place, when no line wants it.
                    Place = state.PortMooring == WheelMooring.None ? WheelPlace.Left : WheelPlace.Anywhere,
                });
            else if (state.CanKedge && !ashore)
                list.Add(new WheelOption
                {
                    Id = "kedge", Top = "KEDGE", Sub = "HERE", EvenLines = true, Order = KedgeCaption(state.KedgeDistance, state.KedgeLimit, state.KedgeRefusal),
                    Requires = WheelRequirement.Deckhand, Action = WheelAction.KedgeHere,
                });
            if (state.ShoreLeave == WheelShoreLeave.Give)
                list.Add(new WheelOption
                {
                    Id = "shore_leave", Top = "SHORE", Sub = "LEAVE", EvenLines = true, Order = "Shore leave",
                    Action = WheelAction.ShoreLeave,
                });
            else if (ashore)
                list.Add(new WheelOption
                {
                    Id = "all_hands_return", Top = "ALL HANDS", Sub = "RETURN", EvenLines = true, Order = "All hands return",
                    Action = WheelAction.AllHandsReturn, Place = WheelPlace.Top,
                });
            return list;
        }

        /// <summary>
        /// Orders for one of the Captain's other ships, looked at: Follow Me asks for the top and Stop for the bottom, and the
        /// rest go wherever <see cref="ArrangeTopToBottom"/> finds room. They are always offered; one she can't carry out is
        /// refused with the reason. <paramref name="loading"/>: her crew are loading (true) or
        /// selling (false), and that slice stops them; null: neither.
        /// </summary>
        public static List<WheelOption> FlotillaOptions(bool? loading)
        {
            return new List<WheelOption>
            {
                new WheelOption
                {
                    Id = "flotilla_follow", Top = "FOLLOW", Sub = "ME", EvenLines = true, Order = "Follow me",
                    Action = WheelAction.FlotillaFollow, Place = WheelPlace.Top,
                },
                new WheelOption
                {
                    Id = "flotilla_load", Top = loading == true ? "STOP" : "LOAD", Sub = loading == true ? "LOADING" : "CARGO", EvenLines = true,
                    Order = loading == true ? "Stop loading" : "Load cargo",
                    Action = loading == true ? WheelAction.FlotillaStopCargo : WheelAction.FlotillaLoad, Group = "cargo",
                },
                new WheelOption
                {
                    Id = "flotilla_sell", Top = loading == false ? "STOP" : "SELL", Sub = loading == false ? "SELLING" : "CARGO", EvenLines = true,
                    Order = loading == false ? "Stop selling" : "Sell cargo",
                    Action = loading == false ? WheelAction.FlotillaStopCargo : WheelAction.FlotillaSell, Group = "cargo",
                },
                new WheelOption { Id = "flotilla_stop", Top = "STOP", Sub = "", Order = "Stop", Action = WheelAction.FlotillaStop, Place = WheelPlace.Bottom },
                new WheelOption
                {
                    Id = "flotilla_home", Top = "RETURN", Sub = "HOME", EvenLines = true, Order = "Return home",
                    Action = WheelAction.FlotillaReturnHome,
                },
            };
        }

        /// <summary>The slice of <see cref="FlotillaOptions"/> that is the order she has now, or null.</summary>
        public static string FlotillaOptionId(FlotillaOrderSaveData order)
        {
            if (order == null || order.finished)
                return null;
            switch (order.kind)
            {
                case FlotillaOrderKind.Follow: return "flotilla_follow";
                case FlotillaOrderKind.Stop: return "flotilla_stop";
                case FlotillaOrderKind.ReturnHome: return "flotilla_home";
                default: return null;
            }
        }

        /// <summary>"Kedge here, 38 m", with what decided it when that isn't where the Captain looked; or why not.</summary>
        public static string KedgeCaption(float distance, KedgeLimit limit, KedgeRefusal refusal)
        {
            switch (refusal)
            {
                case KedgeRefusal.None: break;
                case KedgeRefusal.TooClose: return "Kedge here (too close)";
                case KedgeRefusal.TooDeep: return "Kedge here (too deep)";
                default: return "Kedge here (something in the way)";
            }
            string text = "Kedge here, " + Math.Round(distance).ToString(System.Globalization.CultureInfo.InvariantCulture) + " m";
            switch (limit)
            {
                case KedgeLimit.Rope: return text + " (as far as the rope goes)";
                case KedgeLimit.Haul: return text + " (as close as she'll haul)";
                case KedgeLimit.Way: return text + " (as far as the way is clear)";
                default: return text;
            }
        }

        /// <summary>Tack (on the left) and Wear, for a heading across the wind.</summary>
        private static List<WheelOption> AcrossWind(string heading)
        {
            string onto = string.IsNullOrEmpty(heading) ? "" : " round to the " + heading;
            return new List<WheelOption>
            {
                new WheelOption
                {
                    Id = "tack", Top = "TACK", Sub = "", Order = "Tack" + onto,
                    Requires = WheelRequirement.Pilot, Action = WheelAction.TackToHeading,
                },
                new WheelOption
                {
                    Id = "wear", Top = "WEAR", Sub = "", Order = "Wear" + onto,
                    Requires = WheelRequirement.Pilot, Action = WheelAction.WearToHeading,
                },
            };
        }

        /// <summary>All (on the left; what Sell Cargo does by itself) and Plan, with a plan's cargo to sell here.</summary>
        private static List<WheelOption> AllOrPlan() => new List<WheelOption>
        {
            new WheelOption { Id = "sell_all", Top = "ALL", Sub = "", Order = "Sell all unmarked cargo", Action = WheelAction.SellCargo },
            new WheelOption { Id = "sell_plan", Top = "PLAN", Sub = "", Order = "Sell the plan's cargo", Action = WheelAction.SellPlan },
        };

        /// <summary>The slice of a secondary wheel that returns to the wheel it came from.</summary>
        public static WheelOption BackOption() =>
            new WheelOption { Id = "back", Top = "BACK", Sub = "", Order = "Back", Action = WheelAction.Back };

        private static WheelOption Mooring(WheelMooring what, bool starboard)
        {
            bool unmoor = what == WheelMooring.Unmoor;
            string side = starboard ? "starboard" : "port";
            return new WheelOption
            {
                Id = (unmoor ? "unmoor_" : "moor_") + (starboard ? "stbd" : "port"),
                Top = unmoor ? "UNMOOR" : "MOOR", Sub = starboard ? "STBD" : "PORT",
                Order = (unmoor ? "Unmoor " : "Moor ") + side,
                Rim = starboard ? WheelRim.Starboard : WheelRim.Port,
                Requires = WheelRequirement.Deckhand, Action = WheelAction.Moor, Starboard = starboard,
                Place = starboard ? WheelPlace.Right : WheelPlace.Left,
            };
        }

        private static WheelOption ShoveOff(bool starboard) => new WheelOption
        {
            Id = starboard ? "shove_off_stbd" : "shove_off_port",
            Top = "SHOVE OFF", Sub = starboard ? "STBD" : "PORT", EvenLines = true,
            Order = "Shove off " + (starboard ? "starboard" : "port"),
            Rim = starboard ? WheelRim.Starboard : WheelRim.Port,
            Requires = WheelRequirement.Deckhand, Action = WheelAction.ShoveOff, Starboard = starboard,
            Place = starboard ? WheelPlace.Right : WheelPlace.Left,
        };

        // ------------------------------------------------------------------ arranging

        /// <summary>
        /// Seats the options round the wheel (one slice each, slice 0 on top) as close as it can to where each asks to
        /// sit, keeping each group together: every seating is tried, and the one that moves options least from their
        /// places wins, a group split apart costing more than any move. Earlier options win ties. Returns the options
        /// in slice order, clockwise from the top.
        /// </summary>
        public static List<WheelOption> Arrange(IList<WheelOption> options)
        {
            int n = options.Count;
            var result = new List<WheelOption>(options);
            if (n <= 1)
                return result;

            var seats = new int[n];      // seats[option] = slice
            var best = new int[n];
            var taken = new bool[n];
            double bestCost = double.MaxValue;
            float step = SliceDegrees(n);

            double Cost(int option, int slice)
            {
                float want;
                switch (options[option].Place)
                {
                    case WheelPlace.Top: want = 0f; break;
                    case WheelPlace.Right: want = 90f; break;
                    case WheelPlace.Bottom: want = 180f; break;
                    case WheelPlace.Left: want = 270f; break;
                    default: return 0.0;
                }
                double d = Math.Abs(slice * step - want) % 360.0;
                // Earlier options weigh a little more, so a tie goes their way.
                return Math.Min(d, 360.0 - d) * (1.0 + 0.001 * (n - option));
            }

            const double SplitGroup = 100000.0;
            double GroupCost()
            {
                double cost = 0.0;
                for (int a = 0; a < n; a++)
                {
                    string g = options[a].Group;
                    if (g == null)
                        continue;
                    // Each member needs a neighbour from its group (pairs; larger groups are kept close the same way).
                    bool neighbour = false, alone = true;
                    for (int b = 0; b < n; b++)
                    {
                        if (b == a || options[b].Group != g)
                            continue;
                        alone = false;
                        int gap = Math.Abs(seats[a] - seats[b]);
                        if (gap == 1 || gap == n - 1)
                            neighbour = true;
                    }
                    if (!alone && !neighbour)
                        cost += SplitGroup;
                }
                return cost;
            }

            void Seat(int option, double cost)
            {
                if (cost >= bestCost)
                    return;
                if (option == n)
                {
                    cost += GroupCost();
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        Array.Copy(seats, best, n);
                    }
                    return;
                }
                for (int slice = 0; slice < n; slice++)
                {
                    if (taken[slice])
                        continue;
                    taken[slice] = true;
                    seats[option] = slice;
                    Seat(option + 1, cost + Cost(option, slice));
                    taken[slice] = false;
                }
            }

            Seat(0, 0.0);
            for (int option = 0; option < n; option++)
                result[best[option]] = options[option];
            return result;
        }

        /// <summary>
        /// Seats the options with the one that asks for the top exactly there and the one that asks for the bottom exactly
        /// opposite, however many there are. The rest share the two sides, as evenly as their groups (kept whole) and the sides they ask
        /// for allow, each side in the order given from the top down. The fuller side sets the width of an ordinary slice, top
        /// and bottom included; the slices of the other side widen to fill it. Returns them in slice order, clockwise from the
        /// top. Without both ends, or with a side left empty, it is <see cref="Arrange"/>'s even wheel.
        /// </summary>
        public static List<WheelOption> ArrangeTopToBottom(IList<WheelOption> options)
        {
            WheelOption top = null, bottom = null;
            foreach (var option in options)
            {
                option.Share = 1f;
                if (top == null && option.Place == WheelPlace.Top)
                    top = option;
                else if (bottom == null && option.Place == WheelPlace.Bottom)
                    bottom = option;
            }
            if (top == null || bottom == null)
                return Arrange(options);

            // What must stay together: a group, or an option by itself.
            var units = new List<List<WheelOption>>();
            foreach (var option in options)
            {
                if (option == top || option == bottom)
                    continue;
                var unit = option.Group == null ? null : units.Find(u => u[0].Group == option.Group);
                if (unit == null)
                    units.Add(unit = new List<WheelOption>());
                unit.Add(option);
            }
            // Those that ask for a side first, then the largest, each to the emptier side; the right when they are level.
            var right = new HashSet<WheelOption>();
            var left = new HashSet<WheelOption>();
            WheelPlace Side(List<WheelOption> unit) => unit[0].Place == WheelPlace.Left || unit[0].Place == WheelPlace.Right ? unit[0].Place : WheelPlace.Anywhere;
            foreach (var unit in units.OrderBy(u => Side(u) == WheelPlace.Anywhere).ThenByDescending(u => u.Count))
            {
                var side = Side(unit);
                (side == WheelPlace.Right || side == WheelPlace.Anywhere && right.Count <= left.Count ? right : left).UnionWith(unit);
            }
            if (right.Count == 0 || left.Count == 0)
                return Arrange(options);

            int most = Math.Max(right.Count, left.Count);
            var down = units.SelectMany(u => u).ToList();
            var result = new List<WheelOption> { top };
            result.AddRange(down.Where(right.Contains));
            result.Add(bottom);
            result.AddRange(down.Where(left.Contains).Reverse());
            foreach (var option in right)
                option.Share = (float)most / right.Count;
            foreach (var option in left)
                option.Share = (float)most / left.Count;
            return result;
        }

        /// <summary>
        /// The options whose requirement is met, in order. The rest of the wheel spreads evenly over them. The same goes for
        /// outer slices and secondary wheels; a secondary wheel of one order gives way to the order itself, and an empty one
        /// is not offered.
        /// </summary>
        public static List<WheelOption> Available(IEnumerable<WheelOption> options, Func<WheelRequirement, bool> met)
        {
            var result = new List<WheelOption>();
            foreach (var option in options)
            {
                if (option.Requires != WheelRequirement.None && !met(option.Requires))
                    continue;
                if (option.Outer != null)
                    option.Outer = Available(option.Outer, met);
                if (option.Children != null)
                {
                    option.Children = Available(option.Children, met);
                    if (option.Children.Count < 2)
                    {
                        result.AddRange(option.Children);
                        continue;
                    }
                }
                result.Add(option);
            }
            return result;
        }

        private static WheelOption ReefOrDeploy(float halyardSet)
        {
            bool fullySet = halyardSet >= FullySetThreshold;
            return fullySet
                ? new WheelOption { Id = "reef", Top = "REEF", Sub = "IN SAIL", Order = "Reef", Short = "Reef", Requires = WheelRequirement.Deckhand, Action = WheelAction.Halyard, Target = 0f }
                : new WheelOption { Id = "deploy", Top = "DEPLOY", Sub = "SET SAIL", Order = "Deploy", Short = "Full", Requires = WheelRequirement.Deckhand, Action = WheelAction.Halyard, Target = 1f };
        }

        /// <summary>Group of a lateen's vanilla orders (halyard and sheet).</summary>
        public const string SailGroup = "sail";
        /// <summary>Group of a Breathing Lateens lateen's yard pitch orders.</summary>
        public const string PitchGroup = "pitch";
        /// <summary>Group of a Breathing Lateens lateen's sheet ease orders.</summary>
        public const string EaseGroup = "ease";

        private static WheelOption Lateen(WheelAction action, string id, string top, string sub, string order, string shortName, float target) => new WheelOption
        {
            Id = id, Top = top, Sub = sub, Order = order, Short = shortName, Rim = WheelRim.Shade, Shade = target,
            Requires = WheelRequirement.Deckhand, Action = action, Target = target,
            Group = action == WheelAction.LateenPitch ? PitchGroup : EaseGroup,
        };

        private static WheelOption Simple(string id, string top, string sub, string order, string shortName, float target) => new WheelOption
        {
            Id = id, Top = top, Sub = sub, Order = order, Short = shortName, Rim = WheelRim.Shade, Shade = target,
            Requires = WheelRequirement.Deckhand, Action = WheelAction.SimpleSheet, Target = target,
        };

        /// <summary>A dual-sheet option <paramref name="step"/> quarters of the way to full on one side.</summary>
        private static WheelOption Dual(WheelSailKind kind, bool starboard, int step)
        {
            DualTargets(kind, starboard, step / 4f, out float port, out float stbd);
            string side = starboard ? "STBD" : "PORT";
            string top = step == 4 ? "FULL" : Fractions[step - 1];
            return new WheelOption
            {
                Id = (starboard ? "s" : "p") + step,
                Top = top,
                Sub = side,
                Order = (step == 4 ? "Full " : top + " ") + (starboard ? "starboard" : "port"),
                Short = (step == 4 ? "Full" : top) + (starboard ? " Stbd" : " Port"),
                Rim = starboard ? WheelRim.Starboard : WheelRim.Port,
                Requires = WheelRequirement.Deckhand,
                Action = WheelAction.DualSheet,
                Target = port,
                StarboardTarget = stbd,
            };
        }

        /// <summary>
        /// Sheet lengths (0 hauled in, 1 let out) for a sail set <paramref name="amount"/> of the way to full on one
        /// side. A jib hauls the near sheet in from let-fly and leaves the other out, as the crew window's jib buttons
        /// do (3/4 port is port 0.25, starboard 1). A square sail swings from Ahead (0.5 each) to full (0 and 1), so
        /// 1/2 port is 0.25 and 0.75, as the crew window's square buttons do.
        /// </summary>
        public static void DualTargets(WheelSailKind kind, bool starboard, float amount, out float port, out float stbd)
        {
            float near, far;
            if (kind == WheelSailKind.Square)
            {
                near = 0.5f - 0.5f * amount;
                far = 0.5f + 0.5f * amount;
            }
            else
            {
                near = 1f - amount;
                far = 1f;
            }
            port = starboard ? far : near;
            stbd = starboard ? near : far;
        }

        // ------------------------------------------------------------------ current trim

        /// <summary>
        /// The sheet option matching the sail's current sheets within <see cref="CurrentTolerance"/>, or null.
        /// For a single-sheet sail pass its sheet as <paramref name="port"/>.
        /// </summary>
        public static string CurrentOptionId(IList<WheelOption> options, float port, float starboard)
        {
            string best = null;
            float bestError = CurrentTolerance;
            foreach (var option in options)
            {
                float error;
                if (option.Action == WheelAction.SimpleSheet)
                    error = Math.Abs(option.Target - port);
                else if (option.Action == WheelAction.DualSheet)
                    error = Math.Max(Math.Abs(option.Target - port), Math.Abs(option.StarboardTarget - starboard));
                else
                    continue;
                if (error <= bestError)
                {
                    bestError = error;
                    best = option.Id;
                }
            }
            return best;
        }

        /// <summary>
        /// Every option matching the sail's current settings: the sheet option (as <see cref="CurrentOptionId"/>), and
        /// on a Breathing Lateens lateen the pitch and ease options within <see cref="CurrentTolerance"/> of
        /// <paramref name="pitch"/> and <paramref name="ease"/> (pass NaN when there are none).
        /// </summary>
        public static HashSet<string> CurrentOptionIds(IList<WheelOption> options, float port, float starboard, float pitch, float ease)
        {
            var ids = new HashSet<string>();
            string sheet = CurrentOptionId(options, port, starboard);
            if (sheet != null)
                ids.Add(sheet);
            AddNearest(ids, options, WheelAction.LateenPitch, pitch);
            AddNearest(ids, options, WheelAction.LateenEase, ease);
            return ids;
        }

        private static void AddNearest(HashSet<string> ids, IList<WheelOption> options, WheelAction action, float value)
        {
            if (float.IsNaN(value))
                return;
            string best = null;
            float bestError = CurrentTolerance;
            foreach (var option in options)
            {
                if (option.Action != action)
                    continue;
                float error = Math.Abs(option.Target - value);
                if (error <= bestError)
                {
                    bestError = error;
                    best = option.Id;
                }
            }
            if (best != null)
                ids.Add(best);
        }

        // ------------------------------------------------------------------ groups

        /// <summary>A run of neighbouring slices in one group: <see cref="Count"/> slices from <see cref="Start"/>, clockwise.</summary>
        public struct GroupRun
        {
            public string Group;
            public int Start;
            public int Count;
        }

        /// <summary>
        /// The runs of neighbouring slices (in slice order, round the wheel) that share a group; each is drawn in one
        /// border. A run may wrap past the top (its start near the end of the list). Slices with no group, and a wheel
        /// that is all one group, make no runs: a single group has nothing to be set apart from.
        /// </summary>
        public static List<GroupRun> GroupRuns(IList<WheelOption> options)
        {
            var runs = new List<GroupRun>();
            int n = options.Count;
            if (n < 2)
                return runs;
            // Start where the group changes, so a run across the top is not split in two.
            int origin = -1;
            for (int i = 0; i < n; i++)
            {
                if (options[i].Group != options[(i + n - 1) % n].Group)
                {
                    origin = i;
                    break;
                }
            }
            if (origin < 0)
                return runs; // one group (or none) all round
            for (int k = 0; k < n;)
            {
                int start = (origin + k) % n;
                string g = options[start].Group;
                int count = 1;
                while (k + count < n && options[(origin + k + count) % n].Group == g)
                    count++;
                if (g != null)
                    runs.Add(new GroupRun { Group = g, Start = start, Count = count });
                k += count;
            }
            return runs;
        }

        // ------------------------------------------------------------------ geometry

        // In canvas units, on a screen 1080 tall.
        /// <summary>The centre of every wheel (Cancel).</summary>
        public const float InnerRadius = 74f;
        private const float BaseOuterRadius = 270f;
        /// <summary>A wheel of more slices than this is drawn larger (a Breathing Lateens lateen has sixteen).</summary>
        private const int LargeWheelSlices = 12;
        private const float LargeWheelScale = 1.3f;
        /// <summary>Outer slices cover the slice they belong to, up to this much of the circle.</summary>
        public const float MaxOuterSpanDegrees = 72f;

        /// <summary>The rim of a main wheel of <paramref name="count"/> slices.</summary>
        public static float OuterRadius(int count) => BaseOuterRadius * (count > LargeWheelSlices ? LargeWheelScale : 1f);

        /// <summary>The direction of a point right and up of a centre: clockwise from the top, 0 to 360.</summary>
        public static float Degrees(float dx, float dy)
        {
            double degrees = Math.Atan2(dx, dy) * 180.0 / Math.PI;
            return (float)(degrees < 0.0 ? degrees + 360.0 : degrees);
        }

        /// <summary>The whole span of the outer slices over one slice of a wheel of <paramref name="count"/>.</summary>
        public static float OuterSpanDegrees(int count) => Math.Min(SliceDegrees(count), MaxOuterSpanDegrees);

        /// <summary>
        /// Which of <paramref name="outerCount"/> outer slices, over the slice centred at <paramref name="centreDegrees"/>,
        /// lies in the cursor's direction, anticlockwise end first; -1 for none. The caller checks it is past the rim.
        /// </summary>
        public static int PickOuter(float dx, float dy, float centreDegrees, int count, int outerCount)
        {
            if (outerCount <= 0)
                return -1;
            float span = OuterSpanDegrees(count);
            double off = (Degrees(dx, dy) - centreDegrees) % 360.0;
            if (off > 180.0) off -= 360.0;
            else if (off < -180.0) off += 360.0;
            if (Math.Abs(off) > span / 2f)
                return -1;
            return Math.Min(outerCount - 1, (int)((off + span / 2f) / span * outerCount));
        }

        /// <summary>Degrees of wheel each of <paramref name="count"/> slices takes.</summary>
        public static float SliceDegrees(int count) => count <= 0 ? 0f : 360f / count;

        /// <summary>The middle of slice <paramref name="index"/>, clockwise from the top; slice 0 is centred on the top.</summary>
        public static float SliceCenterDegrees(int index, int count) => index * SliceDegrees(count);

        /// <summary>
        /// The slice under the cursor, or <see cref="Cancel"/>. <paramref name="dx"/> is to the right of the wheel's
        /// centre and <paramref name="dy"/> above it. Inside <paramref name="cancelRadius"/> is Cancel; outside it
        /// only the angle counts, so the cursor can run to the screen's edge. The first slice is centred
        /// <paramref name="startDegrees"/> clockwise from the top.
        /// </summary>
        public static int Pick(float dx, float dy, int count, float cancelRadius, float startDegrees = 0f)
        {
            if (count <= 0 || dx * dx + dy * dy < cancelRadius * cancelRadius)
                return Cancel;
            double degrees = (Degrees(dx, dy) - startDegrees) % 360.0;
            if (degrees < 0) degrees += 360.0;
            int index = (int)Math.Round(degrees / SliceDegrees(count)) % count;
            return index;
        }

        /// <summary>Degrees of wheel slice <paramref name="index"/> takes, by its <see cref="WheelOption.Share"/>.</summary>
        public static float SliceDegrees(IList<WheelOption> options, int index)
        {
            float all = 0f;
            foreach (var option in options)
                all += option.Share;
            return 360f * options[index].Share / all;
        }

        /// <summary>The middle of slice <paramref name="index"/> of a wheel whose slices may differ in width; slice 0 is centred on the top.</summary>
        public static float SliceCenterDegrees(IList<WheelOption> options, int index)
        {
            float centre = 0f;
            for (int i = 1; i <= index; i++)
                centre += (SliceDegrees(options, i - 1) + SliceDegrees(options, i)) / 2f;
            return centre;
        }

        /// <summary>As <see cref="Pick(float, float, int, float, float)"/>, on a wheel whose slices may differ in width.</summary>
        public static int Pick(float dx, float dy, IList<WheelOption> options, float cancelRadius, float startDegrees = 0f)
        {
            bool even = true;
            foreach (var option in options)
                even &= option.Share == options[0].Share;
            if (even || dx * dx + dy * dy < cancelRadius * cancelRadius)
                return Pick(dx, dy, options.Count, cancelRadius, startDegrees);
            // From the leading edge of slice 0, clockwise.
            double off = (Degrees(dx, dy) - startDegrees + SliceDegrees(options, 0) / 2f) % 360.0;
            if (off < 0) off += 360.0;
            for (int i = 0; i < options.Count; i++)
            {
                off -= SliceDegrees(options, i);
                if (off < 0)
                    return i;
            }
            return 0;
        }
    }
}
