using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The navigator now and then talks through a reading as they take it: what they sight on, why, and how the instrument is
    /// used (<c>[bark.nav.narrate.&lt;id&gt;]</c>, docs/CrewLinesCatalogue.md section 3). Whether they do is drawn once for
    /// a reading, so with a mod's instrument they talk through every sight of the turn or none. Never loud.
    /// </summary>
    internal static class SightNarration
    {
        private const string Phase = "Chatter";
        private const double DefaultChance = 0.25;
        // They finish what they are saying first, if it won't take long; a sight begun in the middle of more goes untold.
        private const float MostWaitSeconds = 3f;
        // A shorter sight has no time for a second remark.
        private const float RemarkSightSeconds = 15f;

        private static System.Random _random;
        private static long? _taskId;
        private static bool _telling;
        private static int _told, _remarked;
        private static string _crewId;

        /// <summary>The navigator is talking <paramref name="task"/> through.</summary>
        internal static bool Telling(NavigateTask task) => _telling && _taskId == task.Id;

        /// <summary>What <paramref name="crewId"/> said last may have been of a reading: its result waits until they have done.</summary>
        internal static bool LastToldBy(string crewId) => _telling && _crewId == crewId;

        /// <summary>A sight of <paramref name="task"/> begins. True when they talk it through: it wants no other line.</summary>
        internal static bool Begin(NavigateTask task, Crewman crew)
        {
            string key = BarkKeys.Narrate(task.Instrument.Id);
            if (_taskId != task.Id)
            {
                _taskId = task.Id;
                _crewId = crew.Id;
                _told = _remarked = 0;
                _telling = Drawn(key, crew);
            }
            if (!_telling)
                return false;
            if (_told == task.SightNumber)
                return true;
            _told = task.SightNumber;
            if (Say(task, crew, key))
            {
                // Ours are read in 3 to 9 seconds: the instrument stays up until they have done talking about it.
                if (task.Instrument.IsOurs)
                    task.TakeAtLeast(ChatterSystem.QuietIn(crew));
                return true;
            }
            return task.SightNumber > 1;
        }

        /// <summary>Halfway through a long sight they say how it goes.</summary>
        internal static void Tick()
        {
            if (!_telling || _told == _remarked)
                return;
            var task = ChatterSystem.FindTask(_taskId.Value) as NavigateTask;
            if (task == null || task.SightNumber != _told || !task.TakingSights || task.DurationTotal < RemarkSightSeconds || !(task.Progress >= 0.5))
                return;
            _remarked = _told;
            var crew = task.Navigator;
            if (crew != null)
                Say(task, crew, BarkKeys.NarrateReading(task.Instrument.Id));
        }

        private static bool Drawn(string key, Crewman crew)
        {
            var section = CrewSpeech.Lines.Section(key);
            if (section == null || Dockhands.Is(crew))
                return false;
            if (ChatterSystem.ForceAll)
                return true;
            _random = _random ?? new System.Random();
            double chance = ChatterSystem.Gate.Chance(section.Chance(DefaultChance), crew.BaseCharisma);
            if (_random.NextDouble() < chance)
                return true;
            ChatterSystem.Dropped(crew.Name, key, "chance " + chance.ToString("F2") + " missed");
            return false;
        }

        private static bool Say(NavigateTask task, Crewman crew, string key)
        {
            float wait = ChatterSystem.QuietIn(crew);
            if (ChatterSystem.Panicking || wait > MostWaitSeconds)
            {
                ChatterSystem.Dropped(crew.Name, key, ChatterSystem.Panicking ? "panic: only orders" : "still talking");
                return false;
            }
            var ctx = CrewChats.Situation().Set("instrument", task.Instrument.Label).Set("sight", task.SightNumber);
            if (task.Measuring != null) ctx.Set("measured", task.Measuring);
            ctx = ctx.WithSpeaker(crew, CrewSpeech.IsFemale(crew));
            // By what they are worth now, not on paper: a tired genius fumbles too.
            foreach (string section in BarkKeys.ByWits(key, crew.Intelligence))
            {
                var line = CrewSpeech.Picker.Pick(section, ctx);
                if (line == null)
                    continue;
                ChatterSystem.SayParts(crew, line.Parts, section, wait);
                CrewDebugLog.Debug(Phase, crew.Name + " on the " + task.Instrument.Label + ", sight " + task.SightNumber + " [" + section + "]: " + line.Text);
                return true;
            }
            return false;
        }
    }
}
