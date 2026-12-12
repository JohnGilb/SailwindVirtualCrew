using System.Collections.Generic;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The lines in one speaker's speech balloon (docs/CrewChatter.md): each appears letter by letter at full strength,
    /// then fades over 5 s. They read top to bottom, oldest first, so a new line goes in at the bottom by the tail; when
    /// an old one has faded it collapses and the balloon shrinks round the rest. More than three at once hurries the
    /// oldest away.
    /// </summary>
    internal sealed class SpeechStack
    {
        private const float FadeSeconds = 5f;
        private const float HurriedFadeSeconds = 0.6f;
        private const float CollapseSeconds = 0.45f;
        private const int MaxBubbles = 3;

        private sealed class Bubble
        {
            internal SpeechBalloon.Line Line;
            internal Utterance Said;
            internal float FadeStart = -1f;
            internal float CollapseStart = -1f;
            internal bool Hurry;
            internal bool Revealing => FadeStart < 0f;
            internal bool Collapsing => CollapseStart >= 0f;
        }

        private readonly SpeechBalloon _balloon;
        // Oldest first: the oldest at the top of the balloon, the newest at the bottom.
        private readonly List<Bubble> _bubbles = new List<Bubble>();

        internal SpeechStack(SpeechBalloon balloon)
        {
            _balloon = balloon;
        }

        internal int Count => _bubbles.Count;

        internal SpeechBalloon Balloon => _balloon;

        /// <summary>A line is still being said (not yet fading).</summary>
        internal bool Revealing
        {
            get
            {
                foreach (var b in _bubbles) if (b.Revealing) return true;
                return false;
            }
        }

        /// <summary>
        /// The lines shown, oldest first, each with its state and its height in the balloon (from the bottom, screen
        /// units), for the harness.
        /// </summary>
        internal List<string> Describe()
        {
            var list = new List<string>();
            foreach (var b in _bubbles)
                list.Add((b.Revealing ? "saying" : b.Collapsing ? "gone" : "fading") + " y=" + b.Line.Y.ToString("F1")
                         + " " + b.Line.Revealed + "/" + b.Line.Plain.Length + ": " + b.Line.Plain.Replace('\n', ' '));
            return list;
        }

        internal void Add(Utterance line)
        {
            _bubbles.Add(new Bubble { Line = _balloon.AddLine(line.Text, hidden: true), Said = line });

            int live = 0;
            for (int i = _bubbles.Count - 1; i >= 0; i--)
            {
                if (_bubbles[i].Collapsing) continue;
                if (++live > MaxBubbles) _bubbles[i].Hurry = true;
            }
        }

        internal void Tick(float now, float dt)
        {
            for (int i = _bubbles.Count - 1; i >= 0; i--)
            {
                var b = _bubbles[i];
                if (b.Revealing)
                {
                    b.Line.Reveal(b.Said.Revealed(now));
                    b.Line.SetAlpha(1f);
                    if (b.Said.Finished(now) || b.Hurry)
                    {
                        b.Line.Reveal(b.Line.Plain.Length);
                        b.FadeStart = now;
                    }
                }
                else if (!b.Collapsing)
                {
                    float f = Mathf.Clamp01((now - b.FadeStart) / (b.Hurry ? HurriedFadeSeconds : FadeSeconds));
                    // Stays readable for most of the window, then goes quickly.
                    b.Line.SetAlpha(1f - Mathf.Pow(f, 2.2f));
                    if (f >= 1f)
                        b.CollapseStart = now;
                }
                else
                {
                    float t = Mathf.Clamp01((now - b.CollapseStart) / CollapseSeconds);
                    b.Line.HeightScale = 1f - t * t * (3f - 2f * t);
                    if (t >= 1f)
                    {
                        _balloon.RemoveLine(b.Line);
                        _bubbles.RemoveAt(i);
                    }
                }
            }
        }

        internal void Clear()
        {
            _balloon.ClearLines();
            _bubbles.Clear();
        }
    }
}
