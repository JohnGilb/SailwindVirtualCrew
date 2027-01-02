using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Line and wedge (docs/Formations.md): the places, the axis, and five ships sailed through turns, a beat and a shoal.</summary>
    [TestFixture]
    public class FlotillaFormationTests
    {
        private static float S(float d) => (float)Math.Sin(d * Math.PI / 180);
        private static float C(float d) => (float)Math.Cos(d * Math.PI / 180);

        // ------------------------------------------------------------------ places

        [TestCase(1, 1, -1)]
        [TestCase(2, 1, 1)]
        [TestCase(3, 2, 0)]
        [TestCase(4, 2, -2)]
        [TestCase(5, 2, 2)]
        [TestCase(6, 3, -1)]
        [TestCase(7, 3, 1)]
        [TestCase(8, 3, -3)]
        [TestCase(9, 3, 3)]
        [TestCase(10, 4, 0)]
        public void PlacesFillFromTheMiddlePortFirst(int place, int rank, int column)
        {
            FormationRules.Slot(place, out int r, out int c);
            Assert.That(r, Is.EqualTo(rank));
            Assert.That(c, Is.EqualTo(column));
        }

        [Test]
        public void TheWedgeOfTheSketchAtFiveMetresASecond()
        {
            // S = 150 m at 5 m/s.
            float spacing = FollowRules.Spacing(5f, 20f);
            Assert.That(spacing, Is.EqualTo(150f));
            var at = new Dictionary<int, float[]> { { 1, new[] { 150f, -112.5f } }, { 2, new[] { 150f, 112.5f } }, { 3, new[] { 300f, 0f } }, { 4, new[] { 300f, -225f } }, { 5, new[] { 300f, 225f } } };
            foreach (var p in at)
            {
                FormationRules.Offset(p.Key, spacing, out float back, out float right);
                Assert.That(back, Is.EqualTo(p.Value[0]).Within(0.01), "place " + p.Key);
                Assert.That(right, Is.EqualTo(p.Value[1]).Within(0.01), "place " + p.Key);
            }
            Assert.That(FormationRules.Reach(5, spacing), Is.EqualTo(375f).Within(0.01));
            Assert.That(FormationRules.Width(5, spacing), Is.EqualTo(450f).Within(0.01));
        }

        [TestCase(0f)]
        [TestCase(90f)]
        [TestCase(225f)]
        public void PortIsToPortWhicheverWayTheAxisLies(float axis)
        {
            FormationRules.Station(0f, 0f, axis, 1, 100f, out float x, out float z);
            float before = x * S(axis) + z * C(axis), right = x * C(axis) - z * S(axis);
            Assert.That(before, Is.EqualTo(-100f).Within(0.01));
            Assert.That(right, Is.EqualTo(-75f).Within(0.01));
        }

        [Test]
        public void ASavedNumberItDoesNotKnowIsTheLine()
        {
            Assert.That(FormationRules.FromSaved(1), Is.EqualTo(FlotillaFormation.Wedge));
            Assert.That(FormationRules.FromSaved(0), Is.EqualTo(FlotillaFormation.Line));
            Assert.That(FormationRules.FromSaved(7), Is.EqualTo(FlotillaFormation.Line));
        }

        // ------------------------------------------------------------------ the axis

        [Test]
        public void TheAxisPivotsSoTheOutermostPlaceMovesAMetreASecond()
        {
            var axis = new FormationAxis();
            axis.Update(0f, 5f, 375f, 1f);
            Assert.That(axis.Heading, Is.Zero);
            float fastest = 0f, was = 0f;
            for (int i = 0; i < 3000; i++)
            {
                axis.Update(90f, 5f, 375f, 1f);
                fastest = Math.Max(fastest, Math.Abs(RemoteCourse.Delta(was, axis.Heading)));
                was = axis.Heading;
            }
            // A metre a second at 375 m is 0.153 degrees a second: 90 degrees take at least 589 s.
            Assert.That(fastest, Is.EqualTo(0.1528f).Within(0.001f));
            Assert.That(axis.Heading, Is.EqualTo(90f).Within(0.5f));
        }

        [Test]
        public void ItStandsWhileTheFlagshipHasNoWayOn()
        {
            var axis = new FormationAxis();
            axis.Start(10f);
            for (int i = 0; i < 100; i++) axis.Update(200f, 0.3f, 375f, 1f);
            Assert.That(axis.Heading, Is.EqualTo(10f));
        }

        [Test]
        public void TurnedRightRoundItComesRoundAtOnce()
        {
            var axis = new FormationAxis();
            axis.Start(0f);
            for (int i = 0; i < 25; i++) axis.Update(180f, 4f, 375f, 1f);
            Assert.That(axis.Heading, Is.EqualTo(180f));
        }

        [Test]
        public void TheWedgeFoldsAtOnceAndSpreadsOnlyAfterAMinuteClear()
        {
            var fold = new FormationFold();
            fold.Update(true, 1f);
            Assert.That(fold.Folded);
            for (int i = 0; i < 59; i++) fold.Update(false, 1f);
            Assert.That(fold.Folded);
            fold.Update(false, 1f);
            Assert.That(fold.Folded, Is.False);
        }

        // ------------------------------------------------------------------ the track of a new flagship

        [Test]
        public void ANewFlagshipsFollowersAreNotBunchedAtOnePoint()
        {
            var track = new FollowTrack();
            track.Seed(1000f, 500f, 90f, 600f);
            Assert.That(track.Sailed, Is.EqualTo(600f).Within(0.01));
            track.At(track.Sailed - 300f, 90f, out float x, out float z);
            Assert.That(x, Is.EqualTo(700f).Within(0.01));
            Assert.That(z, Is.EqualTo(500f).Within(0.01));
            Assert.That(track.IsSailed(track.Sailed - 300f), Is.False, "made up, not sailed");
            track.Add(1010f, 500f);
            Assert.That(track.IsSailed(track.Sailed), Is.True);
        }

        // ------------------------------------------------------------------ keeping her place

        private static SeaShip Ship(float x, float z, float heading, float speed) => new SeaShip
        {
            X = x, Z = z, Heading = heading, HalfLength = 12f, Mate = true, VelocityX = speed * S(heading), VelocityZ = speed * C(heading),
        };

        [Test]
        public void InHerPlaceSheSailsTheFlagshipsCourseAtHerSpeed()
        {
            var rules = new FollowRules();
            rules.UpdateWedge(Ship(-75f, -100f, 0f, 3f), Ship(0f, 0f, 0f, 3f), 3f, 0f, 1, 100f, false, 90f, 1f);
            Assert.That(rules.State, Is.EqualTo(FollowState.Station));
            Assert.That(rules.Steer, Is.EqualTo(0f).Within(0.01));
            Assert.That(rules.Speed, Is.EqualTo(3f).Within(0.01));
        }

        [Test]
        public void OffToTheSideSheClosesNoSharperThanTheLimit()
        {
            var rules = new FollowRules();
            rules.UpdateWedge(Ship(50f, -100f, 0f, 3f), Ship(0f, 0f, 0f, 3f), 3f, 0f, 1, 100f, false, 90f, 1f);
            Assert.That(RemoteCourse.Delta(0f, rules.Steer), Is.EqualTo(-FollowRules.MostAcross).Within(0.01));
        }

        [Test]
        public void PastHerPlaceSheSlowsButNeverTurnsBack()
        {
            // Her place is 150 m astern and 112.5 m to port; she is 50 m past it.
            var rules = new FollowRules();
            rules.UpdateWedge(Ship(-112.5f, -100f, 0f, 4f), Ship(0f, 0f, 0f, 4f), 4f, 0f, 1, 150f, false, 90f, 1f);
            Assert.That(rules.State, Is.EqualTo(FollowState.Ahead));
            Assert.That(Math.Abs(RemoteCourse.Delta(0f, rules.Steer)), Is.LessThanOrEqualTo(FollowRules.MostAcross));
            Assert.That(rules.Speed, Is.EqualTo(4f - 2f * 50f / FollowRules.CatchUpSeconds).Within(0.01), "twice as keen as catching up");
        }

        [Test]
        public void AheadOfTheFlagshipAndInHerWaySheSheersOff()
        {
            // Lying almost still 150 m ahead of her, a little to starboard, wind from the north.
            var rules = new FollowRules();
            rules.UpdateWedge(Ship(10f, 150f, 0f, 0.5f), Ship(0f, 0f, 0f, 4f), 4f, 0f, 3, 100f, false, 270f, 1f);
            Assert.That(rules.State, Is.EqualTo(FollowState.Sheer));
            Assert.That(RemoteCourse.Delta(0f, rules.Steer), Is.InRange(30f, 180f), "out to starboard, the side she is on: " + rules.Steer);
            Assert.That(FollowRules.Passing(10f, 150f, rules.Steer, 2.5f, 0f, 0f, 0f, 4f, 0f), Is.GreaterThan(84f));
        }

        /// <summary>How fast the swell throws the flagship sideways (m/s): short waves over longer ones, as a large dhow was recorded in them.</summary>
        private static float Sway(float t, float most) => most * (0.7f * (float)Math.Sin(t * 2 * Math.PI / 5.3) + 0.3f * (float)Math.Sin(t * 2 * Math.PI / 11));

        private static SeaShip InSwell(float heading, float speed, float t, float most)
        {
            var ship = Ship(0f, 0f, heading, speed);
            ship.VelocityX += Sway(t, most) * C(heading);
            ship.VelocityZ -= Sway(t, most) * S(heading);
            return ship;
        }

        [TestCase(-40f, -365f, 5.3f)]
        [TestCase(-100f, -150f, 4.8f)]
        public void TheSwellIsNoTurnOfTheFlagships(float x, float z, float speed)
        {
            // A player's report (2027-01-01): far astern of a flagship sailing straight on, a follower went about to get out of her way.
            var rules = new FollowRules();
            float least = 180f, most = -180f;
            for (float t = 0f; t < 300f; t += 1f)
            {
                rules.UpdateWedge(Ship(x, z, 0f, speed), InSwell(0f, 4.6f, t, 1.8f), 4.6f, 0f, 1, 138f, false, 270f, 1f);
                Assert.That(rules.State, Is.Not.EqualTo(FollowState.Sheer), "at " + t + " s");
                if (t < 60f)
                    continue;
                least = Math.Min(least, RemoteCourse.Delta(0f, rules.Steer));
                most = Math.Max(most, RemoteCourse.Delta(0f, rules.Steer));
            }
            Assert.That(most - least, Is.LessThan(6f), "nor does she steer after every wave");
        }

        // ------------------------------------------------------------------ five ships at sea

        private static SpeedTable Table(float share = 1f)
        {
            // As FlotillaFarTests: nothing inside 30 degrees, 4 m/s from 45 on in 8 m/s of wind.
            float[] winds = { 0f, 4f, 5f, 8f, 12f, 16f };
            var t = new SpeedTable();
            t.Load(winds.SelectMany(w => Enumerable.Range(0, 13).Select(a => a < 2 ? 0f : share * Math.Min(1f, w / 8f) * (a == 2 ? 3f : 4f))).ToArray(), 1f);
            return t;
        }

        private sealed class Follower
        {
            internal int Place;
            internal Reckoning Hull;
            internal readonly FollowRules Rules = new FollowRules();
            internal readonly RemoteCourse Course = new RemoteCourse();
            internal SpeedTable Speeds;
            internal int Avoid, TackSide;
            internal float TackUntil;
            internal bool Gone;

            internal SeaShip Sea => new SeaShip
            {
                X = (float)Hull.X, Z = (float)Hull.Z, Heading = Hull.Heading, HalfLength = 12f, Mate = true,
                VelocityX = Hull.Speed * S(Hull.Heading), VelocityZ = Hull.Speed * C(Hull.Heading),
            };
        }

        /// <summary>A shoal: a box of shallow water, x and z from and to.</summary>
        private struct Shoal
        {
            internal float X0, Z0, X1, Z1;
            internal bool Holds(float x, float z) => x >= X0 && x <= X1 && z >= Z0 && z <= Z1;
        }

        private sealed class Voyage
        {
            internal FlotillaFormation Formation = FlotillaFormation.Wedge;
            internal float WindFrom = 0f, Wind = 8f, Limit = 50f;
            internal float FlagshipSpeed = 3.5f, StartHeading = 90f;
            /// <summary>Second by second, the heading the flagship is to come to.</summary>
            internal Func<float, float> Heading = t => 90f;
            internal int Ships = 5;
            internal float[] Shares;
            internal Shoal? Shoal;
            /// <summary>At this second the Captain boards the ship in this place, and the old flagship lies to.</summary>
            internal float BoardAt = -1f;
            internal int Board = 1;
            /// <summary>Start in line astern rather than in the wedge.</summary>
            internal bool StartInLine;
            internal float SwitchAt = -1f;
            internal FlotillaFormation SwitchTo;
            /// <summary>Every 200 s, so many seconds pass with nothing looked at, then are made up at once.</summary>
            internal int Stall;
            /// <summary>The swell throws the flagship sideways by so much (m/s).</summary>
            internal float Swell;
            internal float Seconds = 1200f;
            /// <summary>Every second from and to these is logged in full.</summary>
            internal float TraceFrom = -1f, TraceTo = -1f;
        }

        private sealed class Outcome
        {
            internal float Least = float.MaxValue, LeastFlagship = float.MaxValue, WorstPlace;
            internal string LeastPair = "";
            internal bool InShoal, FoldedEver;
            /// <summary>Seconds that a follower spent getting out of the flagship's way, all of them together.</summary>
            internal int Sheering;
            internal readonly List<string> Log = new List<string>();
            public override string ToString() => "least " + Least.ToString("F0") + " (" + LeastPair + "), from the flagship " + LeastFlagship.ToString("F0") + ", worst place " + WorstPlace.ToString("F0")
                + (InShoal ? ", IN THE SHOAL" : "") + "\n" + string.Join("\n", Log.Skip(Math.Max(0, Log.Count - 12)));
        }

        /// <summary>
        /// The flagship sails by script; her followers by the same rules they follow in the game: their station, the steering
        /// round the wind, keeping clear of each other and of shoals, and the reckoning that moves a frozen ship.
        /// </summary>
        private static Outcome Sail(Voyage v, float placeAfter = 300f)
        {
            var o = new Outcome();
            var flag = new SeaShip { Heading = v.StartHeading, HalfLength = 15f, Mate = true };
            var oldFlag = (SeaShip?)null;
            float spacing = FollowRules.Spacing(v.FlagshipSpeed, 30f);
            var track = new FollowTrack();
            track.Seed(0f, 0f, v.StartHeading, 2000f);
            var axis = new FormationAxis();
            axis.Start(v.StartHeading);
            var fold = new FormationFold();
            var formation = v.Formation;
            var ships = new List<Follower>();
            for (int p = 1; p <= v.Ships; p++)
            {
                float x, z;
                if (formation == FlotillaFormation.Wedge && !v.StartInLine)
                    FormationRules.Station(0f, 0f, v.StartHeading, p, spacing, out x, out z);
                else
                    track.At(track.Sailed - p * spacing, v.StartHeading, out x, out z);
                ships.Add(new Follower
                {
                    Place = p, Speeds = Table(v.Shares != null && p <= v.Shares.Length ? v.Shares[p - 1] : 1f),
                    Hull = new Reckoning { X = x, Z = z, Heading = v.StartHeading, Speed = v.FlagshipSpeed },
                });
            }
            Func<float, float, bool> shallow = (x, z) => v.Shoal.HasValue && v.Shoal.Value.Holds(x, z);
            float owed = 0f, flagSpeed = v.FlagshipSpeed, smoothSpeed = v.FlagshipSpeed;
            // As FlotillaService.DressLine: places given out again by where the ships are.
            int turns = -1;
            bool wasWedge = false;
            void Assign()
            {
                var live = ships.Where(s => !s.Gone).ToList();
                var given = FormationRules.Assign(live.Select(s => (float)s.Hull.X).ToList(), live.Select(s => (float)s.Hull.Z).ToList(), flag.X, flag.Z, axis.Heading, spacing);
                for (int i = 0; i < live.Count; i++)
                    if (live[i].Place != given[i])
                    {
                        live[i].Place = given[i];
                        live[i].Rules.Reset();
                    }
            }

            for (float t = 0f; t < v.Seconds; t += 1f)
            {
                if (v.SwitchAt >= 0f && t == v.SwitchAt)
                    formation = v.SwitchTo;
                if (v.BoardAt >= 0f && t == v.BoardAt)
                {
                    // The Captain boards one of them: she leads, the old flagship lies to, the others close up.
                    var boarded = ships.First(s => s.Place == v.Board);
                    oldFlag = new SeaShip { X = flag.X, Z = flag.Z, Heading = flag.Heading, HalfLength = flag.HalfLength, Mate = true };
                    var sea = boarded.Sea;
                    flag = new SeaShip { X = sea.X, Z = sea.Z, Heading = sea.Heading, HalfLength = 12f, Mate = true };
                    boarded.Gone = true;
                    int n = 1;
                    foreach (var s in ships.Where(s => !s.Gone).OrderBy(s => s.Place))
                        s.Place = n++;
                    track.Seed(flag.X, flag.Z, flag.Heading, 2000f);
                    axis.Start(flag.Heading);
                    foreach (var s in ships)
                        s.Rules.Reset();
                    turns = -1;
                }

                // The flagship: by script, turning at 4 degrees a second, and losing way head to wind as a ship does in a tack.
                float want = v.Heading(t);
                flag.Heading = RemoteCourse.Compass(flag.Heading + Math.Max(-4f, Math.Min(4f, RemoteCourse.Delta(flag.Heading, want))));
                float offWind = Math.Abs(RemoteCourse.Delta(flag.Heading, v.WindFrom));
                flagSpeed = Math.Min(v.FlagshipSpeed * Math.Max(0.3f, Math.Min(1f, (offWind - 20f) / 30f)), flagSpeed + 0.1f);
                flag.VelocityX = flagSpeed * S(flag.Heading) + Sway(t, v.Swell) * C(flag.Heading);
                flag.VelocityZ = flagSpeed * C(flag.Heading) - Sway(t, v.Swell) * S(flag.Heading);
                flag.X += flag.VelocityX;
                flag.Z += flag.VelocityZ;
                owed += 1f;
                if (v.Stall > 1 && (int)t % 200 >= 100 && (int)t % 200 < 100 + v.Stall)
                    continue;
                track.Add(flag.X, flag.Z);
                var live = ships.Where(s => !s.Gone).ToList();
                float reach = FormationRules.Reach(live.Count, spacing);
                axis.Update(SeaRules.Bearing(flag.VelocityX, flag.VelocityZ), flag.Speed, reach, owed);

                // Land ahead of the wedge: the whole flotilla folds into line.
                bool landAhead = false;
                if (v.Shoal.HasValue)
                {
                    float half = FormationRules.Width(live.Count, spacing) / 2f + 100f;
                    for (float ahead = -reach; ahead <= FormationRules.FoldLook && !landAhead; ahead += 50f)
                        for (float side = -half; side <= half && !landAhead; side += 50f)
                            landAhead = shallow(flag.X + ahead * S(axis.Heading) + side * C(axis.Heading), flag.Z + ahead * C(axis.Heading) - side * S(axis.Heading));
                }
                fold.Update(landAhead, owed);
                o.FoldedEver |= fold.Folded;
                bool wedge = formation == FlotillaFormation.Wedge && !fold.Folded;
                if (wedge && (!wasWedge || axis.Turns != turns))
                    Assign();
                else if (wedge && (int)t % 60 == 0)
                {
                    // And once a minute if it saves a lot, as a ship may be held up behind another on her way to her place.
                    var live1 = ships.Where(s => !s.Gone).ToList();
                    var better = FormationRules.Better(live1.Select(s => (float)s.Hull.X).ToList(), live1.Select(s => (float)s.Hull.Z).ToList(), live1.Select(s => s.Place).ToList(),
                        (int place, out float px, out float pz) => FormationRules.Station(flag.X, flag.Z, axis.Heading, place, spacing, out px, out pz));
                    if (better != null)
                        for (int i = 0; i < live1.Count; i++)
                        {
                            live1[i].Place = better[i];
                            live1[i].Rules.Reset();
                        }
                }
                else if (!wedge && wasWedge)
                {
                    // Into line: the places by where they are, along the track.
                    var live0 = ships.Where(s => !s.Gone).ToList();
                    var given = FormationRules.Assign(live0.Select(s => (float)s.Hull.X).ToList(), live0.Select(s => (float)s.Hull.Z).ToList(),
                        (int place, out float px, out float pz) => track.At(track.Sailed - place * spacing, flag.Heading, out px, out pz));
                    for (int i = 0; i < live0.Count; i++)
                        live0[i].Place = given[i];
                }
                wasWedge = wedge;
                turns = axis.Turns;

                smoothSpeed += (flag.Speed - smoothSpeed) * (1f - (float)Math.Exp(-1f / 5f));
                for (; owed > 0f; owed -= 1f)
                {
                    var then = Hindsight.Of(flag, owed - 1f);
                    foreach (var me in live)
                    {
                        var sea = me.Sea;
                        if (wedge)
                            me.Rules.UpdateWedge(sea, then, smoothSpeed, axis.Heading, me.Place, spacing, false, v.WindFrom, 1f, (x, z) => !shallow(x, z));
                        else
                            me.Rules.Update(sea, then, smoothSpeed, track, me.Place, Hindsight.Spacing(spacing, me.Place, smoothSpeed, owed - 1f), false, v.WindFrom, 1f,
                                (x, z) => !shallow(x, z), null, formation == FlotillaFormation.Wedge ? FormationRules.FoldSlowing : FollowRules.MostCorrection);
                        // Her tack is kept for a minute once changed, as RemoteCaptain.TackSide does.
                        DestinationSteering.Decide(RemoteCourse.Delta(me.Rules.Steer, v.WindFrom), RemoteCourse.Delta(sea.Heading, v.WindFrom), v.Limit, 11.25f, false,
                            RemoteCourse.AheadBand, out int side, t < me.TackUntil ? me.TackSide : 0);
                        if (side != me.TackSide)
                        {
                            if (me.TackSide != 0) me.TackUntil = t + 60f;
                            me.TackSide = side;
                        }
                        me.Course.Update(me.Rules.Steer, sea.Heading, v.WindFrom, v.Limit, false, side);
                        var others = new List<SeaShip> { then };
                        if (oldFlag.HasValue) others.Add(oldFlag.Value);
                        foreach (var other in live)
                            if (other != me)
                            {
                                var os = other.Sea;
                                os.GivesWay = other.Place > me.Place;
                                if (SeaRules.Between(sea, os) < 400f) others.Add(os);
                            }
                        Func<float, float> run = null;
                        if (v.Shoal.HasValue)
                            run = heading =>
                            {
                                for (float d = 0f; d < 400f; d += 10f)
                                    if (shallow(sea.X + d * S(heading), sea.Z + d * C(heading))) return d;
                                return 400f;
                            };
                        float steer = SeaRules.Choose(sea, me.Course.Steer, others, v.WindFrom, v.Limit, run, 300f, ref me.Avoid, out _);
                        me.Hull.Step(1f, steer, me.Rules.Speed, v.WindFrom, v.Wind, me.Speeds);
                    }
                }

                // How it went.
                var all = live.Select(s => new KeyValuePair<string, SeaShip>("#" + s.Place, s.Sea)).ToList();
                all.Add(new KeyValuePair<string, SeaShip>("flagship", flag));
                if (oldFlag.HasValue) all.Add(new KeyValuePair<string, SeaShip>("old flagship", oldFlag.Value));
                for (int i = 0; i < all.Count; i++)
                    for (int j = i + 1; j < all.Count; j++)
                    {
                        // The Captain steers their own ship, and the script doesn't.
                        if (all[i].Key == "flagship" && all[j].Key == "old flagship")
                            continue;
                        float between = SeaRules.Between(all[i].Value, all[j].Value);
                        if (all[i].Key == "flagship" || all[j].Key == "flagship")
                            o.LeastFlagship = Math.Min(o.LeastFlagship, between);
                        if (between < o.Least)
                        {
                            o.Least = between;
                            o.LeastPair = all[i].Key + "/" + all[j].Key + " at " + t;
                        }
                    }
                foreach (var s in live)
                {
                    o.InShoal |= shallow((float)s.Hull.X, (float)s.Hull.Z);
                    o.Sheering += s.Rules.State == FollowState.Sheer ? 1 : 0;
                    if (t >= placeAfter && wedge)
                        o.WorstPlace = Math.Max(o.WorstPlace, SeaRules.Far(s.Rules.StationX - (float)s.Hull.X, s.Rules.StationZ - (float)s.Hull.Z));
                }
                if (t >= v.TraceFrom && t <= v.TraceTo)
                    o.Log.Add(t + "s flag " + flag.X.ToString("F0") + "," + flag.Z.ToString("F0") + " hdg " + flag.Heading.ToString("F0") + ": "
                        + string.Join("; ", live.Select(s => "#" + s.Place + " " + s.Hull.X.ToString("F0") + "," + s.Hull.Z.ToString("F0") + " hdg " + s.Hull.Heading.ToString("F0")
                            + " v " + s.Hull.Speed.ToString("F1") + " " + s.Rules.State + " steer " + s.Rules.Steer.ToString("F0") + " want " + s.Rules.Speed.ToString("F1"))));
                if ((int)t % 60 == 0)
                    o.Log.Add(t + "s axis " + axis.Heading.ToString("F0") + (fold.Folded ? " folded" : "") + ": "
                        + string.Join(", ", live.Select(s => "#" + s.Place + " " + s.Rules.State + " off " + SeaRules.Far(s.Rules.StationX - (float)s.Hull.X, s.Rules.StationZ - (float)s.Hull.Z).ToString("F0"))));
            }
            // For reading after a failure: the harness shows no assertion messages.
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vc-formations");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, TestContext.CurrentContext.Test.Name.Replace('"', '_') + ".txt"), o + "\n\n" + string.Join("\n", o.Log));
            return o;
        }

        private static void Safe(Outcome o)
        {
            Assert.That(o.LeastFlagship, Is.GreaterThan(Kept), "from the flagship: " + o);
            Assert.That(o.Least, Is.GreaterThan(KeptByFollowers), o.ToString());
        }

        /// <summary>Hull to hull: what SeaRules promises the flagship, and a little less between two followers, as in the line.</summary>
        private const float Kept = 40f, KeptByFollowers = 35f;

        [TestCase(90f)]
        [TestCase(200f)]
        public void ReachingTheyKeepTheirPlaces(float course)
        {
            var o = Sail(new Voyage { StartHeading = course, Heading = t => course, Seconds = 900f });
            Assert.That(o.WorstPlace, Is.LessThan(Kept), o.ToString());
            Safe(o);
        }

        [Test]
        public void InASwellTheyKeepTheirPlacesToo()
        {
            var o = Sail(new Voyage { Swell = 1.8f, Seconds = 900f });
            Assert.That(o.Sheering, Is.Zero, o.ToString());
            Assert.That(o.WorstPlace, Is.LessThan(Kept), o.ToString());
            Safe(o);
        }

        [TestCase(90f)]
        [TestCase(-90f)]
        public void InASwellNobodyComesNearThroughAQuarterTurn(float turn)
        {
            var o = Sail(new Voyage { Swell = 1.8f, StartHeading = 180f, Heading = t => t < 300f ? 180f : RemoteCourse.Compass(180f + turn), Seconds = 1500f }, placeAfter: 1300f);
            Safe(o);
            Assert.That(o.WorstPlace, Is.LessThan(Kept), o.ToString());
        }

        [Test]
        public void FromTheLineTheyFormTheWedgeUnderWay()
        {
            var o = Sail(new Voyage { StartInLine = true, Seconds = 1200f }, placeAfter: 900f);
            Assert.That(o.WorstPlace, Is.LessThan(Kept), o.ToString());
            Safe(o);
        }

        [Test]
        public void FromTheWedgeTheyFallIntoLineUnderWay()
        {
            var o = Sail(new Voyage { SwitchAt = 200f, SwitchTo = FlotillaFormation.Line, Seconds = 1200f });
            Safe(o);
        }

        [TestCase(90f)]
        [TestCase(-90f)]
        public void ThroughAQuarterTurnNobodyComesNear(float turn)
        {
            var o = Sail(new Voyage { StartHeading = 180f, Heading = t => t < 300f ? 180f : RemoteCourse.Compass(180f + turn), Seconds = 1500f }, placeAfter: 1300f);
            Safe(o);
            Assert.That(o.WorstPlace, Is.LessThan(Kept), o.ToString());
        }

        [Test]
        public void ThroughATurnRightRoundNobodyComesNear()
        {
            var o = Sail(new Voyage { Heading = t => t < 300f ? 90f : 270f, Seconds = 1500f }, placeAfter: 1300f);
            Safe(o);
            Assert.That(o.WorstPlace, Is.LessThan(Kept), o.ToString());
        }

        [Test]
        public void BeatingUpwindNobodyComesNear()
        {
            // Close-hauled at 50 degrees, tacking every four minutes.
            var o = Sail(new Voyage { StartHeading = 50f, Heading = t => ((int)t / 240) % 2 == 0 ? 50f : 310f, Seconds = 1500f, TraceFrom = 236f, TraceTo = 290f });
            Safe(o);
        }

        [Test]
        public void TheyAreInLineBeforeTheShoal()
        {
            // A shoal 300 m wide across the flagship's way, 2 km on, which she passes close by on its north side.
            var o = Sail(new Voyage { Shoal = new Shoal { X0 = 2000f, X1 = 2300f, Z0 = -1000f, Z1 = -40f }, Seconds = 1200f });
            Assert.That(o.FoldedEver, Is.True);
            Assert.That(o.InShoal, Is.False, o.ToString());
            Safe(o);
        }

        [Test]
        public void ASlowShipInTheFirstPlaceIsKeptClearOf()
        {
            var o = Sail(new Voyage { Shares = new[] { 0.6f }, Seconds = 900f });
            Safe(o);
        }

        [TestCase(1)]
        [TestCase(3)]
        public void BoardingAFollowerMakesHerTheLeader(int place)
        {
            var o = Sail(new Voyage { BoardAt = 300f, Board = place, Seconds = 1500f }, placeAfter: 1400f);
            Safe(o);
            Assert.That(o.WorstPlace, Is.LessThan(Kept), o.ToString());
        }

        [Test]
        public void TimeMadeUpAllAtOnceKeepsThemInPlace()
        {
            var o = Sail(new Voyage { Stall = 30, Seconds = 1200f });
            Safe(o);
            Assert.That(o.WorstPlace, Is.LessThan(2f * Kept), o.ToString());
        }

        [TestCase(FlotillaFormation.Line)]
        [TestCase(FlotillaFormation.Wedge)]
        public void BothShapesComeThroughTurnsAndABeat(FlotillaFormation formation)
        {
            var o = Sail(new Voyage
            {
                Formation = formation, StartHeading = 90f, Seconds = 2400f,
                Heading = t => t < 400f ? 90f : t < 800f ? 160f : t < 1200f ? 50f : t < 1500f ? 310f : t < 1800f ? 50f : 270f,
                TraceFrom = 1195f, TraceTo = 1265f,
            });
            Safe(o);
        }
    }
}
