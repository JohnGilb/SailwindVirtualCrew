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
        WaterAbove30
    }

    [Serializable]
    public class StandingOrderSailSaveData
    {
        public string sailIdentifier;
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
    }

    [Serializable]
    public class StandingOrderConditionSaveData
    {
        public StandingOrderWindState windState;
        public List<StandingOrderSailSaveData> sails = new List<StandingOrderSailSaveData>();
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

        public bool HasAny =>
            HasHalyard || HasSimpleSheet || HasPortSheet || HasStarboardSheet || HasTrim || HasPitch || HasEase;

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
                Ease = Clamp01(data.ease)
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
                Ease = Ease
            };
        }

        /// <summary>A copy for the other tack: port and starboard sheets swap on a two-sheet sail.</summary>
        public StandingOrderTargets Mirrored(bool twoSheets)
        {
            var copy = Clone();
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
        public static readonly StandingOrderWindState[] PortStates =
        {
            StandingOrderWindState.PortClose, StandingOrderWindState.PortBeam,
            StandingOrderWindState.PortBroad, StandingOrderWindState.PortRun,
        };

        public static bool IsSpecialTrigger(StandingOrderWindState state) =>
            state == StandingOrderWindState.HeelAbove20
            || state == StandingOrderWindState.HeelAbove40
            || state == StandingOrderWindState.WaterAbove30;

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
                case StandingOrderWindState.HeelAbove40: return "Heel > 40°";
                case StandingOrderWindState.WaterAbove30: return "Water > 30%";
                default: return "Ahead";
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
                case StandingOrderWindState.HeelAbove40: return "heel over 40 degrees";
                case StandingOrderWindState.WaterAbove30: return "water over 30 percent";
                default: return Label(state);
            }
        }

        public static bool TryGetMirroredStarboardState(StandingOrderWindState portState, out StandingOrderWindState starboardState)
        {
            switch (portState)
            {
                case StandingOrderWindState.PortClose: starboardState = StandingOrderWindState.StbdClose; return true;
                case StandingOrderWindState.PortBeam: starboardState = StandingOrderWindState.StbdBeam; return true;
                case StandingOrderWindState.PortBroad: starboardState = StandingOrderWindState.StbdBroad; return true;
                case StandingOrderWindState.PortRun: starboardState = StandingOrderWindState.StbdRun; return true;
                default: starboardState = StandingOrderWindState.None; return false;
            }
        }
    }
}
