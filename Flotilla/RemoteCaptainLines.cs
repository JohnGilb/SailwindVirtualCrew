using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The captain of a ship going alongside, her lines (docs/Flotilla.md, Docking): each goes over as soon as the bollard it is
    /// meant for is in reach, with her still on her way in (<see cref="LineRules"/>). They are kept slack until she lies in her berth.
    /// </summary>
    internal sealed partial class RemoteCaptain
    {
        /// <summary>Her lines are sorted out this near her berth (metres).</summary>
        private const float SortLinesWithin = 100f;
        private const int ThrowsForEach = 3;

        private readonly AssistDrive _harbourEast = AssistRules.InHarbour(), _harbourNorth = AssistRules.InHarbour(), _aside = AssistRules.InHarbour();
        /// <summary>The speed the push is asked for now: it follows the one wanted.</summary>
        private Vector2 _pace;
        private float _asidePace;
        private readonly HashSet<PickupableBoatMooringRope> _flying = new HashSet<PickupableBoatMooringRope>();
        /// <summary>Which line goes to which bollard as she will lie, and the berth that is for.</summary>
        private List<KeyValuePair<PickupableBoatMooringRope, GPButtonDockMooring>> _berthLines;
        private DockingBerth _linesFor;
        /// <summary>A line of hers is ashore, and she isn't in her berth yet.</summary>
        private bool _ashore;
        /// <summary>The second stops every line still in the air when it changes.</summary>
        private int _throws, _haul;

        private static bool SameBerth(DockingBerth a, DockingBerth b) =>
            a != null && b != null && Math.Abs(a.LieX - b.LieX) + Math.Abs(a.LieZ - b.LieZ) < 1f && Math.Abs(RemoteCourse.Delta(a.LieHeading, b.LieHeading)) < 5f;

        // Every second while she is at her docking.
        private void WorkLines()
        {
            var berth = _dockPlan?.Berth;
            if (_dockOut || berth == null || _dock != DockStage.Sailing && _dock != DockStage.Creeping && _dock != DockStage.Sliding && !(_ashore && _dock == DockStage.Planning))
                return;
            if (_linesFor != berth)
            {
                if (_linesFor != null && !SameBerth(_linesFor, berth))
                {
                    if (_ashore)
                        TakeBackLines();
                    ForgetLines();
                }
                if ((InHarbour - new Vector2(berth.LieX, berth.LieZ)).magnitude > SortLinesWithin)
                    return;
                Vector3 origin = _dockAt.transform.position;
                if (_berthLines == null)
                    _berthLines = LinesFor(new Vector3(origin.x + berth.LieX, Top.position.y, origin.z + berth.LieZ), Quaternion.Euler(0f, berth.LieHeading, 0f), berth.Starboard);
                _linesFor = berth;
            }
            // Frozen, they are made fast when she lies in her berth (MoorFrozen).
            bool ready = !Holds && Sails.SailsSet == 0 && _drift.magnitude < LineRules.MostSpeedToThrow;
            foreach (var line in _berthLines)
            {
                if (!line.Key || !line.Value)
                    continue;
                if (line.Key.IsMoored())
                    KeepSlack(line.Key);
                else if (ready && !_flying.Contains(line.Key) && _throws < _berthLines.Count * ThrowsForEach
                    && Vector3.Distance(MooringLocator.GetRopeAnchorWorld(line.Key), line.Value.transform.position) < LineRules.Reach)
                    Throw(line.Key, line.Value);
            }
        }

        private void Throw(PickupableBoatMooringRope rope, GPButtonDockMooring dock)
        {
            int haul = _haul;
            float far = Vector3.Distance(MooringLocator.GetRopeAnchorWorld(rope), dock.transform.position);
            _throws++;
            _flying.Add(rope);
            MooringRopeThrowAnimator.ThrowTo(rope, dock, () => haul != _haul, ok =>
            {
                if (haul != _haul)
                    return;
                _flying.Remove(rope);
                if (!ok)
                    return;
                // The game makes it just as long as it is now: she has to have room to move.
                KeepSlack(rope);
                string told = "a line is fast over " + far.ToString("F0") + " m";
                RemoteLog.Event(Key, told);
                CrewDebugLog.Info("Flotilla", Key + ": " + told + ".");
                _ashore = true;
            });
        }

        private static void KeepSlack(PickupableBoatMooringRope rope) => HeaveInSurvey.SetLength(rope, LineRules.KeptLength(HeaveInSurvey.Run(rope)));

        // From the way she has on.
        private void StartPushing()
        {
            _harbourEast.Reset();
            _harbourNorth.Reset();
            _pace = Vector2.ClampMagnitude(new Vector2(_moving.x, _moving.z), AssistRules.Speed);
        }

        // Pushed where the water holds her back, so that it doesn't heel her.
        private void Push(Vector3 push) => Body.AddForceAtPosition(push * Body.mass, Body.position, ForceMode.Force);

        // The rest of the way in to the same berth, in the harbour as it was read: read again, her own lines would be in the way.
        private void LookFromHere()
        {
            var at = InHarbour;
            var harbour = _dockPlan.In.Harbour;
            var look = new DockQuestion
            {
                Ship = _dockPlan.Ship, From = new CreepPoint { X = at.x, Z = at.y, Heading = Yaw }, Again = _dockPlan.Berth,
                GoalX = _dockPlan.Berth.LieX, GoalZ = _dockPlan.Berth.LieZ,
            };
            _dock = DockStage.Planning;
            _dockPlanning = Task.Run(() => FindWay(harbour, look));
        }

        // She lies in her berth: whatever isn't over yet goes now, from how she lies.
        private void ThrowLines()
        {
            _dock = DockStage.MakingFast;
            _dockSince = _clock;
            if (Holds)
            {
                MoorFrozen();
                return;
            }
            int fast = _ropes.ropes.Count(r => r && r.IsMoored());
            if (fast > 1 || _flying.Count > 0)
                return;
            foreach (var line in LinesFor(Top.position, Top.rotation, _dockPlan.Berth.Starboard))
                Throw(line.Key, line.Value);
            if (_flying.Count == 0 && fast == 0)
                TryAnew("there is no bollard her lines reach");
        }

        private void TakeBackLines()
        {
            foreach (var r in _ropes.ropes)
                if (r && r.IsMoored())
                {
                    MooringLineTender.Release(r);
                    r.Unmoor();
                    r.ResetRopePos();
                }
            RemoteLog.Event(Key, "lets go her lines");
            CrewDebugLog.Info("Flotilla", Key + " lets go her lines.");
        }

        private void ForgetLines()
        {
            _haul++;
            _ashore = false;
            _throws = 0;
            _flying.Clear();
            _berthLines = null;
            _linesFor = null;
        }
    }
}
