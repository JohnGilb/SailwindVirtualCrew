using System.Collections.Generic;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A crewman's full report ordered from the command wheel: every part of their status, one line after another,
    /// yelled down to the Captain (heard and shown wherever the Captain is and whichever way they look). The parts the
    /// look gives tier by tier (<see cref="PilotReports"/>, <see cref="NavigatorReports"/>) are queued back to back
    /// with a short breath between, instead of waiting for the Captain to keep looking.
    /// </summary>
    internal sealed class YelledReport
    {
        /// <summary>Seconds between one line ending and the next starting.</summary>
        private const float Breath = 0.6f;

        private readonly Crewman _crew;
        private readonly string _phase;
        private readonly List<string> _said = new List<string>();
        private float _at;

        /// <param name="delay">Seconds before the first line.</param>
        internal YelledReport(Crewman crew, string phase, float delay = 0f)
        {
            _at = delay;
            _crew = crew;
            _phase = phase;
        }

        /// <summary>Queues a line from <paramref name="key"/> after whatever has been queued so far.</summary>
        internal string Say(string key, LineContext ctx)
        {
            if (ChatterSystem.Panicking && !SpeechRules.AllowedDuringPanic(key))
                return Note(key, "panic: only orders");
            var line = CrewSpeech.Picker.Pick(key, ctx.WithSpeaker(_crew, CrewSpeech.IsFemale(_crew)));
            if (line == null)
                return Note(key, "no line in [" + key + "] fits");
            _at = ChatterSystem.SayParts(_crew, line.Parts, key, _said.Count == 0 ? _at : _at + Breath, loud: true);
            _said.Add(line.Text);
            CrewDebugLog.Debug(_phase, key + " " + _crew.Name + " (yelled): " + line.Text);
            return "said: " + line.Text;
        }

        /// <summary>Everything queued, for logs and the harness.</summary>
        internal string Result => _said.Count == 0 ? "nothing said" : "said: " + string.Join(" | ", _said.ToArray());

        private string Note(string key, string why)
        {
            ChatterSystem.Dropped(_crew.Name, key, why);
            return why;
        }
    }
}
