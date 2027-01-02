using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace SailwindVirtualCrew
{
    // Standing orders: sail targets the first officer orders when the wind settles into a state, or when a special
    // trigger fires (architecture step 6: model in the core). The save types keep the SailwindVirtualCrew namespace
    // and the plugin forwards them here, because pre-step-8 binary saves name them in the plugin assembly.

    public enum StandingOrderWindState
    {
        None,
        PortClose,
        PortBeam,
        PortBroad,
        PortRun,
        StbdClose,
        StbdBeam,
        StbdBroad,
        StbdRun,
        // Special triggers. These are not wind directions, but share the same saved
        // standing-order storage; they fire once when their condition becomes true.
        HeelAbove20,
        HeelAbove40,
        WaterAbove30,
        // Tack orders (docs/TackStandingOrders.md), by the side the wind is on when they are given: before the bow goes
        // through the wind, and just after. Saves store these numbers, so new states go at the end.
        PortPreTack,
        PortPostTack,
        StbdPreTack,
        StbdPostTack,
        // A special trigger, like HeelAbove20 and HeelAbove40.
        HeelAbove30,
        // Tack orders again: stuck head to wind in a tack that began with the wind on this side.
        PortInIrons,
        StbdInIrons
    }

    [Serializable]
    public class StandingOrderSailSaveData
    {
        /// <summary>The sail; null in what a group's sails share.</summary>
        public string sailIdentifier;
        /// <summary>What sheets the settings are for (StandingOrderSail.SheetKind), or null when not known.</summary>
        [OptionalField] public string sheetKind;
        public bool hasHalyard;
        public float halyard;
        public bool hasSimpleSheet;
        public float simpleSheet;
        public bool hasPortSheet;
        public float portSheet;
        public bool hasStarboardSheet;
        public float starboardSheet;
        // Breathing Lateens yard pitch (0 horizontal, 1 vertical) and sheet ease (0 flat, 1 scooped).
        [OptionalField] public bool hasPitch;
        [OptionalField] public float pitch;
        [OptionalField] public bool hasEase;
        [OptionalField] public float ease;
        // Breathing Lateens: the side of the mast the yard is on (1 its usual side, -1 dipped across).
        [OptionalField] public bool hasDipSide;
        [OptionalField] public int dipSide;
    }

    /// <summary>
    /// A sail group's orders for one condition. They belong to the group: whatever sails are in it when the orders are
    /// given take them.
    /// </summary>
    [Serializable]
    public class StandingOrderGroupSaveData
    {
        public string groupId;
        /// <summary>The orders for every sail in the group, or null.</summary>
        public StandingOrderSailSaveData shared;
        /// <summary>
        /// Where the sails differ ("As Now"): each one's own settings, over the shared ones. One with no settings has none
        /// of its own; a sail not listed here joined later and takes what those like it agree on.
        /// </summary>
        public List<StandingOrderSailSaveData> sails = new List<StandingOrderSailSaveData>();
    }

    [Serializable]
    public class StandingOrderConditionSaveData
    {
        public StandingOrderWindState windState;
        /// <summary>A mod's trigger these orders are for ("dw.grappled"; windState is then None), or null.</summary>
        [OptionalField] public string trigger;
        /// <summary>Operations the trigger also starts ("dw.clear_for_action"), or null.</summary>
        [OptionalField] public List<string> operations;
        /// <summary>The trigger also rings the bell and wakes the Captain, when asleep (heel triggers only).</summary>
        [OptionalField] public bool wakeCaptain;
        /// <summary>
        /// Orders by sail, as saved up to 0.4.8. The book turns them into <see cref="groups"/> once the ship's sails are known.
        /// </summary>
        public List<StandingOrderSailSaveData> sails = new List<StandingOrderSailSaveData>();
        /// <summary>Orders by sail group, or null.</summary>
        [OptionalField] public List<StandingOrderGroupSaveData> groups;
    }

    /// <summary>What one standing order (or favorite) sets on a sail: each target 0-1, or not set.</summary>
    public class StandingOrderTargets
    {
        public bool HasHalyard;
        public float Halyard;
        public bool HasSimpleSheet;
        public float SimpleSheet;
        public bool HasPortSheet;
        public float PortSheet;
        public bool HasStarboardSheet;
        public float StarboardSheet;
        public bool HasTrim;
        /// <summary>Breathing Lateens yard pitch: 0 horizontal, 1 vertical.</summary>
        public bool HasPitch;
        public float Pitch;
        /// <summary>Breathing Lateens sheet ease: 0 flat, 1 scooped.</summary>
        public bool HasEase;
        public float Ease;
        /// <summary>Breathing Lateens: the side of the mast the yard is on, 1 its usual side, -1 dipped across.</summary>
        public bool HasDipSide;
        public int DipSide;

        public bool HasAny =>
            HasHalyard || HasSimpleSheet || HasPortSheet || HasStarboardSheet || HasTrim || HasPitch || HasEase || HasDipSide;

        /// <summary>
        /// A rope's present setting (0-1) as an order for it. The crew stop within 0.015 of a target, so one that near an
        /// eighth was most likely sent there, and is saved as that: a full sail reads "Full", not "99%".
        /// </summary>
        public static float FromPresent(float setting)
        {
            float value = Clamp01(setting);
            float eighth = (float)Math.Round(value * 8f) / 8f;
            return Math.Abs(value - eighth) <= 0.0151f ? eighth : value;
        }

        /// <summary>A sail set less than this (0-1) is reefed: there is nothing out to trim.</summary>
        public const float ReefedBelow = 0.05f;

        public static bool IsReefed(float unroll) => unroll < ReefedBelow;

        /// <summary>These orders set the sail, so they apply to a reefed one too.</summary>
        public bool DeploysSail => HasHalyard && !IsReefed(Halyard);

        public static float Clamp01(float value) => value < 0f ? 0f : value > 1f ? 1f : value;

        public static StandingOrderTargets FromSaveData(StandingOrderSailSaveData data)
        {
            if (data == null)
                return new StandingOrderTargets();

            return new StandingOrderTargets
            {
                HasHalyard = data.hasHalyard,
                Halyard = Clamp01(data.halyard),
                HasSimpleSheet = data.hasSimpleSheet,
                SimpleSheet = Clamp01(data.simpleSheet),
                HasPortSheet = data.hasPortSheet,
                PortSheet = Clamp01(data.portSheet),
                HasStarboardSheet = data.hasStarboardSheet,
                StarboardSheet = Clamp01(data.starboardSheet),
                HasPitch = data.hasPitch,
                Pitch = Clamp01(data.pitch),
                HasEase = data.hasEase,
                Ease = Clamp01(data.ease),
                HasDipSide = data.hasDipSide,
                DipSide = data.dipSide < 0 ? -1 : 1
            };
        }

        public void ApplyTo(StandingOrderSailSaveData data)
        {
            data.hasHalyard = HasHalyard;
            data.halyard = Clamp01(Halyard);
            data.hasSimpleSheet = HasSimpleSheet;
            data.simpleSheet = Clamp01(SimpleSheet);
            data.hasPortSheet = HasPortSheet;
            data.portSheet = Clamp01(PortSheet);
            data.hasStarboardSheet = HasStarboardSheet;
            data.starboardSheet = Clamp01(StarboardSheet);
            data.hasPitch = HasPitch;
            data.pitch = Clamp01(Pitch);
            data.hasEase = HasEase;
            data.ease = Clamp01(Ease);
            data.hasDipSide = HasDipSide;
            data.dipSide = DipSide;
        }

        public StandingOrderTargets Clone()
        {
            return new StandingOrderTargets
            {
                HasHalyard = HasHalyard,
                Halyard = Halyard,
                HasSimpleSheet = HasSimpleSheet,
                SimpleSheet = SimpleSheet,
                HasPortSheet = HasPortSheet,
                PortSheet = PortSheet,
                HasStarboardSheet = HasStarboardSheet,
                StarboardSheet = StarboardSheet,
                HasTrim = HasTrim,
                HasPitch = HasPitch,
                Pitch = Pitch,
                HasEase = HasEase,
                Ease = Ease,
                HasDipSide = HasDipSide,
                DipSide = DipSide
            };
        }

        /// <summary>A copy without the settings <paramref name="taken"/> has (null: none), whatever their values.</summary>
        public StandingOrderTargets Except(StandingOrderTargets taken)
        {
            var copy = Clone();
            if (taken == null)
                return copy;
            copy.HasHalyard &= !taken.HasHalyard;
            copy.HasSimpleSheet &= !taken.HasSimpleSheet;
            copy.HasPortSheet &= !taken.HasPortSheet;
            copy.HasStarboardSheet &= !taken.HasStarboardSheet;
            copy.HasTrim &= !taken.HasTrim;
            copy.HasPitch &= !taken.HasPitch;
            copy.HasEase &= !taken.HasEase;
            copy.HasDipSide &= !taken.HasDipSide;
            return copy;
        }

        /// <summary>
        /// The settings both have with the same value. Port and starboard sheets count as one setting: half of a pair
        /// is no order for the sail.
        /// </summary>
        public StandingOrderTargets SharedWith(StandingOrderTargets other)
        {
            var copy = Clone();
            copy.HasHalyard &= other.HasHalyard && Same(Halyard, other.Halyard);
            copy.HasSimpleSheet &= other.HasSimpleSheet && Same(SimpleSheet, other.SimpleSheet);
            bool sheets = HasPortSheet == other.HasPortSheet && HasStarboardSheet == other.HasStarboardSheet
                && (!HasPortSheet || Same(PortSheet, other.PortSheet))
                && (!HasStarboardSheet || Same(StarboardSheet, other.StarboardSheet));
            copy.HasPortSheet &= sheets;
            copy.HasStarboardSheet &= sheets;
            copy.HasTrim &= other.HasTrim;
            copy.HasPitch &= other.HasPitch && Same(Pitch, other.Pitch);
            copy.HasEase &= other.HasEase && Same(Ease, other.Ease);
            copy.HasDipSide &= other.HasDipSide && DipSide == other.DipSide;
            return copy;
        }

        private static bool Same(float a, float b) => Math.Abs(a - b) <= 0.01f;

        /// <summary>Takes on every setting <paramref name="other"/> has, over its own.</summary>
        public void Add(StandingOrderTargets other)
        {
            if (other == null)
                return;
            if (other.HasHalyard) { HasHalyard = true; Halyard = other.Halyard; }
            if (other.HasSimpleSheet) { HasSimpleSheet = true; SimpleSheet = other.SimpleSheet; }
            if (other.HasPortSheet) { HasPortSheet = true; PortSheet = other.PortSheet; }
            if (other.HasStarboardSheet) { HasStarboardSheet = true; StarboardSheet = other.StarboardSheet; }
            if (other.HasTrim) HasTrim = true;
            if (other.HasPitch) { HasPitch = true; Pitch = other.Pitch; }
            if (other.HasEase) { HasEase = true; Ease = other.Ease; }
            if (other.HasDipSide) { HasDipSide = true; DipSide = other.DipSide; }
        }

        /// <summary>
        /// A copy for the other tack: port and starboard sheets swap on a two-sheet sail, and a lateen's yard goes to the
        /// other side of its mast.
        /// </summary>
        public StandingOrderTargets Mirrored(bool twoSheets)
        {
            var copy = Clone();
            copy.DipSide = -copy.DipSide;
            if (twoSheets)
            {
                bool hasPort = copy.HasPortSheet;
                float port = copy.PortSheet;
                copy.HasPortSheet = copy.HasStarboardSheet;
                copy.PortSheet = copy.StarboardSheet;
                copy.HasStarboardSheet = hasPort;
                copy.StarboardSheet = port;
            }
            return copy;
        }
    }

    /// <summary>The wind states and triggers: how an apparent wind angle classifies, their labels, port to starboard.</summary>
    public static class StandingOrderStates
    {
        /// <summary>The states the Captain gives port orders for: the wind on port, and the tack that starts there.</summary>
        public static readonly StandingOrderWindState[] PortStates =
        {
            StandingOrderWindState.PortClose, StandingOrderWindState.PortBeam,
            StandingOrderWindState.PortBroad, StandingOrderWindState.PortRun,
            StandingOrderWindState.PortPreTack, StandingOrderWindState.PortInIrons, StandingOrderWindState.StbdPostTack,
        };

        /// <summary>Orders for changing tack, given by the tack sequence and never by the wind's angle.</summary>
        public static bool IsTackOrder(StandingOrderWindState state) =>
            state == StandingOrderWindState.PortPreTack
            || state == StandingOrderWindState.PortPostTack
            || state == StandingOrderWindState.StbdPreTack
            || state == StandingOrderWindState.StbdPostTack
            || state == StandingOrderWindState.PortInIrons
            || state == StandingOrderWindState.StbdInIrons;

        /// <summary>The heel triggers, gentlest first.</summary>
        public static readonly StandingOrderWindState[] HeelStates =
        {
            StandingOrderWindState.HeelAbove20, StandingOrderWindState.HeelAbove30, StandingOrderWindState.HeelAbove40,
        };

        public static bool IsHeelTrigger(StandingOrderWindState state) => Array.IndexOf(HeelStates, state) >= 0;

        /// <summary>Heel, water and mods' triggers: orders that fire once on a condition, not the wind's.</summary>
        public static bool IsSpecialTrigger(StandingOrderWindState state) =>
            IsHeelTrigger(state)
            || state == StandingOrderWindState.WaterAbove30
            || SailwindVirtualCrew.Core.StandingOrderTriggers.IsModState(state);

        /// <summary>Apparent wind angle in degrees (positive from starboard): within 10 of dead ahead is no state.</summary>
        public static StandingOrderWindState Classify(float angle)
        {
            float abs = Math.Abs(angle);
            if (abs < 10f)
                return StandingOrderWindState.None;

            bool starboard = angle >= 0f;
            if (abs < 60f)
                return starboard ? StandingOrderWindState.StbdClose : StandingOrderWindState.PortClose;
            if (abs < 115f)
                return starboard ? StandingOrderWindState.StbdBeam : StandingOrderWindState.PortBeam;
            if (abs < 160f)
                return starboard ? StandingOrderWindState.StbdBroad : StandingOrderWindState.PortBroad;
            return starboard ? StandingOrderWindState.StbdRun : StandingOrderWindState.PortRun;
        }

        public static string FormatAngleCoarse(float angle)
        {
            float abs = Math.Abs(angle);
            string side = angle >= 0f ? "Stbd" : "Port";
            if (abs < 10f) return "Ahead";
            if (abs < 60f) return side + " Close";
            if (abs < 115f) return side + " Beam";
            if (abs < 160f) return side + " Broad";
            return side + " Run";
        }

        public static string Label(StandingOrderWindState state)
        {
            switch (state)
            {
                case StandingOrderWindState.PortClose: return "Port Close";
                case StandingOrderWindState.PortBeam: return "Port Beam";
                case StandingOrderWindState.PortBroad: return "Port Broad";
                case StandingOrderWindState.PortRun: return "Port Run";
                case StandingOrderWindState.StbdClose: return "Stbd Close";
                case StandingOrderWindState.StbdBeam: return "Stbd Beam";
                case StandingOrderWindState.StbdBroad: return "Stbd Broad";
                case StandingOrderWindState.StbdRun: return "Stbd Run";
                case StandingOrderWindState.HeelAbove20: return "Heel > 20°";
                case StandingOrderWindState.HeelAbove30: return "Heel > 30°";
                case StandingOrderWindState.HeelAbove40: return "Heel > 40°";
                case StandingOrderWindState.WaterAbove30: return "Water > 30%";
                case StandingOrderWindState.PortPreTack: return "Before Port-to-Stbd Tack";
                case StandingOrderWindState.PortPostTack: return "After Stbd-to-Port Tack";
                case StandingOrderWindState.StbdPreTack: return "Before Stbd-to-Port Tack";
                case StandingOrderWindState.StbdPostTack: return "After Port-to-Stbd Tack";
                case StandingOrderWindState.PortInIrons: return "In Irons, Port-to-Stbd Tack";
                case StandingOrderWindState.StbdInIrons: return "In Irons, Stbd-to-Port Tack";
                default:
                    if (SailwindVirtualCrew.Core.StandingOrderTriggers.IsModState(state))
                        return SailwindVirtualCrew.Core.StandingOrderTriggers.Current?.Label(state) ?? state.ToString();
                    return "Ahead";
            }
        }

        /// <summary>
        /// The condition as a sailor says it (crew speech's <c>{order_name}</c>): "Port Beam", "Starboard Run",
        /// "heel over 20 degrees", "water over 30 percent". <see cref="Label"/> is the window's shorter form.
        /// </summary>
        public static string SpokenLabel(StandingOrderWindState state)
        {
            switch (state)
            {
                case StandingOrderWindState.StbdClose: return "Starboard Close";
                case StandingOrderWindState.StbdBeam: return "Starboard Beam";
                case StandingOrderWindState.StbdBroad: return "Starboard Broad";
                case StandingOrderWindState.StbdRun: return "Starboard Run";
                case StandingOrderWindState.HeelAbove20: return "heel over 20 degrees";
                case StandingOrderWindState.HeelAbove30: return "heel over 30 degrees";
                case StandingOrderWindState.HeelAbove40: return "heel over 40 degrees";
                case StandingOrderWindState.WaterAbove30: return "water over 30 percent";
                default:
                    if (SailwindVirtualCrew.Core.StandingOrderTriggers.IsModState(state))
                        return SailwindVirtualCrew.Core.StandingOrderTriggers.Current?.SpokenLabel(state) ?? Label(state);
                    return Label(state);
            }
        }

        /// <summary>
        /// The mirror image of one of <see cref="PortStates"/>. A tack mirrors as a whole: port to starboard, before and
        /// after, onto starboard to port, so the wind after it goes from starboard to port.
        /// </summary>
        public static bool TryGetMirroredStarboardState(StandingOrderWindState portState, out StandingOrderWindState starboardState)
        {
            switch (portState)
            {
                case StandingOrderWindState.PortClose: starboardState = StandingOrderWindState.StbdClose; return true;
                case StandingOrderWindState.PortBeam: starboardState = StandingOrderWindState.StbdBeam; return true;
                case StandingOrderWindState.PortBroad: starboardState = StandingOrderWindState.StbdBroad; return true;
                case StandingOrderWindState.PortRun: starboardState = StandingOrderWindState.StbdRun; return true;
                case StandingOrderWindState.PortPreTack: starboardState = StandingOrderWindState.StbdPreTack; return true;
                case StandingOrderWindState.PortInIrons: starboardState = StandingOrderWindState.StbdInIrons; return true;
                case StandingOrderWindState.StbdPostTack: starboardState = StandingOrderWindState.PortPostTack; return true;
                default: starboardState = StandingOrderWindState.None; return false;
            }
        }
    }
}
