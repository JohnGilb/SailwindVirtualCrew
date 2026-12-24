using System;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The tide in a remote captain's docking (docs/Flotilla.md, Waiting for the tide). She plans for the water there will be until
    /// she is made fast, or well out, as the flagship does. Too deep for her berth on this tide, she works out when one will take
    /// her, tells the Captain, and goes in then.
    /// </summary>
    internal sealed partial class RemoteCaptain
    {
        /// <summary>Seconds to be clear of the quays; and to weigh, slide in and make fast, over and above the way itself.</summary>
        private const float LeaveSeconds = 300f, BerthingSeconds = 120f;
        /// <summary>Reckoned metres a second along a way in: at the very best, and creeping.</summary>
        private const float FastestIn = 3f, CreepsAt = 1.2f;
        /// <summary>However soon the tide serves, she doesn't look again before this (hours).</summary>
        private const double LeastWait = 0.25;

        private static double HoursNow => CrewReactions.GameHoursNow;

        // On the main thread.
        private static void AskForTide(DockQuestion look, IslandSurvey survey)
        {
            look.Low = look.Input.SeaLevel;
            look.Tide = DockingSurvey.Tide(survey);
            look.SeaNow = DockingSurvey.SeaNow() - SimpleTidesBridge.DefaultSeaLevel();
            look.HoursASecond = DockingSurvey.AwakeHoursASecond();
        }

        /// <summary>The way in or out on the tide there is. On another thread.</summary>
        private static DockPlan WayOnTide(DockQuestion look)
        {
            DockingHarbour harbour;
            string refused = null;
            DockPlan Creeping(DockPlan found)
            {
                found.Log = (refused == null ? "" : refused + "; ") + found.Log;
                return found;
            }
            if (look.Leaving)
            {
                harbour = new DockingHarbour(look.Input.At(look.SeaIn(LeaveSeconds)), look.Ship);
                var outward = FindSailed(harbour, look, out refused) ?? Creeping(FindWay(harbour, look));
                if (outward.Path != null)
                    outward.Picture = harbour.Picture();
                else
                    outward.Tide = TideToLeave(harbour, look);
                return Noted(outward, harbour, look);
            }
            float dx = look.GoalX - look.From.X, dz = look.GoalZ - look.From.Z;
            float soonest = 60f + Mathf.Sqrt(dx * dx + dz * dz) / FastestIn, seconds = soonest;
            DockPlan way;
            for (int again = 0; ; again++)
            {
                // How long she takes is only known with a way: if the tide falls further meanwhile, she looks again.
                float sea = again < 3 ? look.SeaIn(seconds) : look.Low;
                harbour = new DockingHarbour(look.Input.At(sea), look.Ship);
                way = FindSailed(harbour, look, out refused);
                if (way == null && look.OnlySail)
                    return Noted(new DockPlan { Log = refused }, harbour, look);
                way = way ?? Creeping(FindWay(harbour, look));
                float takes = way.Path == null ? 0f : SecondsIn(way);
                if (takes <= seconds || look.SeaIn(takes) > sea - 0.02f)
                    break;
                seconds = takes;
            }
            if (way.Path != null)
            {
                way.Picture = harbour.Picture();
                return Noted(way, harbour, look);
            }
            Noted(way, harbour, look);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var tide = TideWait.Find(look.Input.At(harbour.SeaLevel), look.Ship, look.Tide, look.GoalX, look.GoalZ, look.HoursASecond, soonest, h =>
            {
                var found = FindWay(h, look);
                return found.Path == null ? (float?)null : SecondsIn(found);
            });
            way.Log += look.Tide == null ? "" : (tide.HasValue ? "; she could get in at " + tide.Value.Sea.ToString("F2") + " m, in " + tide.Value.Hours.ToString("F1") + " hours"
                : "; no tide will take her in either") + ", worked out in " + clock.ElapsedMilliseconds + " ms";
            if (look.Anchorage != null)
            {
                // There she is to lie clear at low water too.
                var ebb = harbour.SeaLevel == look.Low ? harbour : new DockingHarbour(look.Input.At(look.Low), look.Ship);
                var anchorage = FindAnchorage(ebb, look, way.Free);
                anchorage.Log = way.Log + "; " + anchorage.Log;
                if (anchorage.Path != null)
                    anchorage.Picture = ebb.Picture();
                way = anchorage;
            }
            way.Tide = tide;
            return way;
        }

        private static DockPlan Noted(DockPlan way, DockingHarbour harbour, DockQuestion look)
        {
            if (look.Tide != null)
                way.Log += "; planned for a sea of " + harbour.SeaLevel.ToString("F2") + " m, " + look.Tide;
            return way;
        }

        private static float SecondsIn(DockPlan way) => way.In != null ? way.In.SecondsToTieUp() : CreepPlanner.Length(way.Path) / CreepsAt + BerthingSeconds;

        // She went in on a higher tide than this, and has taken the ground, or nearly.
        private static TideChance? TideToLeave(DockingHarbour harbour, DockQuestion look)
        {
            if (look.Tide == null)
                return null;
            float need = harbour.SeaNeeded(look.From.X, look.From.Z, look.From.Heading * Mathf.Deg2Rad, 0f, out _, true);
            if (need <= harbour.SeaLevel)
                return null;
            var hours = look.Tide.HoursUntilAbove(need, LeaveSeconds * look.HoursASecond);
            return hours.HasValue ? new TideChance { Hours = hours.Value, Sea = need } : (TideChance?)null;
        }

        // ------------------------------------------------------------------ waiting

        /// <summary>She lies waiting for the tide to go alongside.</summary>
        private bool WaitsForTide => _under != null && _under.docksAtHours > 0;

        private string DocksWhen => "will start docking " + TideWait.In(_under.docksAtHours - HoursNow);

        private void WaitForTide(TideChance? tide)
        {
            _under.docksAtHours = tide.HasValue ? HoursNow + Math.Max(LeastWait, tide.Value.Hours) : 0;
            if (tide.HasValue)
                RemoteLog.Event(Key, "waits for the tide, " + tide.Value.Hours.ToString("F1") + " hours");
        }

        // Every second while she follows: lying off the flagship's port, she goes in when the tide serves.
        private void MindTide()
        {
            if (!WaitsForTide || !Berths || !_under.arrived || HoursNow < _under.docksAtHours)
                return;
            if (_under.docked || _under.moored || Moored(_ropes))
            {
                _under.docksAtHours = 0;
                return;
            }
            if (GameState.sleeping)
            {
                // Nobody sees it: she has gone in on that tide, and is set down alongside in the morning.
                if (!FlotillaSea.FlagshipMoored || _dock != DockStage.None)
                    return;
                _under.docksAtHours = 0;
                _under.atPort = _under.moored = true;
                _station = null;
                CrewDebugLog.Info("Flotilla", Key + " counts as moored: the tide served while the Captain slept.");
                return;
            }
            if (MayComeAlongside)
                GoAlongside("the tide serves");
        }

        // Too shallow to leave her berth: she tries again when the tide has risen.
        private void WaitToLeave(TideChance tide)
        {
            double hours = Math.Max(LeastWait, tide.Hours);
            FlotillaService.Tell(Key, "the tide is too low for her to leave her berth, and she will put out " + TideWait.In(hours));
            ForgetDocking((float)(hours / Math.Max(1e-5, DockingSurvey.AwakeHoursASecond())));
        }
    }
}
