using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// How deckhands get between the boat and the shore: a spot on deck (<see cref="BoatAnchorLocal"/>) and a spot ashore
    /// (<see cref="DockWorld"/>) they jump between. Moored, that's the mooring rope and its dock post. Anchored off a port
    /// with no dock to moor at, it's the edge of the deck facing the shore and the nearest walkable point with a way to
    /// the trader (<see cref="ShoreNavMesh.TryFindLanding"/>).
    /// </summary>
    internal sealed class ShoreRoute
    {
        // Anchored, the boat (its middle, not the deck edge) may be no further than this from where the deckhands land.
        // 25 m flickered in and out as an anchored boat swung on its cable off a beach it couldn't get closer to.
        private const float MaxLandingDistance = 40f;
        // How far along the deck, from the middle towards the landing, to look for its edge.
        private const float DeckSearchDistance = 14f;
        private const float DeckSearchStep = 0.5f;
        private static readonly float[] DeckSearchHeights = { 0.5f, 1.5f, 2.5f, 3.5f };
        private const float NoticeCooldown = 10f;

        private static float _nextNoticeTime;

        private Transform _boat;
        private GPButtonDockMooring _dock;
        private Transform _landingFrame;
        private Vector3 _landingOffset;

        internal Vector3 BoatAnchorLocal { get; private set; }
        internal Vector3 BoatAnchorWorld => _boat ? _boat.TransformPoint(BoatAnchorLocal) : BoatAnchorLocal;
        internal Vector3 DockWorld => _dock
            ? _dock.transform.position
            : (_landingFrame ? _landingFrame.position : Vector3.zero) + _landingOffset;
        internal string Label { get; private set; }
        internal bool IsAnchored => !_dock;

        /// <summary>
        /// The way ashore for the active boat: its mooring when moored, otherwise a landing when anchored. When anchored
        /// with no way ashore, <paramref name="speaker"/> (the crewman who wanted to go) says why (fail.shore); with
        /// nobody to say it, or nobody heard, the banner shows.
        /// </summary>
        internal static bool TryFind(Vector3 fromWorld, out ShoreRoute route, Crewman speaker = null) =>
            TryFind(fromWorld, out route, speaker, forLeave: false, quiet: false);

        /// <summary>
        /// As <see cref="TryFind(Vector3, out ShoreRoute, Crewman)"/>; <paramref name="forLeave"/>: any ground the crew
        /// can land on will do, trader or not (shore leave); <paramref name="quiet"/>: nobody says why not (the
        /// command wheel asking whether to offer leave).
        /// </summary>
        internal static bool TryFind(Vector3 fromWorld, out ShoreRoute route, Crewman speaker, bool forLeave, bool quiet)
        {
            route = null;
            if (MooringLocator.TryFindActiveRoute(fromWorld, out var mooring))
            {
                route = new ShoreRoute
                {
                    _boat = CrewBoatContextResolver.GetActiveWorldBoat(),
                    _dock = mooring.Dock.Mooring,
                    BoatAnchorLocal = mooring.BoatAnchorLocal,
                    Label = "mooring '" + mooring.Dock.Mooring.name + "'"
                };
                return true;
            }

            if (!MooringLocator.IsCurrentBoatAnchoredFast())
                return false;

            string problem = TryFindAnchored(out route, out string why, forLeave);
            if (problem == null)
                return true;
            if (quiet)
                return false;

            if (Time.unscaledTime >= _nextNoticeTime)
            {
                _nextNoticeTime = Time.unscaledTime + NoticeCooldown;
                if (speaker != null)
                    CrewAnnounce.Say(speaker, "fail.shore", new Core.LineContext().Set("reason", why), problem);
                else
                    CrewAnnounce.Banner(problem);
            }
            return false;
        }

        /// <summary>Whether the boat is held in place (moored or anchored), so deckhands can work ashore.</summary>
        internal static bool IsBoatHeld()
        {
            return MooringLocator.IsCurrentBoatMooredFast() || MooringLocator.IsCurrentBoatAnchoredFast();
        }

        /// <summary>
        /// Where trade reaches from (docs/flotilla/trading-anchorage.md): at anchor, the anchor, which stays put however she
        /// swings; otherwise <paramref name="boatWorld"/>. Every ship, the player's too.
        /// </summary>
        internal static Vector3 HeldAt(Vector3 boatWorld)
        {
            if (MooringLocator.IsCurrentBoatMooredFast() || !MooringLocator.TryGetCurrentAnchor(out var anchor))
                return boatWorld;
            Vector3 at = anchor.transform.position;
            return new Vector3(at.x, boatWorld.y, at.z);
        }

        // The problem as the banner says it, or null; <paramref name="why"/> for the crew's line: no_trader, surveying,
        // too_far, no_exit.
        private static string TryFindAnchored(out ShoreRoute route, out string why, bool forLeave)
        {
            route = null;
            why = null;
            var context = CrewBoatContextResolver.Resolve();
            PortDude dude = null;
            if (context == null || (!SupercargoTradeService.TryFindNearestPortDude(out dude) && !forLeave))
            {
                why = "no_trader";
                return "No trader within reach of the boat";
            }

            if (!ShoreNavMesh.IsReady)
            {
                why = "surveying";
                return "The crew are still looking over the shore";
            }

            // On leave, any ground will do: the trader's landing if there is one, else the nearest ground.
            // Reached from the anchor, not the hull, so the landing doesn't come and go as she swings.
            Transform boat = context.WorldBoat;
            Vector3 from = HeldAt(boat.position);
            Vector3 landing = Vector3.zero;
            bool landed = dude && ShoreNavMesh.TryFindLanding(from, dude.transform.position, MaxLandingDistance, out landing);
            if (!landed && forLeave)
                landed = ShoreNavMesh.TryFindGroundNear(from, MaxLandingDistance, out landing);
            if (!landed)
            {
                why = "too_far";
                return "Anchored too far from shore for the crew to land";
            }

            if (!TryFindDeckEdge(boat, landing, out var edgeLocal))
            {
                why = "no_exit";
                return "The crew can't find a way off the deck";
            }

            route = new ShoreRoute
            {
                _boat = boat,
                _landingFrame = ShoreNavMesh.Frame,
                _landingOffset = landing - ShoreNavMesh.Frame.position,
                BoatAnchorLocal = edgeLocal,
                Label = dude && dude.GetPort() ? "landing near " + dude.GetPort().GetPortName() : "landing ashore"
            };
            CrewDebugLog.Debug("ShoreNav", "Anchored landing " + Vector3.Distance(boat.TransformPoint(edgeLocal), landing).ToString("0.0")
                + "m from the deck edge at " + edgeLocal);
            return null;
        }

        // The furthest point along the deck towards the landing that's on the crew's deck NavMesh.
        private static bool TryFindDeckEdge(Transform boat, Vector3 landingWorld, out Vector3 edgeLocal)
        {
            edgeLocal = Vector3.zero;
            var navigation = CrewNavigationCoordinator.Instance;
            Vector3 local = boat.InverseTransformPoint(landingWorld);
            Vector3 direction = new Vector3(local.x, 0f, local.z);
            direction = direction.sqrMagnitude > 0.01f ? direction.normalized : Vector3.forward;

            for (float distance = DeckSearchDistance; distance >= 0f; distance -= DeckSearchStep)
            {
                foreach (float height in DeckSearchHeights)
                {
                    Vector3 candidate = direction * distance + Vector3.up * height;
                    if (!navigation.TryProjectLocalToNavMeshQuiet(candidate, 0.9f, out var projected))
                        continue;

                    Vector3 offset = projected - candidate;
                    offset.y = 0f;
                    if (offset.sqrMagnitude > 0.36f)
                        continue;

                    edgeLocal = projected;
                    return true;
                }
            }
            return false;
        }
    }
}
