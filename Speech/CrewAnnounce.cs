using System;
using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the crew tell the Captain that used to be the game's announcement banner (filled barrels, cargo loaded, a
    /// trader refusing a half-empty barrel…): said by the crewman concerned, in their speech balloon, so it doesn't
    /// fight the game's own announcements for the top of the screen. When nobody who would say it can be heard (no body
    /// aboard, another deck, too far, speech off, the Captain busy in a menu), the old banner shows instead, so nothing
    /// is lost.
    /// <list type="bullet">
    /// <item><see cref="Say"/>: a given crewman says a line now, else the banner.</item>
    /// <item><see cref="Yell"/>: the same, yelled, so it is heard and shown however far off the Captain is.</item>
    /// <item><see cref="SayByRole"/>: the first of some roles who can be heard says it, else the banner.</item>
    /// <item><see cref="UnlessSpoken"/>: for news the crew already react to on their own (the panic call, a new hire's
    /// welcome): the banner only if none of those lines was heard within a moment.</item>
    /// </list>
    /// </summary>
    internal static class CrewAnnounce
    {
        private const string Phase = "Chatter";

        private struct Pending
        {
            internal string Prefix;
            internal string Banner;
            internal float Since;
            internal float Due;
        }

        private static readonly Dictionary<string, float> _heardAt = new Dictionary<string, float>();
        private static readonly List<Pending> _pending = new List<Pending>();

        /// <summary>Banners shown, newest last (for the harness).</summary>
        internal static readonly List<string> Banners = new List<string>();

        internal static void Subscribe(EventBus events, List<IDisposable> into) =>
            into.Add(events.Subscribe<CrewSpoke>(e =>
            {
                if (e.Heard && e.Reason != null) _heardAt[e.Reason] = PlayClock.Now;
            }));

        /// <summary>Whether the Captain would see and hear <paramref name="c"/> say something now.</summary>
        internal static bool CanBeHeard(Crewman c)
        {
            if (c == null || Dockhands.Is(c) || !CrewSpeech.Enabled || ChatterSystem.PlayerBusy) return false;
            var nav = CrewNavigationCoordinator.Instance;
            var cam = Camera.main;
            if (nav == null || !cam || !nav.TryGetCrewWorldPose(c, out var feet, out _)) return false;
            return (feet - cam.transform.position).magnitude < BalloonLayer.MaxDistance && ChatterSystem.Heard(c);
        }

        /// <summary><paramref name="c"/> says a line from <paramref name="key"/> now; else <paramref name="banner"/> shows. True if said.</summary>
        internal static bool Say(Crewman c, string key, LineContext ctx, string banner)
        {
            if (CanBeHeard(c))
            {
                string said = ChatterSystem.TrySay(c, key, ctx ?? new LineContext(), 1, null, 0, force: true);
                if (said.StartsWith("said")) return true;
                CrewDebugLog.Debug(Phase, "announce [" + key + "] by " + c.Name + ": " + said + "; banner instead");
            }
            Banner(banner);
            return false;
        }

        /// <summary>
        /// <paramref name="c"/> yells a line from <paramref name="key"/> to the Captain, wherever the Captain is (ashore at
        /// the trader, on another deck), once they have finished what they are saying. The <paramref name="banner"/> shows
        /// only when they have no body aboard, speech is off or the Captain is busy. True if said.
        /// </summary>
        internal static bool Yell(Crewman c, string key, LineContext ctx, string banner)
        {
            string said = CannotYell(c)
                ?? new YelledReport(c, Phase, ChatterSystem.QuietIn(c)).Say(key, ctx ?? new LineContext());
            if (said.StartsWith("said")) return true;
            CrewDebugLog.Debug(Phase, "announce [" + key + "] by " + c?.Name + ": " + said + "; banner instead");
            Banner(banner);
            return false;
        }

        private static string CannotYell(Crewman c)
        {
            if (c == null || Dockhands.Is(c)) return "not one of the crew";
            if (!CrewSpeech.Enabled || ChatterSystem.PlayerBusy) return ChatterSystem.MayNotTalkReason();
            var nav = CrewNavigationCoordinator.Instance;
            return nav != null && nav.TryGetCrewWorldPose(c, out _, out _) ? null : "no body aboard";
        }

        /// <summary>The first crewman of <paramref name="roles"/> (in that order) who can be heard says it; else the banner.</summary>
        internal static bool SayByRole(string key, LineContext ctx, string banner, params ShipRole[] roles)
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr != null)
                foreach (var role in roles)
                    foreach (var c in mgr.Crew)
                        if (c.Role == role && CanBeHeard(c))
                            return Say(c, key, ctx, banner);
            Banner(banner);
            return false;
        }

        /// <summary>
        /// The crew answer this on their own (a reaction or a bark): <paramref name="banner"/> shows only if no line whose
        /// section starts with <paramref name="sectionPrefix"/> is heard within <paramref name="seconds"/>.
        /// </summary>
        internal static void UnlessSpoken(string sectionPrefix, string banner, float seconds = 3f) =>
            _pending.Add(new Pending { Prefix = sectionPrefix, Banner = banner, Since = PlayClock.Now, Due = PlayClock.Now + seconds });

        /// <summary>The old announcement banner.</summary>
        internal static void Banner(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            Banners.Add(text);
            if (Banners.Count > 20) Banners.RemoveAt(0);
            NotificationUi.instance?.ShowNotification(text);
        }

        /// <summary>Each frame: the banners of news nobody spoke up about.</summary>
        internal static void Tick()
        {
            if (_pending.Count == 0) return;
            float now = PlayClock.Now;
            for (int i = 0; i < _pending.Count; i++)
            {
                var p = _pending[i];
                if (now < p.Due) continue;
                _pending.RemoveAt(i--);
                if (!HeardSince(p.Prefix, p.Since))
                    Banner(p.Banner);
            }
        }

        private static bool HeardSince(string prefix, float since)
        {
            foreach (var kv in _heardAt)
                if (kv.Value >= since && kv.Key.StartsWith(prefix, StringComparison.Ordinal))
                    return true;
            return false;
        }

        /// <summary>Harness: the banners shown since the list was last cleared, and clears it.</summary>
        internal static List<string> TakeBanners()
        {
            var list = new List<string>(Banners);
            Banners.Clear();
            return list;
        }

        internal static void Shutdown()
        {
            _heardAt.Clear();
            _pending.Clear();
            Banners.Clear();
        }
    }
}
