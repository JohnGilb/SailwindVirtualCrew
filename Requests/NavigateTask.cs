using System;
using System.Collections.Generic;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The ship's navigator takes one reading with an instrument (a copy of the ship's own is held while they work)
    /// and reports a result. A reading that must be taken in its time window and misses it is dropped with a
    /// message. While the Captain sleeps a reading is instant: sleep runs up to 9 times as many game hours per second
    /// (moored), so a few timed readings in a row would outlast the noon window.
    ///
    /// With a mod's instrument it is a turn of several sights, each timed, chosen by the mod one after another
    /// (docs/CrewApi.md, "Taking the sights"). What was taken counts however the turn ends, and a chip log reading that
    /// falls due meanwhile is taken between two sights.
    /// A board task (architecture step 4); replaces NavigateRequest.
    /// </summary>
    public sealed class NavigateTask : CrewTask
    {
        private float startTime;
        private float duration;

        // A mod's instrument only.
        private readonly IReadOnlyList<Instrument> _instead;
        private readonly List<SightReadingSaveData> _taken = new List<SightReadingSaveData>();
        private SightTurn _turn;
        private SightSession _session;
        private ShipItem _held;
        private SightFix _fix;
        private NavigationResult _lastReading;
        private bool _logDue, _heavingLog, _settled;

        public NavigateTask(Instrument instrument, Action<NavigationResult> onComplete, bool requireTimeWindow = true)
            : this(instrument, onComplete, requireTimeWindow, null) { }

        /// <param name="instead">Those the First Officer left alone for this one: ordered after it if they can still add to the fix.</param>
        internal NavigateTask(Instrument instrument, Action<NavigationResult> onComplete, bool requireTimeWindow, IReadOnlyList<Instrument> instead)
        {
            Instrument = instrument;
            RequireTimeWindow = requireTimeWindow;
            OnComplete = onComplete;
            _instead = instead;
        }

        public Instrument Instrument { get; }
        public bool RequireTimeWindow { get; }
        public bool CanEstimateLatitude => Instrument.MeasuresLatitude;
        public bool CanEstimateLongitude => Instrument.MeasuresLongitude;
        public Action<NavigationResult> OnComplete { get; }
        public Crewman Navigator => Assigned.Count > 0 ? Assigned[0] as Crewman : null;
        public float DurationTotal => duration;

        /// <summary>What is being measured now with a mod's instrument; else null.</summary>
        internal string Measuring => _turn?.Current?.Name;
        /// <summary>Which sight of the turn this is, from 1; ours take only one.</summary>
        internal int SightNumber { get; private set; } = 1;

        /// <summary>The reading goes on for this many seconds yet, if it would end sooner.</summary>
        internal void TakeAtLeast(float seconds)
        {
            if (Status == CrewTaskStatus.Working)
                duration = Mathf.Max(duration, Time.time - startTime + seconds);
        }

        /// <summary>A mod's instrument is in use.</summary>
        internal bool TakingSights => _turn != null && Status == CrewTaskStatus.Working;

        public override string Label => Instrument.MeasuresSpeed ? "Heaving the " + Instrument.Label
            : Instrument.IsOurs ? "Plotting Vessel (" + Instrument.Label + ")"
            : "Taking sights (" + Instrument.Label + ")";

        /// <summary>A reading has its time window: it takes the navigator off chart work rather than wait for it.</summary>
        public override bool PreemptsAtAnyPriority => true;

        // The ship's navigator, whoever holds the post.
        public override bool CanBeDoneBy(ICrewMember member) => ReferenceEquals(member, VirtualCrewManager.Instance.Navigator);

        public override double? Progress =>
            Status == CrewTaskStatus.Working ? (duration <= 0f ? 1.0 : Mathf.Clamp01((Time.time - startTime) / duration)) : (double?)null;

        // A reading tied to its time window is dropped when the navigator is free to take it and the window is gone.
        protected override void OnWaiting(double dtSeconds)
        {
            var mgr = VirtualCrewManager.Instance;
            var navigator = mgr.Navigator;
            if (navigator == null || navigator.IsOccupied || !RequireTimeWindow || mgr.IsInstrumentInTimeWindow(Instrument))
                return;
            mgr.AddNavigationMessage(Instrument.Label + " missed its time window.");
            PublishFailure(navigator, "time");
            Fail("missed its time window");
        }

        private void PublishFailure(Crewman navigator, string reason) =>
            CrewRuntime.Publish(new NavigationReading
            {
                CrewId = navigator?.Id, Method = Instrument.EventName, InstrumentId = Instrument.Id, InstrumentName = Instrument.Label,
                Failed = true, Reason = reason, Hours = CrewReactions.GameHoursNow,
            });

        protected override void OnBegin()
        {
            var navigator = Navigator;
            duration = 10f - navigator.Dexterity;
            startTime = Time.time;
            if (!Instrument.IsOurs)
            {
                BeginSights();
                return;
            }
            StartWorking();

            // Done before the board looks at the next pair, so every reading waiting is taken in the same pass.
            if (GameState.sleeping)
            {
                TakeReading();
                return;
            }

            // Take the reading with a copy of the ship's own instrument; it goes when the task does.
            Hold(LocatorUtils.FindItemOnCurrentVessel(Instrument.ItemName), Instrument.ItemName);
        }

        private void Hold(ShipItem tool, string name) =>
            CrewNavigationCoordinator.Instance.HoldTemporaryItem(Navigator, this, CrewTemporaryItems.PrefabFor(tool), name);

        protected override void OnTick(double dtSeconds)
        {
            // One under way when the Captain falls asleep is finished at once too.
            if (Status != CrewTaskStatus.Working || (!GameState.sleeping && Time.time < startTime + duration))
                return;
            if (_turn == null)
                TakeReading();
            else if (_heavingLog)
                EndHeaving();
            else if (SkyHidden)
                EndSights();
            else if (TakeSight())
                NextSight();
            else
                EndSights();
        }

        private void TakeReading()
        {
            Complete();
            VirtualCrewManager.Instance.ReportNavigationReading(this);
        }

        // ------------------------------------------------------------------ a mod's instrument

        private bool SkyHidden => Instrument.NeedsSky && WeatherUtils.GetWeatherState() >= WeatherState.Rain;

        private void BeginSights()
        {
            var mgr = VirtualCrewManager.Instance;
            // It may have waited a while for the navigator.
            string problem = !ModInstruments.TryFindItems(Instrument, out var items, out string missing) ? "Can't find " + missing + " nearby!"
                : ModInstruments.WhyNot(Instrument, items);
            if (problem != null)
            {
                mgr.AddNavigationMessage(problem);
                PublishFailure(Navigator, "nothing");
                Fail(problem);
                mgr.OrderReadings(_instead);
                return;
            }
            _held = items[0];
            _session = new SightSession(items);
            _session.Follow(mgr.SessionToJoin(Navigator));
            _turn = ModInstruments.Begin(Instrument, _session);
            NextSight(first: true);
        }

        /// <summary>Starts the next sight, or ends the turn. All at once while the Captain sleeps.</summary>
        private void NextSight(bool first = false)
        {
            while (true)
            {
                if (_logDue && !LogReadAtOnce())
                    return;
                // Asked for before the task shows as working, so that the navigator can say what it is.
                bool more = !SkyHidden && _turn.Next();
                StartWorking();
                if (!more)
                {
                    EndSights();
                    return;
                }
                if (!first)
                    SightNumber++;
                if (!GameState.sleeping)
                {
                    duration = ModInstruments.SightSeconds(Instrument, Navigator);
                    startTime = Time.time;
                    Hold(_held, Instrument.ItemName);
                    if (!first)
                        ChatterSystem.SightBegan(this);
                    return;
                }
                if (!TakeSight())
                {
                    EndSights();
                    return;
                }
                first = false;
            }
        }

        // False when there is no going on.
        private bool TakeSight()
        {
            var fix = VirtualCrewManager.Instance.TakeSight(this, _turn.Current, out var reading, out bool failed);
            if (fix == null)
                return !failed; // out of the instrument's reach: the mod sees no new line, and may choose another
            _fix = fix;
            _lastReading = reading;
            _taken.Add(fix.Session.readings[fix.Session.readings.Count - 1]);
            _session.Follow(fix.Session);
            return true;
        }

        /// <summary>The hourly chip log reading falls due: taken when this sight is done, or the reckoning would lose the hour.</summary>
        internal void HeaveLogNext() => _logDue = true;

        // Reads the chip log now if the Captain sleeps; else starts heaving it, and gives false.
        private bool LogReadAtOnce()
        {
            _logDue = false;
            if (GameState.sleeping)
            {
                VirtualCrewManager.Instance.ReportChipLog(Navigator);
                return true;
            }
            _heavingLog = true;
            duration = 10f - Navigator.Dexterity;
            startTime = Time.time;
            Hold(LocatorUtils.FindItemOnCurrentVessel(Instruments.ChipLog.ItemName), Instruments.ChipLog.ItemName);
            return false;
        }

        private void EndHeaving()
        {
            _heavingLog = false;
            VirtualCrewManager.Instance.ReportChipLog(Navigator);
            NextSight();
        }

        // The turn ran its course, or the sky closed in. Reported once the navigator is free, as other readings are.
        private void EndSights()
        {
            bool hidden = SkyHidden;
            _settled = true;
            Complete();
            Settle(hidden, ranItsCourse: true);
            if (!hidden)
                VirtualCrewManager.Instance.OrderReadings(NavigationRules.StillWanted(_instead, _fix?.Result));
        }

        private void Settle(bool hidden, bool ranItsCourse)
        {
            var mgr = VirtualCrewManager.Instance;
            if (_fix != null)
                mgr.RecordSights(Instrument, _fix, _lastReading, _taken);
            else if (hidden)
                mgr.RecordNavigationResult(NavigationResult.Failure(Instrument, WeatherUtils.GetWeatherState() == WeatherState.Storm ? "the storm" : "the rain"));
            else if (ranItsCourse)
            {
                mgr.AddNavigationMessage("Nothing to measure with the " + Instrument.Label + ".");
                PublishFailure(Navigator, "nothing");
            }
        }

        protected override void OnFinished()
        {
            CrewNavigationCoordinator.Instance.ReleaseTemporaryItem(Navigator, this);
            if (_turn == null)
                return;
            _turn.Dispose();
            if (_settled)
                return;
            // Cancelled, or called away: what was taken counts.
            _settled = true;
            Settle(hidden: false, ranItsCourse: false);
        }
    }
}
