namespace SailwindVirtualCrew
{
    /// <summary>The crewman's save record (the save model stays in the plugin, see VirtualCrewSaveData).</summary>
    public static class CrewmanSave
    {
        public static CrewmanSaveData ToSaveData(this Crewman c) => new CrewmanSaveData
        {
            id = c.Id,
            name = c.Name, role = c.Role, roleId = c.RoleId,
            strength = c.BaseStrength, dexterity = c.BaseDexterity, constitution = c.BaseConstitution,
            intelligence = c.BaseIntelligence, wisdom = c.BaseWisdom, charisma = c.BaseCharisma,
            advStrength = c.AdvStrength, advDexterity = c.AdvDexterity, advConstitution = c.AdvConstitution,
            advIntelligence = c.AdvIntelligence, advWisdom = c.AdvWisdom, advCharisma = c.AdvCharisma,
            currentStamina = c.CurrentStamina,
            modelIndex = c.ModelIndex,
            shift = c.Shift,
            adrenalineCrash = c.AdrenalineCrash,
            appearance = c.Appearance,
            voice = c.Voice.ToSaveData(),
            saidFirsts = c.SaidFirsts.Count > 0 ? new System.Collections.Generic.List<string>(c.SaidFirsts) : null,
            refreshBonus = c.RefreshBonus,
            refreshUntilDay = c.RefreshBonus > 0 ? c.RefreshUntilDay : 0,
            blusterRemoved = c.BlusterRemoved,
            scrutinyProgress = ScrutinyProgress(c),
            watchDayShift = (int)c.WatchDay.StartShift,
            watchDaySpoiled = c.WatchDay.Spoiled,
            watchDayOfficers = c.WatchDay.Officers.Count > 0 ? new System.Collections.Generic.Dictionary<string, int>(c.WatchDay.Officers) : null,
            wanderLimited = Core.DowntimeRules.IsLimited(c.WanderRadius),
            wanderRadius = Core.DowntimeRules.IsLimited(c.WanderRadius) ? c.WanderRadius : 0f
        };

        // Null when no level has any progress, to keep untouched crew's records short.
        private static System.Collections.Generic.List<int> ScrutinyProgress(Crewman c)
        {
            var progress = new System.Collections.Generic.List<int>();
            bool any = false;
            for (int level = 1; level <= Core.BlusterScrutiny.MaxRemoval; level++)
            {
                progress.Add(c.ScrutinyProgress(level));
                any |= progress[level - 1] > 0;
            }
            return any ? progress : null;
        }

        public static VoiceSaveData ToSaveData(this Core.VoiceProfile v) => v == null ? null : new VoiceSaveData
        {
            sampleSet = v.Voice,
            octave = v.Octave,
            root = v.Root,
            scale = v.Scale,
            delay = v.Delay,
            variance = v.Variance,
            noteVar = v.NoteVar,
            custom = v.Custom
        };

        /// <summary>The saved voice, repaired if hand-edited out of range; null when none was saved.</summary>
        public static Core.VoiceProfile ToProfile(this VoiceSaveData d) => d == null ? null : new Core.VoiceProfile
        {
            Voice = d.sampleSet,
            Octave = d.octave,
            Root = d.root,
            Scale = d.scale,
            Delay = d.delay,
            Variance = d.variance,
            NoteVar = d.noteVar,
            Custom = d.custom
        }.Normalize();
    }
}
