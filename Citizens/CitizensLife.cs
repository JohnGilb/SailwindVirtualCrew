using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    // What the port's people do: choose a place, walk there, do what it's for, talk, and notice the Captain.
    internal static partial class Citizens
    {
        private const float WalkPace = 1.25f;
        // Faster than this is a jog or a run; over the last stretch they slow to a walk.
        private const float FastestWalk = 1.5f;
        private const float TurnRate = 280f;
        // Between a carrier's middle and the near side of a crate on the ground (CitizenBody holds it there when stooped).
        private const float CrateReach = 0.30f;
        private const float StoopSeconds = 1.7f;
        private const float PersonalSpace = 1.2f;
        private const float HailRange = 4.5f;
        private const float RemarkRange = 8f;
        private const float GreetingRange = 3.2f;
        private const float PartnerRange = 35f;
        // On the waterfront, those this near the player are the ones drawn to the crates.
        private const float QuayRange = 45f;

        private static float _nextMeeting, _nextRemarkCheck, _nextRemark;
        private static int _planTurn;

        /// <summary>Greetings between citizens and remarks about the player, since this port's people came out.</summary>
        internal static int Hails { get; private set; }
        internal static int RemarksMade { get; private set; }
        /// <summary>Harness: remarks come as soon as someone can make one.</summary>
        internal static bool EagerRemarks { get; set; }

        private static void ArriveLife()
        {
            Hails = RemarksMade = 0;
            _nextMeeting = _nextRemarkCheck = 0f;
            _nextRemark = PlayClock.Now + 12f;
        }

        private static void TickLife(float dt)
        {
            LookWhere();
            for (int i = 0; i < _out.Count; i++)
                TickCitizen(_out[i], dt);
            PlanNext();
            float now = PlayClock.Now;
            if (now >= _nextMeeting)
            {
                _nextMeeting = now + 0.4f;
                Meetings(now);
            }
            if (now >= _nextRemarkCheck)
            {
                _nextRemarkCheck = now + 0.5f;
                NoticePlayer(now);
            }
        }

        // ---------------------------------------------------------------- planning

        // One citizen a frame decides what to do next: a place from the list and one path to it.
        private static void PlanNext()
        {
            if (!ShoreNavMesh.CoversTown(_dude))
                return;
            for (int i = 0; i < _out.Count; i++)
            {
                _planTurn = (_planTurn + 1) % _out.Count;
                var c = _out[_planTurn];
                if (c.Doing != Citizen.Step.Idle || PlayClock.Now < c.Until)
                    continue;
                if (!Plan(c))
                    c.Until = PlayClock.Now + Random(1.5f, 4f);
                return;
            }
        }

        private static bool Plan(Citizen c)
        {
            Part(c);
            Let(c);
            if (c.Crate != null)
                return PlanSetDown(c);

            var stalls = _spots.Stalls.Where(s => ShoreLeaveSpots.IsOpen(s.Shop) && IsFree(c, s)).ToList();
            var seats = _spots.Seats.Where(s => IsFree(c, s)).ToList();
            var crates = _crates.Where(k => k.At != null && k.Wanted == null).ToList();
            var partners = _out.Where(o => o != c && CanChat(o) && (o.Position - c.Position).sqrMagnitude < PartnerRange * PartnerRange).ToList();
            var town = new CitizenTown
            {
                OpenStalls = stalls.Count,
                Taverns = _spots.Taverns.Count,
                FreeSeats = seats.Count,
                WaitingCrates = _spots.CrateSpots.Any(s => s.TakenBy == null) ? crates.Count : 0,
                FreePartners = partners.Count,
                Hour = Hour,
                Waterfront = c.Distance < QuayRange ? _waterfront : 0f,
            };
            switch (CitizenRules.Choose(_random.NextDouble(), town, c.LastActivity))
            {
                case CitizenActivity.Shop:
                    return Go(c, Nearish(c, stalls));
                case CitizenActivity.Sit:
                    return Go(c, Nearish(c, seats));
                case CitizenActivity.Tavern:
                    return Go(c, _spots.TavernPlace(c));
                case CitizenActivity.Haul:
                    var crate = c.Distance < QuayRange ? ForPlayer(crates, k => k.At.Stand) : crates[_random.Next(crates.Count)];
                    if (!WalkTo(c, crate.At.Stand, null, CrateReach + crate.Half.z))
                        return false;
                    crate.Wanted = c;
                    c.Activity = CitizenActivity.Haul;
                    return true;
                case CitizenActivity.Chat:
                    var other = partners[_random.Next(partners.Count)];
                    if (!WalkTo(c, other.Position, null, 1.15f))
                        return false;
                    c.Activity = CitizenActivity.Chat;
                    c.Partner = other;
                    c.Leads = true;
                    other.Partner = c;
                    other.Leads = false;
                    other.Until = PlayClock.Now + 60f;   // waits for them
                    return true;
                default:
                    return Go(c, FreeCorner(c));
            }
        }

        // Those standing or sitting about, with nobody to talk to.
        private static bool CanChat(Citizen o) =>
            o.Partner == null && o.Crate == null && o.Doing == Citizen.Step.Busy && o.Until > PlayClock.Now
            && (o.Activity == CitizenActivity.Stroll || o.Activity == CitizenActivity.Sit);

        // The nearer of two free street corners. Tries some at random: a crowded town has hundreds.
        private static CitizenSpot FreeCorner(Citizen c)
        {
            var free = new List<CitizenSpot>(2);
            for (int i = 0; i < 16 && free.Count < 2 && _spots.Strolls.Count > 0; i++)
            {
                var spot = _spots.Strolls[_random.Next(_spots.Strolls.Count)];
                if (!free.Contains(spot) && IsFree(c, spot))
                    free.Add(spot);
            }
            return Nearish(c, free);
        }

        // One of the places at random, the nearer of two.
        private static CitizenSpot Nearish(Citizen c, List<CitizenSpot> spots)
        {
            if (spots.Count == 0)
                return null;
            var a = spots[_random.Next(spots.Count)];
            var b = spots[_random.Next(spots.Count)];
            float da = (a.Stand - c.Position).sqrMagnitude, db = (b.Stand - c.Position).sqrMagnitude;
            if (da < 9f) return b;
            return db < 9f || da <= db ? a : b;
        }

        private static bool Go(Citizen c, CitizenSpot spot)
        {
            if (spot == null || !WalkTo(c, spot.Reach, spot.WayIn, 0f))
                return false;
            if (spot.WayIn != null)
                c.Path.Add(spot.Stand);
            Take(c, spot);
            c.Activity = spot.Activity;
            return true;
        }

        private static bool PlanSetDown(Citizen c)
        {
            var free = _spots.CrateSpots.Where(s => s.TakenBy == null).ToList();
            var away = free.Where(s => (s.Stand - c.Position).sqrMagnitude > 64f).ToList();
            if (away.Count > 0)
                free = away;
            if (free.Count == 0)
                return false;
            var spot = ForPlayer(free, s => s.Stand);
            if (!WalkTo(c, spot.Stand, null, CrateReach + c.Crate.Half.z))
                return false;
            Take(c, spot);
            c.Activity = CitizenActivity.Haul;
            return true;
        }

        // The way there: back out of wherever they are, along the NavMesh, then straight in. Stops short by stopShort.
        private static bool WalkTo(Citizen c, Vector3 to, List<Vector3> wayIn, float stopShort)
        {
            var path = new List<Vector3> { c.Position };
            Vector3 from = c.Position;
            if (c.WayOut != null)
            {
                for (int i = c.WayOut.Count - 1; i >= 0; i--)
                    path.Add(c.WayOut[i]);
                from = c.WayOut[0];
            }
            if (!ShoreNavMesh.TryBuildWalk(_spots.World(from), _spots.World(to), 0f, out var walk))
                return false;
            for (int i = 1; i < walk.Count; i++)
                path.Add(_spots.Local(walk[i]));
            if (stopShort > 0f)
                Shorten(path, stopShort);
            c.FirstStraight = path.Count;
            if (wayIn != null)
                for (int i = 1; i < wayIn.Count; i++)
                    path.Add(wayIn[i]);
            c.Path = path;
            c.Next = 1;
            c.Doing = Citizen.Step.Walking;
            c.WayOut = null;
            c.BlockedFor = 0f;
            c.Body.Sitting = c.Body.Browsing = c.Body.Talking = false;
            c.Body.Sip = 0f;
            return true;
        }

        private static void Shorten(List<Vector3> path, float by)
        {
            while (path.Count > 1)
            {
                Vector3 last = path[path.Count - 1], before = path[path.Count - 2];
                float length = (last - before).magnitude;
                if (length > by || path.Count == 2)
                {
                    path[path.Count - 1] = Vector3.MoveTowards(last, before, by);
                    return;
                }
                by -= length;
                path.RemoveAt(path.Count - 1);
            }
        }

        private static void Take(Citizen c, CitizenSpot spot)
        {
            c.Spot = spot;
            spot.TakenBy = c;
            c.Activity = spot.Activity;
        }

        private static void Let(Citizen c)
        {
            if (c.Spot != null && c.Spot.TakenBy == c)
                c.Spot.TakenBy = null;
            c.Spot = null;
        }

        private static bool IsFree(Citizen c, CitizenSpot spot)
        {
            if (spot.TakenBy != null && spot.TakenBy != c)
                return false;
            foreach (var o in _out)
                if (o != c && o.Doing != Citizen.Step.Walking && (o.Position - spot.Stand).sqrMagnitude < 0.64f)
                    return false;
            // By place too: a stool in the tavern can be a seat of the town's as well.
            Vector3 world = _spots.World(spot.Stand);
            return !IsTaken(c, world, 0.7f) && ShoreLeaveSpots.IsFreeOfCrew(world, 0.9f);
        }

        // The end of a talk, or of waiting for one: both are free of each other.
        private static void Part(Citizen c)
        {
            var other = c.Partner;
            c.Partner = null;
            if (other == null || other.Partner != c)
                return;
            other.Partner = null;
            if (other.Doing == Citizen.Step.Busy)
                other.Until = PlayClock.Now + Random(2f, 8f);
        }

        // ---------------------------------------------------------------- being there

        // Arrived: what they came for begins.
        private static void Settle(Citizen c)
        {
            float now = PlayClock.Now;
            var body = c.Body;
            c.Doing = Citizen.Step.Busy;
            c.Path = null;
            body.Speed = 0f;
            switch (c.Activity)
            {
                case CitizenActivity.Shop:
                    body.Browsing = true;
                    c.Until = now + Random(14f, 38f);
                    break;
                case CitizenActivity.Tavern:
                    GiveDrink(c);
                    c.Until = now + Random(40f, 100f);
                    break;
                case CitizenActivity.Sit:
                    c.Until = now + Random(30f, 80f);
                    break;
                case CitizenActivity.Haul:
                    c.Doing = Citizen.Step.Lifting;
                    c.SettingDown = c.Crate != null;
                    c.Handed = false;
                    c.Until = now + StoopSeconds;
                    break;
                case CitizenActivity.Chat:
                    if (c.Partner == null)
                    {
                        Finish(c);
                        return;
                    }
                    c.Until = c.Partner.Until = now + Random(14f, 35f);
                    c.NextWord = now + 0.6f;
                    c.Answering = null;
                    break;
                default:
                    c.Until = now + Random(5f, 22f);
                    break;
            }
            if (c.Spot != null && c.Spot.Seated)
            {
                body.Sitting = true;
                body.SeatHeight = c.Spot.SeatHeight;
            }
        }

        private static void Finish(Citizen c)
        {
            if (c.Activity == CitizenActivity.Tavern)
                c.Body.DropItem();
            if (c.Activity != CitizenActivity.None)
                c.LastActivity = c.Activity;
            c.Doing = c.Enlisted ? Citizen.Step.Hired : Citizen.Step.Idle;
            c.Until = 0f;
        }

        private static void GiveDrink(Citizen c)
        {
            var drink = CitizenProps.Copy(ShoreLeaveSpots.DrinkPrefabFor(c.Spot.Shop, _random), _root.transform, "drink", out var bounds);
            // Casks behind the bar aren't drunk from: a mug then.
            if (drink && (bounds.size.y > 0.6f || Mathf.Max(bounds.size.x, bounds.size.z) > 0.35f))
            {
                Object.Destroy(drink.gameObject);
                drink = CitizenProps.Copy(CrewTemporaryItems.FindCupPrefab(), _root.transform, "drink", out bounds);
            }
            if (drink)
                c.Body.HoldItem(drink, bounds.center);
        }

        private static void TickCitizen(Citizen c, float dt)
        {
            if (c.Doing == Citizen.Step.Hired && c.Body.Root && c.Body.Root.parent != _root.transform)
            {
                // At work: the job moves and poses them; here only where that is.
                SetPlace(c, c.Body.Root.position, c.Body.Root.rotation);
                c.Distance = Vector3.Distance(c.Position, _player);
                c.Unposed = 0f;
                c.Ahead = c.Hidden = false;
                c.Body.Show(true, true);
                return;
            }
            if (!c.Body.Root)
                return;   // the boat went with them aboard; Dockhands clears them away
            c.Distance = Vector3.Distance(c.Position, _player);
            switch (c.Doing)
            {
                case Citizen.Step.Walking: Walk(c, dt); break;
                case Citizen.Step.Busy: Be(c, dt); break;
                case Citizen.Step.Lifting: Lift(c); break;
            }
            Place(c, dt);
        }

        private static void Walk(Citizen c, float dt)
        {
            Vector3 target = c.Path[c.Next];
            Vector3 way = target - c.Position;
            Vector3 heading = Flat(way);
            float usual = (c.Hauling ? (float)CitizenRules.HaulPace(c.Gait, c.Crate != null) : WalkPace) * c.Pace;
            if (usual > FastestWalk && c.Next == c.Path.Count - 1)
                usual = Mathf.Min(usual, 0.9f + way.magnitude * 1.3f);
            float pace = usual * GiveWay(c, heading, usual, dt);
            c.Body.Speed = pace;
            c.Body.Running = pace <= FastestWalk ? 0f : c.Gait == CitizenGait.Run ? 1f : 0.5f;
            if (pace > 0f)
            {
                c.Body.LookAt = null;
                if (heading.sqrMagnitude > 1e-4f)
                    c.Yaw = Mathf.MoveTowardsAngle(c.Yaw, Mathf.Atan2(heading.x, heading.z) * Mathf.Rad2Deg, TurnRate * dt);
            }

            float length = way.magnitude, step = pace * dt;
            if (step < length)
            {
                c.Position += way / length * step;
                return;
            }
            c.Position = target;
            if (++c.Next < c.Path.Count)
            {
                // The NavMesh floats a little off the ground; put the next point on it.
                if (c.Next < c.FirstStraight && c.Distance < HalfDetail && ShoreLeaveSpots.TryGround(_spots.World(c.Path[c.Next]), out var ground))
                {
                    Vector3 p = c.Path[c.Next];
                    p.y = _spots.Local(ground).y;
                    c.Path[c.Next] = p;
                }
                return;
            }
            c.AsideWanted = 0f;
            c.WayOut = c.Spot?.WayIn;
            Settle(c);
        }

        // People keep right of each other, and stop for the Captain. Returns the share of their pace they keep.
        private static float GiveWay(Citizen c, Vector3 heading, float usual, float dt)
        {
            c.AsideWanted = 0f;
            if (c.Distance > HalfDetail || heading.sqrMagnitude < 1e-4f)
                return 1f;
            heading.Normalize();
            // People move a hand's breadth between looks; everyone against everyone each frame is thousands of pairs.
            float now = PlayClock.Now;
            if (now >= c.NextLookAhead || c.NextLookAhead > now + 1f)
            {
                c.ShareForOthers = MindOthers(c, heading, usual);
                c.AsideForOthers = c.AsideWanted;
                c.NextLookAhead = now + (c.Ahead ? Random(0.08f, 0.12f) : Random(0.25f, 0.35f));
            }
            c.AsideWanted = c.AsideForOthers;
            return MindCaptain(c, heading, usual, c.ShareForOthers, dt);
        }

        private static float MindOthers(Citizen c, Vector3 heading, float usual)
        {
            float share = 1f;
            bool offStreet = c.Next >= c.FirstStraight || c.Next <= 1;
            foreach (var o in _out)
            {
                if (o == c || o == c.Partner)
                    continue;
                Vector3 to = Flat(o.Position - c.Position);
                float d = to.magnitude;
                if (d > 2.4f || d < 0.01f || Mathf.Abs(o.Position.y - c.Position.y) > 1.5f || Vector3.Dot(to / d, heading) < 0.6f)
                    continue;
                bool sameWay = o.Doing == Citizen.Step.Walking && Vector3.Dot(Forward(o), heading) > 0.3f;
                // Those in a hurry go round whoever walks ahead of them.
                if (sameWay && usual > FastestWalk && usual > o.Body.Speed + 0.3f && !offStreet)
                {
                    c.AsideWanted = 0.6f;
                    share = Mathf.Min(share, d < 1.1f ? 0.75f : 1f);
                }
                else if (sameWay && d < 1.1f)
                    share = Mathf.Min(share, 0.45f);
                else if (!sameWay && !offStreet)
                    c.AsideWanted = 0.42f;
            }
            return share;
        }

        private static float MindCaptain(Citizen c, Vector3 heading, float usual, float share, float dt)
        {
            Vector3 toPlayer = Flat(_player - c.Position);
            float p = toPlayer.magnitude;
            bool inTheWay = p < PersonalSpace + 0.35f * Mathf.Max(0f, usual - WalkPace) && p > 0.01f && Mathf.Abs(_player.y - c.Position.y - 1.5f) < 1.5f && Vector3.Dot(toPlayer / p, heading) > 0.35f;
            if (!inTheWay)
            {
                c.BlockedFor = 0f;
                return share;
            }
            float before = c.BlockedFor;
            c.BlockedFor += dt;
            c.Body.LookAt = _camera.transform.position;
            if (before < 1f && c.BlockedFor >= 1f)
                _speech.Say(c, "citizen.pardon", CitizenGossip.Facts(_dude), c.Distance);
            if (c.BlockedFor < 3f)
                return 0f;
            // They've waited long enough: round the Captain.
            c.AsideWanted = 0.6f;
            return 0.7f;
        }

        private static void Be(Citizen c, float dt)
        {
            float now = PlayClock.Now;
            var body = c.Body;
            body.Speed = 0f;
            var other = c.Partner;
            bool chatting = other != null && other.Doing == Citizen.Step.Busy && (c.Leads ? c : other).Activity == CitizenActivity.Chat;
            Vector3 toward = chatting && !body.Sitting ? other.Position : c.Spot != null ? c.Spot.LookAt : c.Position + Forward(c);
            c.Yaw = Mathf.MoveTowardsAngle(c.Yaw, YawTo(c.Position, toward, c.Yaw), TurnRate * 0.7f * dt);

            if (now < c.WatchPlayerUntil)
                body.LookAt = _camera.transform.position;
            else if (chatting)
                body.LookAt = other.Body.Mouth;
            else
                body.LookAt = null;

            bool speaking = _speech.IsSpeaking(c);
            if (c.Activity == CitizenActivity.Tavern)
            {
                // A sip every so often.
                float beat = Mathf.Repeat(now + c.Pace * 97f, 11f);
                body.Sip = beat > 8.6f && beat < 10.4f && !speaking ? 1f : 0f;
            }
            // Out of earshot they take turns with their hands alone.
            body.Talking = speaking || chatting && c.Distance > CitizenSpeech.Earshot
                && Mathf.Repeat(now * 0.23f + (c.Leads ? 0f : 0.5f), 1f) < 0.45f;
            if (chatting && c.Leads)
                Converse(c, other, now);
            if (now >= c.Until && !speaking)
                Finish(c);
        }

        // The one who came over opens; each answers the other until there's nothing more to say, then something new.
        private static void Converse(Citizen c, Citizen other, float now)
        {
            if (now < c.NextWord)
                return;
            if (_speech.IsSpeaking(c) || _speech.IsSpeaking(other))
            {
                c.NextWord = now + 0.3f;
                return;
            }
            bool leader = c.Answering == null || c.Answering[0] == 'b';
            var speaker = leader ? c : other;
            var ctx = CitizenGossip.Facts(_dude).Set("target", (leader ? other : c).Name);
            var line = c.Answering == null
                ? _speech.Say(speaker, "citizen.talk", ctx, speaker.Distance)
                : _speech.Say(speaker, "citizen.talk.reply", ctx.Set("answers", c.Answering.Substring(1)), speaker.Distance);
            string id = line?.Entry.Id;
            c.Answering = id != null ? (leader ? "a" : "b") + id : null;
            c.NextWord = now + (line == null ? 2f : id != null ? 0.5f : Random(4f, 8f));
        }

        private static void Lift(Citizen c)
        {
            float t = 1f - (c.Until - PlayClock.Now) / StoopSeconds;
            var body = c.Body;
            body.Speed = 0f;
            body.LookAt = null;
            body.Stoop = t < 0.5f ? Mathf.SmoothStep(0f, 1f, t * 2.8f) : Mathf.SmoothStep(1f, 0f, (t - 0.55f) * 2.4f);
            if (t >= 0.5f && !c.Handed)
            {
                c.Handed = true;
                if (c.SettingDown) SetDown(c);
                else PickUp(c);
            }
            if (t >= 1f)
            {
                body.Stoop = 0f;
                Finish(c);
            }
        }

        private static void PickUp(Citizen c)
        {
            var crate = _crates.FirstOrDefault(k => k.Wanted == c);
            if (crate == null || !crate.Object)
                return;
            crate.Wanted = null;
            if (crate.At != null && crate.At.TakenBy == crate)
                crate.At.TakenBy = null;
            crate.At = null;
            c.Crate = crate;
            c.Body.HoldCrate(crate.Object, crate.Half);
        }

        private static void SetDown(Citizen c)
        {
            var crate = c.Crate;
            c.Crate = null;
            c.Body.ReleaseCrate();
            crate.Object.SetParent(_root.transform, true);
            crate.Object.localScale = Vector3.one;
            Vector3 p = crate.Object.localPosition;
            if (ShoreLeaveSpots.TryGround(_spots.World(new Vector3(p.x, c.Position.y, p.z)), out var ground))
                p.y = _spots.Local(ground).y + crate.Half.y;
            crate.Object.localPosition = p;
            crate.Object.localRotation = Quaternion.Euler(0f, crate.Object.localEulerAngles.y, 0f);
            crate.At = c.Spot;
            crate.At.TakenBy = crate;
            c.Spot = null;
        }

        // ---------------------------------------------------------------- where the body is, and how often it is posed

        private static void Place(Citizen c, float dt)
        {
            var body = c.Body;
            c.Aside = Mathf.MoveTowards(c.Aside, c.AsideWanted, dt * 0.9f);
            c.Unposed += dt;
            body.Waving = PlayClock.Now < c.WaveUntil;

            // Half the town stands or sits; moving a body costs its seventeen bones.
            Quaternion facing = Quaternion.Euler(0f, c.Yaw, 0f);
            Vector3 at = c.Position + (c.Aside != 0f ? facing * new Vector3(c.Aside, 0f, 0f) : Vector3.zero);
            if ((body.Root.localPosition - at).sqrMagnitude > 1e-8f || Mathf.Abs(Quaternion.Dot(body.Root.localRotation, facing)) < 0.9999999f)
            {
                body.Root.localPosition = at;
                body.Root.localRotation = facing;
            }
            LookFor(c);
            body.Show(!c.Hidden, c.Distance < ShadowRange);
            if (c.Unposed < PoseEvery(c))
                return;
            body.Tick(c.Unposed);
            c.Unposed = 0f;
        }

        // Whether the Captain faces them, and then whether a building stands between.
        private static void LookFor(Citizen c)
        {
            c.Ahead = IsAhead(c);
            float now = PlayClock.Now;
            if (!c.Ahead || c.Distance < NeverHidden)
            {
                c.Hidden = false;
                c.NextSight = 0f;
            }
            else if (now >= c.NextSight || c.NextSight > now + 1f)
            {
                c.Hidden = BehindScenery(_camera.transform.position, c.Position + Origin);
                // They must be drawn again before they come round the corner; going out of sight can wait.
                c.NextSight = now + (c.Hidden ? Random(0.03f, 0.06f) : Random(0.3f, 0.5f));
            }
        }

        // Nobody sees how those behind the Captain or behind a house move, so they aren't posed at all until they may come
        // into view. They are then posed first: what counts as facing them is wider than the view.
        private static float PoseEvery(Citizen c)
        {
            bool seen = c.Ahead && !c.Hidden;
            if (c.Doing == Citizen.Step.Lifting)
                return seen ? 0f : CrewNavigationCoordinator.UnseenPoseSeconds;   // a crate changes hands
            if (!seen)
                return c.Body.Visible ? ShadowPoseSeconds : float.MaxValue;
            return c.Distance < FullDetail ? 0f : c.Distance < HalfDetail ? 0.033f : 0.066f;
        }

        // Only their shadow is drawn.
        private const float ShadowPoseSeconds = 0.2f;
        // Nearer than this they count as in view whatever stands between: a collider's edge isn't quite the wall's.
        private const float NeverHidden = 10f;
        private const float BesideRange = 3f;
        private static Vector3 _facing;
        private static float _facingDot;

        // Which way the Captain faces, and how far to the side still counts: past the corner of the view, with some to spare.
        private static void LookWhere()
        {
            _facing = _camera.transform.forward;
            float tall = Mathf.Tan(_camera.fieldOfView * 0.5f * Mathf.Deg2Rad), wide = tall * _camera.aspect;
            _facingDot = Mathf.Cos(Mathf.Min(Mathf.Atan(Mathf.Sqrt(tall * tall + wide * wide)) + 12f * Mathf.Deg2Rad, Mathf.PI));
        }

        private static bool IsAhead(Citizen c)
        {
            if (c.Distance < BesideRange)
                return true;
            Vector3 to = c.Position - _player;
            to.y += 1f;
            return Vector3.Dot(to, _facing) > _facingDot * to.magnitude;
        }

        // Head, knees and a step to either side, all out of sight.
        private static bool BehindScenery(Vector3 eye, Vector3 feet)
        {
            Vector3 aside = Vector3.Cross(Vector3.up, feet - eye).normalized * 1.2f, shoulders = feet + Vector3.up * 1.3f;
            return ShoreLeaveSpots.IsBehindBuilding(eye, shoulders + aside) && ShoreLeaveSpots.IsBehindBuilding(eye, shoulders - aside)
                && ShoreLeaveSpots.IsBehindBuilding(eye, feet + Vector3.up * 2.2f) && ShoreLeaveSpots.IsBehindBuilding(eye, feet + Vector3.up * 0.5f);
        }

        // ---------------------------------------------------------------- meeting each other, and the Captain

        private static void Meetings(float now)
        {
            for (int i = 0; i < _out.Count; i++)
            {
                var a = _out[i];
                if (a.AnswerHailAt > 0f && now >= a.AnswerHailAt)
                {
                    a.AnswerHailAt = 0f;
                    _speech.Say(a, "citizen.hail.reply", CitizenGossip.Facts(_dude).Set("target", a.HailedBy), a.Distance);
                }
                if (now < a.NextHail || !CanHail(a))
                    continue;
                for (int j = i + 1; j < _out.Count; j++)
                {
                    var b = _out[j];
                    if (now < b.NextHail || !CanHail(b) || a.Doing != Citizen.Step.Walking && b.Doing != Citizen.Step.Walking)
                        continue;
                    Vector3 to = b.Position - a.Position;
                    if (to.sqrMagnitude > HailRange * HailRange || Mathf.Abs(to.y) > 1.5f
                        || Vector3.Dot(Forward(a), Flat(to).normalized) < 0.35f || Vector3.Dot(Forward(b), Flat(to).normalized) > -0.35f)
                        continue;
                    a.NextHail = now + Random(25f, 70f);
                    b.NextHail = now + Random(25f, 70f);
                    if (_random.NextDouble() < 0.4
                        || ShoreLeaveSpots.IsBlocked(_spots.World(a.Position) + Vector3.up * 1.5f, _spots.World(b.Position) + Vector3.up * 1.5f))
                        break;
                    a.WaveUntil = now + 1.5f;
                    b.WaveUntil = now + 2.1f;
                    Hails++;
                    if (_speech.Say(a, "citizen.hail", CitizenGossip.Facts(_dude).Set("target", b.Name), a.Distance) != null)
                    {
                        b.AnswerHailAt = now + 1.2f;
                        b.HailedBy = a.Name;
                    }
                    break;
                }
            }
        }

        private static bool CanHail(Citizen c) =>
            c.Crate == null && c.Partner == null && (c.Doing == Citizen.Step.Walking || c.Doing == Citizen.Step.Busy && c.Activity != CitizenActivity.Shop);

        private static Vector3 Forward(Citizen c) => Quaternion.Euler(0f, c.Yaw, 0f) * Vector3.forward;

        private static readonly string[] Remarks = { "citizen.player.ship", "citizen.player.purse", "citizen.player.reputation", "citizen.player.self" };

        // Now and then someone near says something about the Captain; someone the Captain looks at up close says good day.
        private static void NoticePlayer(float now)
        {
            if (!CitizenSpeech.MayTalk)
                return;
            Citizen met = null, near = null;
            Vector3 gaze = _camera.transform.forward;
            foreach (var c in _out)
            {
                if (c.Distance > RemarkRange || c.Doing == Citizen.Step.Lifting || _speech.IsSpeaking(c))
                    continue;
                float facing = Vector3.Dot((c.Position + Vector3.up * (c.Body.Sitting ? 1f : 1.4f) - _player).normalized, gaze);
                if (facing > 0.94f && now >= c.NextGreeting && c.Partner == null && c.Distance < (met?.Distance ?? GreetingRange))
                    met = c;
                if (facing > 0.2f && now >= c.NextRemark && c.Distance < (near?.Distance ?? RemarkRange))
                    near = c;
            }
            if (met != null && InView(met.Position))
            {
                met.NextGreeting = now + 45f;
                met.NextRemark = Mathf.Max(met.NextRemark, now + 20f);
                met.WatchPlayerUntil = now + 4f;
                string doing = met.Crate != null ? "citizen.carrying" : met.Doing == Citizen.Step.Walking ? null
                    : met.Activity == CitizenActivity.Shop ? "citizen.browsing" : met.Activity == CitizenActivity.Tavern ? "citizen.drinking" : null;
                if (doing == null || _random.NextDouble() < 0.4 || _speech.Say(met, doing, Facts(met), met.Distance) == null)
                    _speech.Say(met, "citizen.greeting", Facts(met), met.Distance);
                return;
            }

            float chattiness = Plugin.ChatterChattiness != null ? Plugin.ChatterChattiness.Value : 1f;
            if (near == null || now < _nextRemark && !EagerRemarks || chattiness <= 0f || !InView(near.Position))
                return;
            if (Remark(near))
                _nextRemark = now + Random(22f, 50f) / Mathf.Max(0.25f, chattiness);
        }

        // What a line to or about the Captain may mention.
        private static LineContext Facts(Citizen c)
        {
            var ctx = CitizenGossip.Facts(_dude);
            if (c.Partner != null)
                ctx.Set("target", c.Partner.Name);
            if (c.Activity == CitizenActivity.Shop && c.Spot != null)
            {
                var goods = ShoreLeaveSpots.Goods(c.Spot.Shop);
                if (goods.Count > 0)
                {
                    var item = goods[_random.Next(goods.Count)];
                    string name = ShoreLeaveSpots.ItemName(item), price = ShoreLeaveSpots.PriceOf(c.Spot.Shop, item);
                    if (!string.IsNullOrEmpty(name)) ctx.Set("item", name);
                    if (!string.IsNullOrEmpty(price)) ctx.Set("price", price);
                }
            }
            return ctx;
        }

        // Something about the Captain: the ship, the purse, the name they've made, the state they're in; whatever fits.
        private static bool Remark(Citizen c)
        {
            var ctx = Facts(c);
            int start = _random.Next(Remarks.Length);
            for (int i = 0; i < Remarks.Length; i++)
            {
                if (_speech.Say(c, Remarks[(start + i) % Remarks.Length], ctx, c.Distance) == null)
                    continue;
                c.NextRemark = PlayClock.Now + 90f;
                c.WatchPlayerUntil = PlayClock.Now + 4.5f;
                RemarksMade++;
                return true;
            }
            return false;
        }
    }
}
