using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.UI
{
    /// <summary>
    /// Immersive orders: hold the command wheel key (CrewHotkeys.CommandWheel; by default the game's Activate button,
    /// right-click) for half a second and a wheel of orders opens
    /// for what the player is looking at: the looked-at sail's halyard and sheets, orders for the looked-at ship of the
    /// flotilla (<see cref="FlotillaGaze"/>), or, looking at nothing in particular, "Take my heading" for the pilot. The cursor is freed and the camera holds still while the wheel is
    /// open; releasing the button on an order gives it, releasing on the centre or pressing Escape gives none. Holding
    /// the cursor on Reports opens a second wheel of the crew's reports.
    ///
    /// Bound to right-click, the button keeps its game meanings: the wheel does not start with an item in hand, with a button, item or
    /// winch under the crosshair (the game's own right-click), or looking at a crewman (right-click hails them).
    /// Contents and geometry are <see cref="CommandWheel"/>; what the cursor picks is <see cref="CommandWheelSession"/>;
    /// drawing is <see cref="CommandWheelOverlay"/>.
    /// </summary>
    internal static class CommandWheelController
    {
        private enum Phase { Idle, Holding, Open }

        /// <summary>How far the view ray looks for a sail (metres).</summary>
        private const float SailRange = 60f;
        private const string Via = "Command Wheel";
        /// <summary>A halyard further out than this counts as a set sail (Furl All Sail is offered).</summary>
        private const float SailSetThreshold = 0.02f;
        /// <summary>Anchor rope further out than this: the anchor is down (Raise Anchor is offered).</summary>
        private const float AnchorDownThreshold = 0.05f;
        /// <summary>Looking at least this far below the horizon (the sine of about 3 degrees) can be looking at the sea.</summary>
        private const float SeaLookMinDown = 0.05f;
        /// <summary>How far the view ray looks for something solid in front of the water (metres).</summary>
        private const float SeaLookRange = 400f;

        private static readonly AccessTools.FieldRef<GoPointer, GoPointerButton> PointedAtButton =
            AccessTools.FieldRefAccess<GoPointer, GoPointerButton>("pointedAtButton");

        private static Phase _phase;
        private static float _pressedAt;
        private static ICommonSailActions _sail;
        /// <summary>The key of the Captain's other ship the wheel is for, or null.</summary>
        private static string _ship;
        private static List<WheelOption> _options = new List<WheelOption>();
        private static CommandWheelSession _session;
        /// <summary>The option captioned now, or null for Cancel; <see cref="_captioned"/> false: none yet.</summary>
        private static WheelOption _captionFor;
        private static bool _captioned;
        /// <summary>Helm heading looked at when the wheel opened: what Take My Heading, Tack and Wear were offered for.</summary>
        private static float? _lookHeading;
        private static bool _freedCursor;
        private static int _escapeFrame = -1;
        private static CommandWheelOverlay _overlay;

        internal static bool IsOpen => _phase == Phase.Open;

        /// <summary>Escape closes the wheel and must not also open the pause menu (StartMenu.LateUpdate).</summary>
        internal static bool SwallowEscape => _phase == Phase.Open || _escapeFrame == Time.frameCount;

        /// <summary>
        /// Harness: the option ids of the wheel in use, clockwise from its first slice, each with its outer slices
        /// ("heading(tack|wear)"), and the sail it is for.
        /// </summary>
        internal static string Describe() =>
            _phase + (_sail != null ? " sail=" + _sail.getSailName() : "") + (_ship != null ? " ship=" + _ship : "") + " ["
            + string.Join(",", (_session?.Current.Options ?? _options).Select(o =>
                o.Id + (o.Outer != null && o.Outer.Count > 0 ? "(" + string.Join("|", o.Outer.Select(x => x.Id).ToArray()) + ")" : "")).ToArray()) + "]";

        /// <summary>Harness: stands in for the mouse (canvas units from the middle of the screen, right and up) and the held button.</summary>
        internal static Vector2? HarnessCursor;
        internal static bool? HarnessHeld;

        internal static void Tick()
        {
            if (Plugin.CommandWheelEnabled != null && !Plugin.CommandWheelEnabled.Value)
            {
                if (_phase != Phase.Idle)
                    Close();
                return;
            }

            switch (_phase)
            {
                case Phase.Idle:
                    if (KeyDown() && CanStart())
                    {
                        _sail = FindLookedAtSail(out float sailDistance);
                        _ship = FlotillaGaze.Find(sailDistance);
                        if (_ship != null)
                            _sail = null;
                        _pressedAt = Time.unscaledTime;
                        _phase = Phase.Holding;
                    }
                    break;

                case Phase.Holding:
                    if (!KeyHeld() || !StillAllowed())
                    {
                        Reset();
                        break;
                    }
                    if (Time.unscaledTime - _pressedAt >= CommandWheel.OpenDelaySeconds)
                        Open();
                    break;

                case Phase.Open:
                    TickOpen();
                    break;
            }
        }

        /// <summary>Teardown (hot reload): give the camera back and remove the wheel.</summary>
        internal static void Shutdown()
        {
            Close();
            _overlay?.Destroy();
            _overlay = null;
        }

        // ------------------------------------------------------------------ phases

        private static bool CanStart()
        {
            if (!StillAllowed() || TextInputHotkeySuppressor.ShouldSuppressFavoriteActionHotkeys || ConversationRules.AnyOpen)
                return false;
            // The orders are for the crew of one of the player's vessels: the one aboard, else the last one they were on
            // (from the dock, a beach or the water too).
            if (!CrewBoatContextResolver.TryGetActiveVessel(out Transform vessel, out _) || vessel == null)
                return false;
            // A key of its own has none of right-click's other meanings to stay out of the way of.
            if (!UsesActivate)
                return true;
            var pointer = NavigatorMapService.PlayerPointer();
            if (pointer == null || pointer.GetHeldItem() != null || PointedAtButton(pointer) != null)
                return false;
            var mgr = VirtualCrewManager.Instance;
            return mgr != null && CrewChats.LookedAt(mgr) == null;
        }

        /// <summary>
        /// The binding is plain right-click (the default): read it as the game's Activate button, as the player's
        /// pointer does, so the wheel and the game's own right-click agree on what was pressed.
        /// </summary>
        private static bool UsesActivate
        {
            get
            {
                var key = Plugin.CommandWheelKey?.Value ?? new KeyboardShortcut(KeyCode.Mouse1);
                return key.MainKey == KeyCode.Mouse1 && !key.Modifiers.Any();
            }
        }

        private static bool KeyDown()
        {
            if (UsesActivate)
                return GameInput.GetKeyDown(InputName.Activate);
            var key = Plugin.CommandWheelKey.Value;
            return key.MainKey != KeyCode.None && key.IsDown();
        }

        /// <summary>Held: the main key alone, so letting go of a modifier first doesn't give the order early.</summary>
        private static bool KeyHeld()
        {
            if (HarnessHeld.HasValue)
                return HarnessHeld.Value;
            if (UsesActivate)
                return GameInput.GetKey(InputName.Activate);
            var key = Plugin.CommandWheelKey.Value;
            return key.MainKey != KeyCode.None && Input.GetKey(key.MainKey);
        }

        private static bool StillAllowed() =>
            GameState.playing && !GameState.currentlyLoading && !GameState.inCursorMenu && !GameState.inBed
            && !GameState.sleeping && !BoatCamera.on && Camera.main != null;

        /// <summary>A sail's orders are shown as pictures of it.</summary>
        private static bool Pictures => Plugin.CommandWheelPicturesEnabled == null || Plugin.CommandWheelPicturesEnabled.Value;

        private static void Open()
        {
            var mgr = VirtualCrewManager.Instance;
            string title = null;
            ICollection<string> currentIds = null;
            List<WheelOption> all;
            if (_sail != null && TryKind(_sail, out var kind))
            {
                bool quarters = !Pictures || !SquareBrace.TrySwing(_sail as DualSheetSail, out float min, out float max) || SailPictures.NineSteps(min, max);
                all = CommandWheel.SailOptions(kind, HalyardSet(_sail), quarters);
                title = _sail.getSailName();
            }
            else if (_ship != null)
            {
                all = CommandWheel.FlotillaOptions(RemoteCargo.Loading(_ship));
                title = mgr.Vessels.DisplayName(_ship);
                currentIds = new[] { CommandWheel.FlotillaOptionId(FlotillaService.OrderOf(_ship)) };
            }
            else
            {
                _sail = null;
                all = CommandWheel.OpenViewOptions(ReadOpenViewState(mgr));
            }
            _options = CommandWheel.Available(all, r => Met(mgr, r));
            if (_sail != null)
            {
                SheetLengths(_sail, out float port, out float starboard);
                var lateen = BreathingLateens.Get(_sail.getRealSail());
                currentIds = CommandWheel.CurrentOptionIds(_options, port, starboard,
                    lateen != null ? lateen.YardPitch : float.NaN, lateen != null ? lateen.SheetEase : float.NaN);
            }
            else if (_ship != null)
                _options = CommandWheel.ArrangeTopToBottom(_options);
            else
            {
                // Open-view orders ask for places (mooring on its own side, furl at the bottom); clashes reflow.
                _options = CommandWheel.Arrange(_options);
                if (_options.Count == 0 && !Met(mgr, WheelRequirement.Pilot))
                    title = "No pilot aboard";
            }

            MouseLook.ToggleMouseLookAndCursor(newState: false);
            _freedCursor = true;
            if (_overlay == null)
                _overlay = new CommandWheelOverlay();
            _session = new CommandWheelSession(_options);
            _overlay.Show(title, _session.Current, currentIds, Pictures ? _sail : null);
            _captioned = false;
            _phase = Phase.Open;
            CrewDebugLog.Debug("CommandWheel", "opened " + Describe());
        }

        private static void TickOpen()
        {
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                _escapeFrame = Time.frameCount;
                Close();
                return;
            }
            // Something else took the cursor back (a loading screen, a game menu closing): stand down quietly.
            if (GameState.currentlyLoading || !GameState.playing || Cursor.lockState == CursorLockMode.Locked)
            {
                Close();
                return;
            }

            Vector2 at = CursorOnCanvas();
            switch (_session.Move(at.x, at.y, Time.unscaledDeltaTime))
            {
                case WheelChange.Opened:
                    _overlay?.Push(_session.Current);
                    _captioned = false;
                    CrewDebugLog.Debug("CommandWheel", "opened " + Describe());
                    break;
                case WheelChange.WentBack:
                    _overlay?.Pop();
                    _captioned = false;
                    break;
            }
            _overlay?.Animate();
            _overlay?.SetHighlight(_session.Slice, _session.Outer);
            var pointed = _session.Pointed;
            if (!_captioned || pointed != _captionFor)
            {
                _captioned = true;
                _captionFor = pointed;
                _overlay?.SetCaption(pointed != null ? pointed.Order : _options.Count == 0 ? "No orders available" : "Cancel");
            }

            if (!KeyHeld())
            {
                WheelOption chosen = _session.Choice;
                var sail = _sail;
                string ship = _ship;
                Close();
                if (chosen != null && ship != null)
                    ExecuteFlotillaOrder(chosen, ship);
                else if (chosen != null)
                    Execute(chosen, sail);
            }
        }

        /// <summary>The cursor from the middle of the screen, right and up, in canvas units.</summary>
        private static Vector2 CursorOnCanvas()
        {
            if (HarnessCursor.HasValue)
                return HarnessCursor.Value;
            float scale = _overlay != null ? _overlay.ScaleFactor : 1f;
            Vector3 mouse = Input.mousePosition;
            return new Vector2((mouse.x - Screen.width * 0.5f) / scale, (mouse.y - Screen.height * 0.5f) / scale);
        }

        private static void Close()
        {
            _overlay?.Hide();
            if (_freedCursor)
            {
                _freedCursor = false;
                // The game's own switch, as its menus use: locks the cursor and gives the camera back.
                if (GameState.inCursorMenu)
                    MouseLook.ToggleMouseLookAndCursor(newState: true);
            }
            Reset();
        }

        private static void Reset()
        {
            _phase = Phase.Idle;
            _sail = null;
            _ship = null;
            _options = new List<WheelOption>();
            _session = null;
            _captionFor = null;
        }

        // ------------------------------------------------------------------ the target

        /// <summary>
        /// The player's sail nearest along the view ray, or null. A set sail is hit through any collider of its own (the
        /// shipyard's trigger colliders on the Ignore Raycast layer), or through its visible parts; its wind shadow box
        /// (loose) counts only when nothing else is hit. A furled sail is hit only through its visible parts: both kinds
        /// of collider keep the size of the set sail. A part whose mesh can be read is hit only on its triangles;
        /// its bounds alone are far too loose for a sparse mesh along a yard
        /// (Breathing Lateens' yard collars: a box the yard's length round a few rings). Unreadable meshes (the game's
        /// own) fall back to their bounds. <paramref name="distance"/> is how far off it was hit, infinite when only its wind
        /// shadow was: anything else looked at comes before that.
        /// </summary>
        private static ICommonSailActions FindLookedAtSail(out float distance)
        {
            distance = float.PositiveInfinity;
            var cam = Camera.main;
            var mgr = VirtualCrewManager.Instance;
            if (cam == null || mgr == null)
                return null;
            return FindSailAlong(new Ray(cam.transform.position, cam.transform.forward), mgr, out distance);
        }

        /// <summary>
        /// <see cref="FindLookedAtSail"/> along any ray (scenario wheel.furled_sail_target). Each rule here answers a
        /// mistake seen in play, so keep them all when changing one:
        /// <list type="bullet">
        /// <item>A furled sail's colliders and hidden cloth don't count, only what is drawn. Furled square sails on the
        /// Swan answered wherever their cloth would hang (player report 2026-12-29).</item>
        /// <item>A set sail's wind shadow box counts only when nothing else is hit. Competing on distance, a
        /// neighbouring jib's box beat the jib looked at.</item>
        /// <item>Cloth is tested on its simulated triangles, never its bounds: <see cref="RayHitsSkinnedMesh"/>.</item>
        /// <item><paramref name="distance"/> stays infinite for a wind shadow hit, so that an owned ship looked at
        /// comes before it (FlotillaGaze).</item>
        /// </list>
        /// </summary>
        internal static ICommonSailActions FindSailAlong(Ray ray, VirtualCrewManager mgr, out float distance)
        {
            distance = float.PositiveInfinity;
            var sails = mgr.AllSails.Where(s => !(s is StowedSail) && s.getRealSail() != null).ToList();
            ICommonSailActions best = null;
            float bestDistance = SailRange;
            // Wind shadow boxes are a fallback only: keep them out of best/bestDistance. Each is a loose box well
            // round the cloth. Where sails overlap (several jibs on one bowsprit) the ray enters a
            // neighbour's box before it reaches the cloth the crosshair is on. When these
            // boxes competed on distance, looking straight at a set Bow Jib picked the furled Bow Short Jib, whose box
            // the ray entered at 1.7 m, ahead of the Bow Jib's cloth at 5.5 m. The tight tests below (trigger
            // colliders, yard meshes, cloth triangles) decide the pick. A box counts only when none of them hits.
            ICommonSailActions shadowBest = null;
            float shadowDistance = SailRange;

            foreach (var hit in Physics.RaycastAll(ray, SailRange, ~0, QueryTriggerInteraction.Collide))
            {
                if (hit.collider == null)
                    continue;
                bool shadow = IsWindShadowBox(hit.collider);
                if (hit.distance >= (shadow ? shadowDistance : bestDistance))
                    continue;
                var real = hit.collider.GetComponentInParent<Sail>();
                var sail = real != null ? sails.FirstOrDefault(s => s.getRealSail() == real) : null;
                if (sail == null)
                    continue;
                // Skip both kinds of collider, not only the wind shadow box: neither shrinks as the sail is furled. On
                // the Swan's furled main course the wind shadow box still covered some 10 x 8 m of empty air, and the
                // shipyard's check box (col_checker_002, a trigger that counts as a direct hit) hung 6 m down the mast.
                // Furled sails need no loose fallback: the bundle and yard have meshes of their own, tested below.
                if (IsFurled(real))
                    continue;
                if (shadow)
                {
                    shadowBest = sail;
                    shadowDistance = hit.distance;
                }
                else
                {
                    best = sail;
                    bestDistance = hit.distance;
                }
            }

            foreach (var sail in sails)
            {
                // The game furls a sail by drawing a rolled bundle and giving the cloth an empty material: the cloth's
                // renderer stays on, so without this the unseen cloth could still be hit.
                var hiddenCloth = BundleDrawn(sail.getRealSail()) ? sail.getRealSail().cloth : null;
                foreach (var renderer in sail.getRealSail().GetComponentsInChildren<MeshRenderer>(false))
                {
                    if (!renderer.enabled)
                        continue;
                    var filter = renderer.GetComponent<MeshFilter>();
                    var mesh = filter != null ? filter.sharedMesh : null;
                    if (mesh == null)
                        continue;
                    // The ray in the part's own frame against its mesh's bounds: tight round a long, slanted yard.
                    var t = renderer.transform;
                    var local = new Ray(t.InverseTransformPoint(ray.origin), t.InverseTransformVector(ray.direction));
                    if (!mesh.bounds.IntersectRay(local, out float localDistance))
                        continue;
                    float off = Vector3.Distance(ray.origin, t.TransformPoint(local.GetPoint(localDistance)));
                    if (mesh.isReadable)
                    {
                        if (!RayHitsTriangles(mesh.vertices, mesh.triangles, t.localToWorldMatrix, ray, bestDistance, out off))
                            continue;
                    }
                    if (off < bestDistance)
                    {
                        best = sail;
                        bestDistance = off;
                    }
                }

                // Skinned cloth (Breathing Lateens draws the set lateen this way and moves the sail's colliders onto
                // the yard): the ray against the cloth's current triangles. Its bounds would be far too loose.
                foreach (var skinned in sail.getRealSail().GetComponentsInChildren<SkinnedMeshRenderer>(false))
                {
                    if (!skinned.enabled || skinned.sharedMesh == null)
                        continue;
                    if (hiddenCloth != null && skinned.gameObject == hiddenCloth.gameObject)
                        continue;
                    float coarse;
                    if (!skinned.bounds.IntersectRay(ray, out coarse) || coarse >= bestDistance)
                        continue;
                    if (RayHitsSkinnedMesh(skinned, ray, bestDistance, out float off))
                    {
                        best = sail;
                        bestDistance = off;
                    }
                }
            }
            if (best != null)
                distance = bestDistance;
            return best ?? shadowBest; // the shadow box only as a last resort: see the note above the raycast
        }

        /// <summary>Furled as the game draws it: 0.04 is where ReefEffectAnimUniversal swaps the cloth for the bundle.</summary>
        internal static bool IsFurled(Sail sail) => sail.currentUnroll < 0.04f;

        /// <summary>The rolled bundle is drawn in place of the cloth. Some sails (junks) have none and fold their cloth.</summary>
        private static bool BundleDrawn(Sail sail)
        {
            var reef = sail.GetComponent<ReefEffectAnimUniversal>();
            return reef != null && reef.furledSail != null && reef.furledSail.enabled;
        }

        private static bool IsWindShadowBox(Collider collider) =>
            collider is BoxCollider && collider.name.IndexOf("wind shadow", StringComparison.OrdinalIgnoreCase) >= 0;

        private static Mesh _bakedCloth;

        /// <summary>
        /// The nearest hit of <paramref name="ray"/> on the skinned mesh as it is drawn now, closer than
        /// <paramref name="maxDistance"/>. Set sails (vanilla and Breathing Lateens alike) are drawn by a Cloth
        /// component, so the simulated vertices are tested: BakeMesh leaves the cloth out and gives a rest pose metres
        /// from what is on screen. Without a running cloth, the baked pose; BakeMesh applies the renderer's scale, so
        /// only its position and rotation remain to apply.
        /// </summary>
        internal static bool RayHitsSkinnedMesh(SkinnedMeshRenderer skinned, Ray ray, float maxDistance, out float distance)
        {
            distance = maxDistance;
            var cloth = skinned.GetComponent<Cloth>();
            if (cloth != null && cloth.enabled)
            {
                var simulated = cloth.vertices;
                var triangles = ClothTriangles(skinned.sharedMesh, simulated?.Length ?? 0);
                if (triangles != null)
                {
                    // Cloth vertices are in the root bone's frame (the renderer's own without one), already scaled:
                    // only its position and rotation apply. Its full matrix would scale them twice (a jib's 2.5x
                    // puts a phantom cloth metres into the sea).
                    var frame = skinned.rootBone != null ? skinned.rootBone : skinned.transform;
                    return RayHitsTriangles(simulated, triangles, Matrix4x4.TRS(frame.position, frame.rotation, Vector3.one),
                        ray, maxDistance, out distance);
                }
            }

            if (_bakedCloth == null)
                _bakedCloth = new Mesh();
            skinned.BakeMesh(_bakedCloth);
            var t = skinned.transform;
            return RayHitsTriangles(_bakedCloth.vertices, _bakedCloth.triangles, Matrix4x4.TRS(t.position, t.rotation, Vector3.one),
                ray, maxDistance, out distance);
        }

        // Per mesh: its triangles over the cloth's vertices (null: no match) and how many distinct positions it has.
        private static readonly Dictionary<Mesh, KeyValuePair<int, int[]>> _clothTriangles = new Dictionary<Mesh, KeyValuePair<int, int[]>>();

        /// <summary>
        /// The mesh's triangles over the cloth's vertices, or null when they can't be matched. A Cloth keeps one vertex
        /// per distinct position of the mesh (a seam's split vertices become one), in the order each position first
        /// appears, so a mesh vertex maps to the cloth vertex at its position. Kept per mesh.
        /// </summary>
        private static int[] ClothTriangles(Mesh mesh, int clothVertexCount)
        {
            if (mesh == null || clothVertexCount == 0)
                return null;
            if (_clothTriangles.TryGetValue(mesh, out var cached))
                return cached.Key == clothVertexCount ? cached.Value : null;

            int[] remapped = null;
            int positions = -1;
            if (mesh.isReadable)
            {
                var vertices = mesh.vertices;
                var indexOf = new Dictionary<Vector3, int>();
                var map = new int[vertices.Length];
                for (int i = 0; i < vertices.Length; i++)
                {
                    if (!indexOf.TryGetValue(vertices[i], out int index))
                    {
                        index = indexOf.Count;
                        indexOf[vertices[i]] = index;
                    }
                    map[i] = index;
                }
                positions = indexOf.Count;
                if (positions == clothVertexCount)
                {
                    var triangles = mesh.triangles;
                    remapped = new int[triangles.Length];
                    for (int i = 0; i < triangles.Length; i++)
                        remapped[i] = map[triangles[i]];
                }
            }
            _clothTriangles[mesh] = new KeyValuePair<int, int[]>(positions, remapped);
            return remapped;
        }

        /// <summary>
        /// The nearest hit of <paramref name="ray"/> on a mesh's triangles (both faces), placed in the world by
        /// <paramref name="toWorld"/>, closer than <paramref name="maxDistance"/>.
        /// </summary>
        private static bool RayHitsTriangles(Vector3[] vertices, int[] triangles, Matrix4x4 toWorld, Ray ray, float maxDistance, out float distance)
        {
            distance = maxDistance;
            bool hit = false;
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                var a = toWorld.MultiplyPoint3x4(vertices[triangles[i]]);
                var b = toWorld.MultiplyPoint3x4(vertices[triangles[i + 1]]);
                var c = toWorld.MultiplyPoint3x4(vertices[triangles[i + 2]]);
                // Möller–Trumbore, both faces.
                var e1 = b - a;
                var e2 = c - a;
                var p = Vector3.Cross(ray.direction, e2);
                float det = Vector3.Dot(e1, p);
                if (Mathf.Abs(det) < 1e-7f)
                    continue;
                float inv = 1f / det;
                var s = ray.origin - a;
                float u = Vector3.Dot(s, p) * inv;
                if (u < 0f || u > 1f)
                    continue;
                var q = Vector3.Cross(s, e1);
                float v = Vector3.Dot(ray.direction, q) * inv;
                if (v < 0f || u + v > 1f)
                    continue;
                float d = Vector3.Dot(e2, q) * inv;
                if (d > 0f && d < distance)
                {
                    distance = d;
                    hit = true;
                }
            }
            return hit;
        }

        private static bool TryKind(ICommonSailActions sail, out WheelSailKind kind)
        {
            kind = WheelSailKind.SingleSheet;
            if (sail is SimpleSail simple)
            {
                // A Breathing Lateens lateen adds its yard pitch and sheet ease orders.
                if (BreathingLateens.Handles(simple))
                    kind = WheelSailKind.Lateen;
                return simple.getSheetWinch() != null;
            }
            if (sail is DualSheetSail dual && dual.getPortSheetWinch() != null && dual.getStarboardSheetWinch() != null)
            {
                kind = dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square ? WheelSailKind.Square : WheelSailKind.Jib;
                return true;
            }
            return false;
        }

        /// <summary>How far the sail is set: 0 reefed, 1 fully set (a reverse-reefing halyard reads the other way).</summary>
        private static float HalyardSet(ICommonSailActions sail)
        {
            var winch = sail.getHalyardWinch();
            if (winch == null || winch.rope == null)
                return 1f;
            float length = winch.rope.currentLength;
            if (winch.rope is RopeControllerSailReef reef && reef.reverseReefing)
                length = 1f - length;
            return Mathf.Clamp01(length);
        }

        /// <summary>The sheets as the wheel's options give them: a square sail's as the position they hold it at.</summary>
        private static void SheetLengths(ICommonSailActions sail, out float port, out float starboard)
        {
            port = starboard = -10f; // matches nothing
            if (sail is SimpleSail simple && simple.getSheetWinch()?.rope != null)
                port = simple.getSheetWinch().rope.currentLength;
            else if (sail is DualSheetSail dual && dual.getPortSheetWinch()?.rope != null && dual.getStarboardSheetWinch()?.rope != null)
            {
                port = dual.getPortSheetWinch().rope.currentLength;
                starboard = dual.getStarboardSheetWinch().rope.currentLength;
                SquareBrace.Position(dual, ref port, ref starboard);
            }
        }

        private static bool Met(VirtualCrewManager mgr, WheelRequirement requirement)
        {
            if (mgr == null)
                return false;
            switch (requirement)
            {
                case WheelRequirement.Deckhand:
                    return mgr.Crew.Any(mgr.IsDeckhandCapable);
                case WheelRequirement.Pilot:
                    return mgr.ActivePilotTask != null || mgr.FreshestCrewman(ShipRole.Pilot) != null;
                default:
                    return true;
            }
        }

        // ------------------------------------------------------------------ orders

        private static void Execute(WheelOption option, ICommonSailActions sail)
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null)
                return;
            string label = sail != null ? sail.getSailName() + ": " + option.Order : option.Order;
            var source = CommandSource.Player(Via);
            using (DiagnosticRecorder.BeginOrder(OrderSource.Player, Via, label))
            {
                if (option.Action == WheelAction.TakeMyHeading || option.Action == WheelAction.TackToHeading || option.Action == WheelAction.WearToHeading)
                {
                    TakeMyHeading(mgr, source, option.Action == WheelAction.TackToHeading ? HeadingManoeuvre.Tack
                        : option.Action == WheelAction.WearToHeading ? HeadingManoeuvre.Wear : HeadingManoeuvre.None);
                    return;
                }
                if (ExecuteShipOrder(mgr, option, source, label))
                    return;
                if (sail == null)
                    return;
                using (CrewRuntime.BeginCommand(source, "wheel." + option.Id, label))
                {
                    switch (option.Action)
                    {
                        case WheelAction.Halyard:
                            if (sail.getHalyardWinch() != null)
                                mgr.AddWorkRequest(new SailWorkTask(sail, "Halyard " + option.Short,
                                    new WinchTarget(sail.getHalyardWinch(), option.Target)));
                            break;
                        case WheelAction.SimpleSheet:
                            if (sail is SimpleSail simple && simple.getSheetWinch() != null)
                                mgr.AddWorkRequest(new SailWorkTask(simple, "Sheet " + option.Short,
                                    new WinchTarget(simple.getSheetWinch(), option.Target)));
                            break;
                        case WheelAction.DualSheet:
                            if (sail is DualSheetSail dual)
                                AddDualSheetWork(mgr, dual, option);
                            break;
                        case WheelAction.JibTrim:
                            if (sail is DualSheetSail jib)
                                mgr.AddJibTrimRequest(new JibTrimTask(jib));
                            break;
                        case WheelAction.LateenDip:
                            if (sail is SimpleSail dipped && sail.getHalyardWinch() != null)
                                mgr.AddLateenDipRequest(new LateenDipTask(dipped));
                            break;
                        case WheelAction.LateenPitch:
                        case WheelAction.LateenEase:
                            if (sail is SimpleSail lateen)
                                mgr.AddLateenSetRequest(new LateenSetTask(lateen,
                                    option.Action == WheelAction.LateenPitch ? LateenSetTask.Control.Pitch : LateenSetTask.Control.Ease,
                                    option.Target, option.Short));
                            break;
                    }
                }
            }
            CrewDebugLog.Debug("CommandWheel", label);
        }

        /// <summary>
        /// An order for one of the Captain's other ships, as the Flotilla window's buttons give it (docs/Flotilla.md). A refusal
        /// is shown with its reason.
        /// </summary>
        private static void ExecuteFlotillaOrder(WheelOption option, string ship)
        {
            if (VirtualCrewManager.Instance == null)
                return;
            string label = VirtualCrewManager.Instance.Vessels.DisplayName(ship) + ": " + option.Order;
            var source = CommandSource.Player(Via);
            using (DiagnosticRecorder.BeginOrder(OrderSource.Player, Via, label))
            {
                string reason = null;
                bool Order(FlotillaOrderKind kind) => CrewCommands.FlotillaOrder(source, ship, kind, 0f, FlotillaOrderRules.DefaultDays, out reason);
                bool done;
                switch (option.Action)
                {
                    case WheelAction.FlotillaFollow: done = Order(FlotillaOrderKind.Follow); break;
                    case WheelAction.FlotillaStop: done = Order(FlotillaOrderKind.Stop); break;
                    case WheelAction.FlotillaReturnHome: done = Order(FlotillaOrderKind.ReturnHome); break;
                    case WheelAction.FlotillaLoad: done = CrewCommands.FlotillaLoad(source, ship, out reason); break;
                    case WheelAction.FlotillaSell: done = CrewCommands.FlotillaSell(source, ship, out reason); break;
                    case WheelAction.FlotillaStopCargo: done = CrewCommands.FlotillaStopCargo(source, ship, out reason); break;
                    default: return;
                }
                if (!done && !string.IsNullOrEmpty(reason))
                    NotificationUi.instance?.ShowNotification(reason);
            }
            CrewDebugLog.Debug("CommandWheel", label);
        }

        /// <summary>The open-view orders for the whole ship. False when <paramref name="option"/> is not one of them.</summary>
        private static bool ExecuteShipOrder(VirtualCrewManager mgr, WheelOption option, CommandSource source, string label)
        {
            // With the crew ashore, lines and the anchor wait for them: all hands return first, then the order.
            if ((ShoreLeave.Active || ShoreLeave.ResumePending) && (option.Action == WheelAction.Moor || option.Action == WheelAction.Anchor))
            {
                ShoreLeave.RecallThen(() => ExecuteShipOrderNow(mgr, option, source, label), label);
                return true;
            }
            return ExecuteShipOrderNow(mgr, option, source, label);
        }

        private static bool ExecuteShipOrderNow(VirtualCrewManager mgr, WheelOption option, CommandSource source, string label)
        {
            switch (option.Action)
            {
                case WheelAction.ShoreLeave:
                    using (CrewRuntime.BeginCommand(source, "wheel." + option.Id, label))
                        ShoreLeave.Give();
                    return true;
                case WheelAction.AllHandsReturn:
                    using (CrewRuntime.BeginCommand(source, "wheel." + option.Id, label))
                        ShoreLeave.Recall();
                    return true;
                case WheelAction.Moor:
                    // A command of its own (mooring.tie / mooring.cast_off), as the crew window's buttons.
                    CrewCommands.Moor(source, option.Starboard ? MooringSide.Starboard : MooringSide.Port);
                    return true;
                case WheelAction.HeaveIn:
                    // A command of its own (mooring.heave_in), as the crew window's button.
                    CrewCommands.HeaveIn(source);
                    return true;
                case WheelAction.ShoveOff:
                    // A command of its own (mooring.shove_off).
                    CrewCommands.ShoveOff(source, option.Starboard ? MooringSide.Starboard : MooringSide.Port);
                    return true;
                case WheelAction.PutToSea:
                    // Commands of their own (ship.put_to_sea / ship.belay_put_to_sea).
                    CrewCommands.PutToSea(source);
                    return true;
                case WheelAction.BelayPutToSea:
                    CrewCommands.BelayPutToSea(source);
                    return true;
                case WheelAction.KedgeHere:
                    // Commands of their own (kedge.start / kedge.stop).
                    CrewCommands.Kedge(source, KedgeOperation.FromShifting(_kedgeSpot));
                    return true;
                case WheelAction.StopKedging:
                    CrewCommands.StopKedging(source);
                    return true;
                case WheelAction.Anchor:
                    using (CrewRuntime.BeginCommand(source, "wheel." + option.Id, label))
                    {
                        var anchors = mgr.AnchorWinches;
                        if (anchors != null && anchors.Count > 0)
                            mgr.AddWorkRequest(new SailWorkTask(null, option.Short,
                                anchors.Where(w => w != null).Select(w => new WinchTarget(w, option.Target)).ToArray()));
                    }
                    return true;
                case WheelAction.FurlAll:
                    using (CrewRuntime.BeginCommand(source, "wheel." + option.Id, label))
                    {
                        foreach (var sail in WorkableSails(mgr))
                            if (HalyardSet(sail) > SailSetThreshold)
                                mgr.AddWorkRequest(new SailWorkTask(sail, "Halyard Reef", new WinchTarget(sail.getHalyardWinch(), 0f)));
                    }
                    return true;
                case WheelAction.DeployAll:
                    using (CrewRuntime.BeginCommand(source, "wheel." + option.Id, label))
                    {
                        foreach (var sail in WorkableSails(mgr))
                            mgr.AddWorkRequest(new SailWorkTask(sail, "Halyard Full", new WinchTarget(sail.getHalyardWinch(), 1f)));
                    }
                    return true;
                case WheelAction.SellCargo:
                    using (CrewRuntime.BeginCommand(source, "wheel." + option.Id, label))
                        SupercargoTradeService.OrderSellAllUnmarked();
                    return true;
                case WheelAction.SellPlan:
                    using (CrewRuntime.BeginCommand(source, "wheel." + option.Id, label))
                        SupercargoTradeService.OrderSellPlan();
                    return true;
                case WheelAction.LoadCargo:
                    using (CrewRuntime.BeginCommand(source, "wheel." + option.Id, label))
                        CargoLoadService.OrderLoadAll();
                    return true;
                case WheelAction.ScavengeIsland:
                    using (CrewRuntime.BeginCommand(source, "wheel." + option.Id, label))
                        IslandScavengeService.OrderScavenge(_scavengeIsland);
                    return true;
                case WheelAction.GoForSwim:
                    ManOverboardRescue.GrantSwimLeave();
                    // Normal voice: the Captain is still aboard (or alongside) when they say it.
                    CrewReactions.Fire("react.captain_swim", new LineContext(), cooldownSeconds: 30);
                    return true;
                case WheelAction.LookoutReport:
                    using (CrewRuntime.BeginCommand(source, "wheel." + option.Id, label))
                    {
                        var lookout = mgr.Lookout;
                        if (lookout != null)
                            LookoutReports.GiveFullReport(lookout);
                    }
                    return true;
                case WheelAction.PilotReport:
                    using (CrewRuntime.BeginCommand(source, "wheel." + option.Id, label))
                    {
                        var pilot = mgr.Pilot;
                        if (pilot != null)
                            PilotReports.GiveFullReport(pilot);
                    }
                    return true;
                case WheelAction.NavigatorReport:
                    using (CrewRuntime.BeginCommand(source, "wheel." + option.Id, label))
                    {
                        var navigator = mgr.Navigator;
                        if (navigator != null && !(navigator.CurrentTask is SleepTask))
                            NavigatorReports.GiveFullReport(navigator);
                    }
                    return true;
                case WheelAction.SupercargoReport:
                    using (CrewRuntime.BeginCommand(source, "wheel." + option.Id, label))
                    {
                        var supercargo = SupercargoReports.OnHand;
                        if (supercargo != null)
                            SupercargoReports.GiveFullReport(supercargo);
                    }
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>The sails on their masts with a halyard to work (not those stowed in the locker).</summary>
        private static List<ICommonSailActions> WorkableSails(VirtualCrewManager mgr) =>
            mgr.AllSails.Where(s => !(s is StowedSail) && s.getRealSail() != null && s.getHalyardWinch()?.rope != null).ToList();

        private static Transform _scavengeIsland;
        // Where the anchor goes for the spot looked at when the wheel opened, in the shifting world's own space.
        private static Vector3 _kedgeSpot;

        private static void ReadKedge(OpenViewState state)
        {
            state.Kedging = KedgeOperation.Current != null && !KedgeOperation.Current.Over;
            var cam = Camera.main;
            if (state.Kedging || !state.LookingAtSea || cam == null || !KedgeOperation.CanStart(out var survey, out _)
                || !KedgeSurvey.TrySeaSpot(new Ray(cam.transform.position, cam.transform.forward), out var picked))
                return;
            var found = survey.NearestSpot(picked, cam.transform.forward, out var spot);
            // Refused, it is given for the way he looked, and refused again with the crew's line.
            _kedgeSpot = KedgeOperation.ToShifting(spot);
            state.CanKedge = true;
            state.KedgeDistance = found.Distance;
            state.KedgeLimit = found.Limit;
            state.KedgeRefusal = found.Refusal;
        }

        /// <summary>What the open-view wheel can offer now: lines to work, the anchor, sails to furl or deploy, cargo to trade.</summary>
        private static OpenViewState ReadOpenViewState(VirtualCrewManager mgr)
        {
            var state = new OpenViewState();
            _lookHeading = null;
            if (mgr == null)
                return state;

            MooringLocator.GetAvailableRopeCounts(null, out int portFree, out int starboardFree);
            MooringLocator.GetMooredRopeCounts(null, out int portTied, out int starboardTied);
            state.PortMooring = MooringState(mgr, MooringSide.Port, portTied, portFree);
            state.StarboardMooring = MooringState(mgr, MooringSide.Starboard, starboardTied, starboardFree);
            state.CanHeaveIn = portTied + starboardTied > 0 && HeaveInOperation.Current == null;
            state.PuttingToSea = PutToSeaOrder.Current != null && PutToSeaOrder.Current.Active;
            if (!state.PuttingToSea)
                ShoveOff.Offered(out state.CanShoveOffPort, out state.CanShoveOffStarboard);
            state.CanPutToSea = !state.PuttingToSea && PutToSeaOrder.Offered(out _) && DockingSurvey.IslandHere(out _) != null;

            var anchors = mgr.AnchorWinches?.Where(w => w != null && w.rope != null).ToList();
            if (anchors != null && anchors.Count > 0)
                state.Anchor = anchors.Any(w => w.rope.currentLength > AnchorDownThreshold) ? WheelAnchor.Raise : WheelAnchor.Drop;

            var sails = WorkableSails(mgr);
            state.AnySailSet = sails.Any(s => HalyardSet(s) > SailSetThreshold);
            state.AllSailsFurled = sails.Count > 0 && !state.AnySailSet;
            // As the Supercargo window: Sell when some unmarked cargo has a buyer, Load when the player's cargo is on the dock.
            if (MooringLocator.IsCurrentBoatMooredFast() && mgr.Crew.Any(c => c.Role == ShipRole.Supercargo))
            {
                state.CanSell = SupercargoTradeService.CanBulkSellUnmarkedCargo();
                state.CanSellPlan = state.CanSell && SupercargoTradeService.PlanCargoToSellHere().Count > 0;
                state.CanLoad = !CargoLoadService.IsLoadingAll && CargoLoadService.FindLoadableDockCargo().Count > 0;
            }
            // The island looked at when the wheel opened: the order goes to that one, wherever the view has turned since.
            _scavengeIsland = IslandScavengeService.TryFindLookedAtIsland(out var island) ? island : null;
            state.CanScavenge = _scavengeIsland && IslandScavengeService.CanOffer(_scavengeIsland);
            state.LookoutOnWatch = mgr.Lookout != null;
            state.PilotOnDuty = mgr.Pilot != null && Autopilot.Instance != null;
            var navigator = mgr.Navigator;
            state.NavigatorAwake = navigator != null && !(navigator.CurrentTask is SleepTask);
            state.SupercargoAwake = SupercargoReports.OnHand != null;
            state.LookingAtSea = IsLookingAtSea();
            ReadKedge(state);
            // The camera's facing is a true world direction; the helm measures from the world boat's model forward,
            // which on most hulls is 90 degrees off the bow. Convert as the wind-angle hold does.
            var ap = Autopilot.Instance;
            var cam = Camera.main;
            if (cam != null && ap != null && ap.TryHullForwardToHelmHeading(cam.transform.forward, out float heading))
            {
                _lookHeading = heading;
                state.HeadingAcrossWind = portTied + starboardTied == 0 && state.Anchor != WheelAnchor.Raise && ap.WouldTurnThroughTheWind(heading);
                state.HeadingName = CompassWords.Point16(Bearing(cam.transform.forward));
            }
            state.ShoreLeave = ShoreLeave.Active || ShoreLeave.ResumePending ? WheelShoreLeave.Recall
                : ShoreLeave.CanGive() ? WheelShoreLeave.Give : WheelShoreLeave.None;
            return state;
        }

        /// <summary>
        /// Looking down at open water: the view points below the horizon and the first solid thing along it (deck,
        /// hull, dock, land) is under the sea, or there is none. The sea has no collider, so the view ray passes through
        /// the waves to the seabed (terrain_fix, bottom plane) or a hull below the waterline: under the sea level,
        /// that is water the player sees. Without Crest's sea level only an empty ray counts.
        /// </summary>
        private static bool IsLookingAtSea()
        {
            var cam = Camera.main;
            if (cam == null)
                return false;
            var forward = cam.transform.forward;
            if (forward.y > -SeaLookMinDown)
                return false;
            if (!Physics.Raycast(cam.transform.position, forward, out RaycastHit hit, SeaLookRange,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                return true;
            return WaveSampler.TryGetSeaLevel(out float seaLevel) && hit.point.y < seaLevel;
        }

        // As the crew window's mooring buttons: tied lines on a side are cast off, else free lines that reach a cleat are tied.
        private static WheelMooring MooringState(VirtualCrewManager mgr, MooringSide side, int tied, int free)
        {
            if (mgr.HasPendingMooringRequest(side))
                return WheelMooring.None;
            if (tied > 0)
                return WheelMooring.Unmoor;
            return free > 0 ? WheelMooring.Moor : WheelMooring.None;
        }

        // As the crew window's sheet buttons: a square sail's two sheets are one two-handed job; a jib's are two.
        private static void AddDualSheetWork(VirtualCrewManager mgr, DualSheetSail sail, WheelOption option)
        {
            var port = sail.getPortSheetWinch();
            var starboard = sail.getStarboardSheetWinch();
            if (port == null || starboard == null)
                return;
            if (sail.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
            {
                mgr.AddWorkRequest(new SailWorkTask(sail, "Square Sheet " + option.Short,
                    SquareBrace.Targets(sail, option.Target, option.StarboardTarget))
                {
                    RequiresTwoDeckhands = true
                });
                return;
            }
            mgr.AddWorkRequest(new SailWorkTask(sail, "Port Sheet " + option.Short, new WinchTarget(port, option.Target)));
            mgr.AddWorkRequest(new SailWorkTask(sail, "Starboard Sheet " + option.Short, new WinchTarget(starboard, option.StarboardTarget)));
        }

        private static float Bearing(Vector3 forward) => Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;

        /// <summary>
        /// The pilot steers the ship onto the way the player was facing when the wheel opened, posting the freshest pilot if
        /// none is at the helm; <paramref name="manoeuvre"/> says which way round, else the Changing Tack policy does.
        /// </summary>
        private static void TakeMyHeading(VirtualCrewManager mgr, CommandSource source, HeadingManoeuvre manoeuvre)
        {
            var ap = Autopilot.Instance;
            if (ap == null || !_lookHeading.HasValue)
                return;
            if (mgr.ActivePilotTask == null && !CrewCommands.PostPilot(source, mgr.FreshestCrewman(ShipRole.Pilot)))
                return;
            CrewCommands.BringRoundTo(source, _lookHeading.Value, manoeuvre);
            if (!ap.autopilotEngaged)
            {
                if (ap.steeringWheel == null)
                    ap.FindHelmComponents();
                CrewCommands.EngageAutopilot(source);
            }
        }
    }
}
