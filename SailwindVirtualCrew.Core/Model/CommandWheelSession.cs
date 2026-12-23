using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>One wheel on the screen: the main one, or a secondary wheel opened from one of its slices.</summary>
    public sealed class WheelLevel
    {
        /// <summary>Clockwise from <see cref="StartDegrees"/>. On a secondary wheel the first is Back.</summary>
        public IList<WheelOption> Options;
        /// <summary>The wheel's centre from the middle of the screen: right and up, in canvas units.</summary>
        public float CentreX, CentreY;
        /// <summary>Where the first slice is centred, clockwise from the top.</summary>
        public float StartDegrees;
        /// <summary>Drawn size, 1 for the main wheel. The centre (Cancel) doesn't scale.</summary>
        public float Scale = 1f;
        public float OuterRadius;
        /// <summary>How far each slice has filled, 0 to 1; only slices the cursor is held on do (<see cref="WheelOption.Hold"/>).</summary>
        public float[] Fill;

        internal WheelOption Opener;
        /// <summary>A slice that won't fill until the cursor has been off it, or -1.</summary>
        internal int Blocked = -1;

        public float SliceCentre(int index) => StartDegrees + CommandWheel.SliceCenterDegrees(Options, index);
        public float SliceSpan(int index) => CommandWheel.SliceDegrees(Options, index);
    }

    /// <summary>What moving the cursor did to the wheels.</summary>
    public enum WheelChange
    {
        None,
        /// <summary>A secondary wheel opened over the one before.</summary>
        Opened,
        /// <summary>Back: the secondary wheel closed.</summary>
        WentBack,
    }

    /// <summary>
    /// The open command wheel (docs/CommandWheelExtensions.md): which wheel is in use, what the cursor is on, the slices
    /// that fill while the cursor is held on them, and the order a release gives. No Unity in it: the cursor comes in as
    /// canvas units from the middle of the screen, right and up.
    /// </summary>
    public sealed class CommandWheelSession
    {
        /// <summary>Seconds the cursor is held on a slice to open its wheel.</summary>
        public const float OpenSeconds = 0.75f;
        /// <summary>Seconds it is held on Back to return.</summary>
        public const float BackSeconds = 0.4f;
        /// <summary>A full slice the cursor has left empties in this long.</summary>
        public const float DrainSeconds = 0.2f;
        /// <summary>A secondary wheel's size: centred on the main wheel's rim it still fits a screen 1080 units tall.</summary>
        public const float SecondaryScale = 0.8f;
        /// <summary>The longest frame that counts in full, so a hitch doesn't open a wheel.</summary>
        private const float MaxStep = 0.1f;

        private readonly List<WheelLevel> _levels = new List<WheelLevel>();

        public CommandWheelSession(IList<WheelOption> options)
        {
            _levels.Add(new WheelLevel
            {
                Options = options,
                OuterRadius = CommandWheel.OuterRadius(options.Count),
                Fill = new float[options.Count],
            });
            Slice = CommandWheel.Cancel;
            Outer = -1;
        }

        public IList<WheelLevel> Levels => _levels;
        public WheelLevel Current => _levels[_levels.Count - 1];
        /// <summary>The slice of the current wheel the cursor is on, or <see cref="CommandWheel.Cancel"/>.</summary>
        public int Slice { get; private set; }
        /// <summary>Which of that slice's outer slices the cursor is on, or -1 for the slice itself.</summary>
        public int Outer { get; private set; }

        /// <summary>The option under the cursor; null on Cancel.</summary>
        public WheelOption Pointed =>
            Slice < 0 ? null : Outer >= 0 ? Current.Options[Slice].Outer[Outer] : Current.Options[Slice];

        /// <summary>The order the button gives if released now; null on Cancel and on a slice that is held, not chosen.</summary>
        public WheelOption Choice => Pointed != null && !Pointed.Hold ? Pointed : null;

        /// <summary>The cursor is at (<paramref name="x"/>, <paramref name="y"/>), <paramref name="seconds"/> after the last call.</summary>
        public WheelChange Move(float x, float y, float seconds)
        {
            var level = Current;
            float dx = x - level.CentreX, dy = y - level.CentreY;
            Point(level, dx, dy);

            // A slice fills only under the cursor: inside the rim, so the wheel it opens always fits the screen.
            bool onWheel = dx * dx + dy * dy <= level.OuterRadius * level.OuterRadius;
            int held = onWheel && Slice >= 0 && level.Options[Slice].Hold ? Slice : -1;
            if (level.Blocked != held)
                level.Blocked = -1;
            float step = Math.Max(0f, Math.Min(seconds, MaxStep));
            for (int i = 0; i < level.Fill.Length; i++)
            {
                if (i != held || level.Blocked == i)
                {
                    level.Fill[i] = Math.Max(0f, level.Fill[i] - step / DrainSeconds);
                    continue;
                }
                bool back = level.Options[i].Action == WheelAction.Back;
                level.Fill[i] = Math.Min(1f, level.Fill[i] + step / (back ? BackSeconds : OpenSeconds));
                if (level.Fill[i] < 0.9999f)
                    continue;
                level.Fill[i] = 0f;
                if (back)
                    GoBack(x, y);
                else
                    Open(level.Options[i], x, y);
                return back ? WheelChange.WentBack : WheelChange.Opened;
            }
            return WheelChange.None;
        }

        private void Point(WheelLevel level, float dx, float dy)
        {
            Outer = -1;
            Slice = CommandWheel.Pick(dx, dy, level.Options, CommandWheel.InnerRadius, level.StartDegrees);
            if (Slice < 0 || dx * dx + dy * dy <= level.OuterRadius * level.OuterRadius)
                return;
            Outer = CommandWheel.PickOuter(dx, dy, level.SliceCentre(Slice), level.Options.Count, level.Options[Slice].Outer?.Count ?? 0);
        }

        // The new wheel is centred on the cursor, with Back towards the centre of the one it came from.
        private void Open(WheelOption option, float x, float y)
        {
            var from = Current;
            var options = new List<WheelOption> { CommandWheel.BackOption() };
            options.AddRange(option.Children);
            _levels.Add(new WheelLevel
            {
                Options = options,
                Opener = option,
                CentreX = x,
                CentreY = y,
                StartDegrees = CommandWheel.Degrees(from.CentreX - x, from.CentreY - y),
                Scale = SecondaryScale,
                OuterRadius = CommandWheel.OuterRadius(options.Count) * SecondaryScale,
                Fill = new float[options.Count],
            });
            Slice = CommandWheel.Cancel;
            Outer = -1;
        }

        // The cursor is usually still over the slice that opened the wheel: it must leave that before it fills again.
        private void GoBack(float x, float y)
        {
            var opener = Current.Opener;
            _levels.RemoveAt(_levels.Count - 1);
            var level = Current;
            level.Blocked = level.Options.IndexOf(opener);
            Point(level, x - level.CentreX, y - level.CentreY);
        }
    }
}
