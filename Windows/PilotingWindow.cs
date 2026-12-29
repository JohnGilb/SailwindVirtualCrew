using System;
using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Piloting (architecture step 10: a kit view over <see cref="Autopilot"/>). The compass, heading/wind readouts,
    /// order and output lines and the developer history graph sit on live panels refreshed every 0.1 s; the order
    /// buttons and PID sliders call the same CrewCommands / autopilot fields the IMGUI window did.
    /// </summary>
    public sealed class PilotingWindow : KitWindow
    {
        public override string WindowKey => "PilotingWindow";
        protected override string Title => "Piloting";
        protected override Rect DefaultRect => new Rect(440, 20, 470, 800);
        protected override float RefreshSeconds => 0.1f;
        // Wide, the compass and readouts sit beside the orders, which suits a short window.
        protected override float[] WidthBreakpoints => WideLayout;
        private static readonly float[] WideLayout = { 780f };

        private static Autopilot ap => Autopilot.Instance;

        // Save data and destination orders belong to the autopilot; these forward for existing callers.
        public PilotingSaveData GetPilotingSaveData() => ap.GetPilotingSaveData();
        public void RestorePilotingSaveData(PilotingSaveData data) => ap.RestorePilotingSaveData(data);
        public bool HasDestination => ap.HasDestination;
        public string DestinationName => ap.DestinationName;
        public bool SetDestination(string key, string name, float latitude, float longitude) => ap.SetDestination(key, name, latitude, longitude);
        public void ClearDestination() => ap.ClearDestination();
        internal bool DiagnosticHoldsWindAngle => ap.DiagnosticHoldsWindAngle;

        private static SailwindVirtualCrew.Core.CommandSource Source => SailwindVirtualCrew.Core.CommandSource.Player("Piloting window");

        private const int CircleRadius = 100;
        private const int CircleSize   = CircleRadius * 2 + 1;  // 201 px
        private Texture2D circleRingTex;

        private static readonly Color OrderedDot  = Color.green;                  // player's ordered heading
        private static readonly Color GoalDot     = Color.yellow;                 // pilot's helm (best attempt)
        private static readonly Color CurrentDot  = Color.white;                  // actual current heading
        private static readonly Color WindDot     = Color.cyan;                   // apparent wind direction
        private static readonly Color WindLine    = new Color(0f, 1f, 1f, 0.75f);

        // History graph
        private const int   GraphHeight    = 100;
        private const float GraphOutputMax = 50f;

        // Widgets (null when the current structure does not have them)
        private KitButton _assignButton;
        private KitLabel _pilotLabel;
        private PilotingPlot _compass, _graph;
        private KitLabel _hdg, _awa, _ordered, _helm, _current, _mode, _target, _output;
        private KitButton _engageButton;
        private readonly List<KitButton> _windAdjustButtons = new List<KitButton>();
        private readonly List<KitButton> _headingAdjustButtons = new List<KitButton>();
        private KitSlider _p, _i, _d;
        // The gains are for tinkerers: shown on demand, until the game is closed.
        private static bool _editGains;
        private KitSlider _windResponse;

        // Snapshot read by the compass plot when it rebuilds its mesh.
        private float _currentHeading, _apparentWindAngle;
        private float? _helmTarget;

        protected override int StructureVersion
        {
            get
            {
                var a = ap;
                if (a == null) return 0;
                int hash = VirtualCrewManager.Instance.ActivePilotTask != null ? 1 : 2;
                hash = hash * 31 + (DeveloperMode.IsEnabled ? 1 : 0);
                hash = hash * 31 + (_editGains ? 1 : 0);
                hash = hash * 31 + Plugin.PidMaxP.Value.GetHashCode();
                hash = hash * 31 + Plugin.PidMaxI.Value.GetHashCode();
                hash = hash * 31 + Plugin.PidMaxD.Value.GetHashCode();
                return hash;
            }
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            if (circleRingTex != null) Destroy(circleRingTex);
        }

        protected override void Build(KitPanel body)
        {
            _assignButton = _engageButton = null;
            _pilotLabel = _hdg = _awa = _ordered = _helm = _current = _mode = _target = _output = null;
            _compass = _graph = null;
            _p = _i = _d = _windResponse = null;
            _windAdjustButtons.Clear();
            _headingAdjustButtons.Clear();

            var a = ap;
            if (a == null)
                return;
            a.SyncActivePilotTask();

            // ── Pilot assignment ───────────────────────────────────────────
            if (VirtualCrewManager.Instance.ActivePilotTask == null)
            {
                _assignButton = body.Button("Assign freshest Pilot", () =>
                {
                    var freshest = VirtualCrewManager.Instance.FreshestCrewman(ShipRole.Pilot);
                    if (freshest != null)
                        CrewCommands.PostPilot(Source, freshest);
                });
                return;
            }

            bool dev = DeveloperMode.IsEnabled;
            KitPanel left = body, right = body;
            if (WidthTier > 0)
                body.Split(out left, out right, 1f, 1.1f);
            var live = LivePanel(left);
            _pilotLabel = live.Label("");

            // ── Compass circle ─────────────────────────────────────────────
            if (circleRingTex == null) circleRingTex = BuildCircleRing();
            live.Add(BuildCompass);

            // ── Navigation readouts ────────────────────────────────────────
            // Label and value pairs share a line when there is room and stack when not.
            var nav = live.Flow(160f);
            _hdg = Readout(nav, "HDG", 44f);
            _awa = Readout(nav, "AWA", 44f);

            // ── Heading readout ────────────────────────────────────────────
            if (dev)
            {
                var row = live.Flow(140f);
                _ordered = Readout(row, "Ordered:", 66f);
                _helm = Readout(row, "Helm:", 66f);
                _current = Readout(row, "Current:", 66f);
                row.Button("Clear", () => CrewCommands.ClearOrder(Source));
            }
            else
            {
                var row = live.Row();
                row.Label("", KitTextStyle.Plain);
                row.Button("Clear", () => CrewCommands.ClearOrder(Source), 80);
            }

            // ── Wind-angle hold ────────────────────────────────────────────
            var modeRow = live.Flow(160f);
            _mode = Readout(modeRow, "Mode", 44f);
            _target = Readout(modeRow, "Target", 44f);

            var portWind = right.Row();
            portWind.Button("Port Close", () => CrewCommands.SetWindAngle(Source, -35f)).Short("P Close", "P Cl");
            portWind.Button("Port Beam", () => CrewCommands.SetWindAngle(Source, -90f)).Short("P Beam", "P Bm");
            portWind.Button("Port Broad", () => CrewCommands.SetWindAngle(Source, -135f)).Short("P Broad", "P Br");
            portWind.Button("Port Run", () => CrewCommands.SetWindAngle(Source, -170f)).Short("P Run", "P Rn");

            var stbdWind = right.Row();
            stbdWind.Button("Stbd Close", () => CrewCommands.SetWindAngle(Source, 35f)).Short("S Close", "S Cl");
            stbdWind.Button("Stbd Beam", () => CrewCommands.SetWindAngle(Source, 90f)).Short("S Beam", "S Bm");
            stbdWind.Button("Stbd Broad", () => CrewCommands.SetWindAngle(Source, 135f)).Short("S Broad", "S Br");
            stbdWind.Button("Stbd Run", () => CrewCommands.SetWindAngle(Source, 170f)).Short("S Run", "S Rn");

            var windAdjust = right.Row();
            _windAdjustButtons.Add(windAdjust.Button("Closer 10", () => CrewCommands.AdjustWindAngle(Source, -10f)).Short("Cl 10", "C10"));
            _windAdjustButtons.Add(windAdjust.Button("Closer 2", () => CrewCommands.AdjustWindAngle(Source, -2f)).Short("Cl 2", "C2"));
            _windAdjustButtons.Add(windAdjust.Button("Farther 2", () => CrewCommands.AdjustWindAngle(Source, 2f)).Short("Far 2", "F2"));
            _windAdjustButtons.Add(windAdjust.Button("Farther 10", () => CrewCommands.AdjustWindAngle(Source, 10f)).Short("Far 10", "F10"));

            // ── Relative adjustment buttons ────────────────────────────────
            var portTurn = right.Row();
            _headingAdjustButtons.Add(portTurn.Button("Port 5", () => CrewCommands.AdjustHeading(Source, -5f)).Short("P5"));
            _headingAdjustButtons.Add(portTurn.Button("Port 15", () => CrewCommands.AdjustHeading(Source, -15f)).Short("P15"));
            _headingAdjustButtons.Add(portTurn.Button("Port 45", () => CrewCommands.AdjustHeading(Source, -45f)).Short("P45"));
            _headingAdjustButtons.Add(portTurn.Button("Port 90", () => CrewCommands.AdjustHeading(Source, -90f)).Short("P90"));
            var stbdTurn = right.Row();
            _headingAdjustButtons.Add(stbdTurn.Button("Stbd 5", () => CrewCommands.AdjustHeading(Source, 5f)).Short("S5"));
            _headingAdjustButtons.Add(stbdTurn.Button("Stbd 15", () => CrewCommands.AdjustHeading(Source, 15f)).Short("S15"));
            _headingAdjustButtons.Add(stbdTurn.Button("Stbd 45", () => CrewCommands.AdjustHeading(Source, 45f)).Short("S45"));
            _headingAdjustButtons.Add(stbdTurn.Button("Stbd 90", () => CrewCommands.AdjustHeading(Source, 90f)).Short("S90"));

            // ── Autopilot engage/disengage ─────────────────────────────────
            _engageButton = right.Button("Engage Autopilot", () =>
            {
                if (ap.autopilotEngaged)
                    CrewCommands.DisengageAutopilot(Source);
                else
                    CrewCommands.EngageAutopilot(Source);
            });

            // ── Wind Response policy: how close to the wind she is sailed, by the First Officer too (also set in person: the Pilot's Policies conversation) ──
            _windResponse = right.Slider("Wind response", PilotSettings.WindResponseIgnore, PilotSettings.MaxWindResponsePoints,
                VirtualCrewManager.Instance.PilotWindResponsePoints,
                v => VirtualCrewManager.Instance.SetPilotWindResponsePoints(Mathf.RoundToInt(v)), FormatWindResponse, wholeNumbers: true);

            // ── PID parameters ─────────────────────────────────────────────
            right.Button(_editGains ? "Hide PID Values" : "(Advanced) Edit PID Values", () => _editGains = !_editGains).Short("PID Values", "PID");
            if (_editGains)
                BuildGains(right, a);

            var liveOut = LivePanel(left);
            _output = liveOut.Label("");
            // ── History graph (developer mode only) ───────────────────────
            if (dev)
            {
                var legend = liveOut.Row();
                legend.Label("■ Helm", KitTextStyle.Plain).Color = Color.yellow;
                legend.Label("■ Current", KitTextStyle.Plain).Color = Color.white;
                legend.Label("■ Output", KitTextStyle.Plain).Color = Color.red;
                liveOut.Add(BuildGraph);
            }
        }

        private void BuildGains(KitPanel right, Autopilot a)
        {
            Func<float, string> f3 = v => v.ToString("F3");
            _p = right.Slider("P", 0f, Plugin.PidMaxP.Value, Mathf.Clamp(a.kp, 0f, Plugin.PidMaxP.Value),
                v => { ap.kp = v; ap.controller.Kp = v; }, f3);
            _i = right.Slider("I", 0f, Plugin.PidMaxI.Value, Mathf.Clamp(a.ki, 0f, Plugin.PidMaxI.Value),
                v => { ap.ki = v; ap.controller.Ki = v; }, f3);
            _d = right.Slider("D", 0f, Plugin.PidMaxD.Value, Mathf.Clamp(a.kd, 0f, Plugin.PidMaxD.Value),
                v => { ap.kd = v; ap.controller.Kd = v; }, f3);
        }

        protected override void Refresh()
        {
            var a = ap;
            if (a == null)
                return;
            a.SyncActivePilotTask();

            var manager = VirtualCrewManager.Instance;
            var activePilotTask = manager.ActivePilotTask;
            if (_assignButton != null)
            {
                var freshest = manager.FreshestCrewman(ShipRole.Pilot);
                _assignButton.Interactable = freshest != null;
                _assignButton.Set(freshest != null ? $"Assign freshest Pilot ({freshest.Name})" : "Assign freshest Pilot");
                return;
            }
            if (activePilotTask == null || _pilotLabel == null)
                return; // the structure changed; the rebuild comes next frame

            _pilotLabel.Set($"Pilot: {activePilotTask.AssignedCrewman.Name}  [{activePilotTask.AssignedCrewman.FatigueTag}]");

            bool dev = DeveloperMode.IsEnabled;
            _currentHeading    = a.GetCurrentHeading();
            float compassHeading = a.GetCompassHeading();
            _apparentWindAngle = a.GetApparentWindAngle();
            _helmTarget        = a.controller.TargetHeading;
            _compass.SetVerticesDirty();

            _hdg.Set(dev
                ? $"{compassHeading:000.0} {Autopilot.Cardinal(compassHeading)}"
                : Autopilot.Cardinal(compassHeading));
            _awa.Set(dev
                ? Autopilot.FormatWindAngle(_apparentWindAngle)
                : Autopilot.FormatWindAngleCoarse(_apparentWindAngle));

            if (_ordered != null)
            {
                _ordered.Set(a.hasPlayerSelection ? $"{a.playerSelectedHeading:000.0}°" : "—");
                _helm.Set(_helmTarget.HasValue ? $"{_helmTarget.Value:000.0}°" : "—");
                _current.Set($"{_currentHeading:000.0}°");
            }

            _mode.Set(a.holdDestination ? "Destination" : a.holdWindAngle ? "Wind Angle" : "Heading");
            _target.Set(!a.hasPlayerSelection ? "-"
                : a.holdDestination ? a.destinationName + (a.destinationSighted ? " (sighted)" : "") + (a.destinationAvoiding != null ? " (keeping clear of " + a.destinationAvoiding + ")" : a.destinationBeating ? " (beating)" : "")
                : Autopilot.FormatTarget(a.playerSelectedHeading, a.playerSelectedWindAngle, a.holdWindAngle)
                    + (a.windResponseActive ? " (off the wind)" : ""));
            _windResponse.Value = manager.PilotWindResponsePoints;

            for (int i = 0; i < _windAdjustButtons.Count; i++)
                _windAdjustButtons[i].Interactable = a.holdWindAngle;
            for (int i = 0; i < _headingAdjustButtons.Count; i++)
                _headingAdjustButtons[i].Interactable = a.hasPlayerSelection;

            bool pilotExists = manager.Pilot != null;
            _engageButton.Interactable = a.hasPlayerSelection && a.steeringWheel != null && pilotExists;
            _engageButton.Set(a.autopilotEngaged ? "Disengage Autopilot" : "Engage Autopilot");

            // As the IMGUI sliders did each frame: clamp the gains to the configured maxima and hand them to the
            // controller.
            a.kp = Mathf.Clamp(a.kp, 0f, Plugin.PidMaxP.Value);
            a.ki = Mathf.Clamp(a.ki, 0f, Plugin.PidMaxI.Value);
            a.kd = Mathf.Clamp(a.kd, 0f, Plugin.PidMaxD.Value);
            if (_p != null)
            {
                _p.Value = a.kp;
                _i.Value = a.ki;
                _d.Value = a.kd;
            }
            a.controller.Kp = a.kp;
            a.controller.Ki = a.ki;
            a.controller.Kd = a.kd;

            string status = a.autopilotEngaged ? "● Autopilot ON" : "○ Autopilot OFF";
            _output.Set($"Output: {a.controller.Output:+0.00;-0.00;0.00}   {status}");

            if (_graph != null)
                _graph.SetVerticesDirty();
        }

        private static string FormatWindResponse(float v)
        {
            int points = Mathf.RoundToInt(v);
            return points <= PilotSettings.WindResponseIgnore ? "Ignore on headings"
                : points + (points == 1 ? " point" : " points") + " off";
        }

        // A readout: a fixed-width caption and a value that takes the rest of its line.
        private static KitLabel Readout(KitPanel parent, string caption, float captionWidth)
        {
            var pair = parent.Row();
            pair.Go.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
            pair.Label(caption, KitTextStyle.Plain).Size(width: captionWidth);
            var value = pair.Label("");
            value.Size(flexibleWidth: 1f);
            return value;
        }

        // ── Compass ───────────────────────────────────────────────────────────

        private KitCustom BuildCompass(Transform parent)
        {
            var holder = new GameObject("Compass", typeof(RectTransform));
            holder.transform.SetParent(parent, false);
            var layout = holder.AddComponent<LayoutElement>();
            layout.preferredHeight = layout.minHeight = CircleSize;
            layout.minWidth = CircleSize; // the window cannot get narrower than the compass
            layout.flexibleWidth = 1f;

            // The circle, centred in the row.
            var circle = new GameObject("Circle", typeof(RectTransform));
            circle.transform.SetParent(holder.transform, false);
            var circleRect = (RectTransform)circle.transform;
            circleRect.anchorMin = circleRect.anchorMax = new Vector2(0.5f, 0.5f);
            circleRect.pivot = new Vector2(0.5f, 0.5f);
            circleRect.sizeDelta = new Vector2(CircleSize, CircleSize);
            var ring = circle.AddComponent<RawImage>();
            ring.texture = circleRingTex;
            ring.raycastTarget = false;

            var letters = new List<Text>
            {
                Letter(circleRect, "N", CircleRadius - 5, 3),
                Letter(circleRect, "E", CircleSize - 14, CircleRadius - 7),
                Letter(circleRect, "S", CircleRadius - 5, CircleSize - 16),
                Letter(circleRect, "W", 2, CircleRadius - 7),
            };

            var plotGo = new GameObject("Plot", typeof(RectTransform));
            plotGo.transform.SetParent(circleRect, false);
            var plotRect = (RectTransform)plotGo.transform;
            plotRect.anchorMin = Vector2.zero;
            plotRect.anchorMax = Vector2.one;
            plotRect.offsetMin = plotRect.offsetMax = Vector2.zero;
            _compass = plotGo.AddComponent<PilotingPlot>();
            _compass.Draw = DrawCompass;
            plotGo.AddComponent<CompassClick>().Owner = this;

            return new KitCustom(holder, () =>
            {
                foreach (var t in letters)
                {
                    t.font = KitTheme.ButtonFont;
                    t.color = KitTheme.BodyText;
                }
            });
        }

        private static Text Letter(RectTransform circle, string letter, float x, float y)
        {
            var go = new GameObject(letter, typeof(RectTransform));
            go.transform.SetParent(circle, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(12f, 14f);
            var text = go.AddComponent<Text>();
            text.text = letter;
            text.font = KitTheme.ButtonFont;
            text.fontSize = 12;
            text.alignment = TextAnchor.MiddleCenter;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            return text;
        }

        // Game convention: 0=East (screen right), 90=South (screen down), 270=North (screen up).
        private void DrawCompass(PilotingPlot plot)
        {
            var a = ap;
            if (a == null) return;
            // Draw order: current (white) first, then ordered (green), then helm (yellow) on top.
            if (DeveloperMode.IsEnabled)
                CompassDot(plot, _currentHeading, CurrentDot);
            if (a.hasPlayerSelection)
                CompassDot(plot, a.playerSelectedHeading, OrderedDot);
            if (DeveloperMode.IsEnabled && _helmTarget.HasValue)
                CompassDot(plot, _helmTarget.Value, GoalDot);
            CompassLine(plot, _currentHeading + _apparentWindAngle, WindLine);
            CompassDot(plot, _currentHeading + _apparentWindAngle, WindDot);
            CompassDot(plot, _currentHeading, CurrentDot);
        }

        // An 8×8 dot on the circle rim at the given heading.
        private static void CompassDot(PilotingPlot plot, float heading, Color color)
        {
            heading = PilotController.Normalize(heading);
            float rad = heading * Mathf.Deg2Rad;
            float r   = CircleRadius - 8f;
            plot.Quad(CircleRadius + r * Mathf.Cos(rad) - 4, CircleRadius + r * Mathf.Sin(rad) - 4, 8, 8, color);
        }

        private static void CompassLine(PilotingPlot plot, float heading, Color color)
        {
            heading = PilotController.Normalize(heading);
            float rad = heading * Mathf.Deg2Rad;
            float end = CircleRadius - 14f;
            int steps = Mathf.RoundToInt(end / 4f);
            for (int i = 0; i <= steps; i++)
            {
                float dist = i * 4f;
                plot.Quad(CircleRadius + dist * Mathf.Cos(rad) - 1, CircleRadius + dist * Mathf.Sin(rad) - 1, 2, 2, color);
            }
        }

        /// <summary>Click inside the ring to set a target heading (position measured from the circle's top left).</summary>
        private void OnCompassClick(Vector2 fromTopLeft)
        {
            float dx = fromTopLeft.x - CircleRadius;
            float dy = fromTopLeft.y - CircleRadius;
            if (dx * dx + dy * dy > (float)(CircleRadius * CircleRadius))
                return;
            // atan2(dy, dx): right=0°, down=90°, left=180°, up=-90° → matches game convention.
            CrewCommands.SetHeading(Source, Mathf.Atan2(dy, dx) * Mathf.Rad2Deg);
            AfterInput();
        }

        // ── History graph ─────────────────────────────────────────────────────

        private KitCustom BuildGraph(Transform parent)
        {
            var go = new GameObject("Graph", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var layout = go.AddComponent<LayoutElement>();
            layout.preferredHeight = layout.minHeight = GraphHeight;
            layout.flexibleWidth = 1f;
            var box = go.AddComponent<Image>();
            box.raycastTarget = false;

            var plotGo = new GameObject("Plot", typeof(RectTransform));
            plotGo.transform.SetParent(go.transform, false);
            var plotRect = (RectTransform)plotGo.transform;
            plotRect.anchorMin = Vector2.zero;
            plotRect.anchorMax = Vector2.one;
            plotRect.offsetMin = plotRect.offsetMax = Vector2.zero;
            _graph = plotGo.AddComponent<PilotingPlot>();
            _graph.raycastTarget = false;
            _graph.Draw = DrawGraph;

            return new KitCustom(go, () => box.color = KitTheme.BarBack);
        }

        private static void DrawGraph(PilotingPlot plot)
        {
            var a = ap;
            if (a == null) return;
            var controller = a.controller;
            int count = controller.SampleCount;
            if (count == 0) return;
            int head = controller.SampleHead;
            Rect r = plot.rectTransform.rect;

            for (int i = 0; i < count; i++)
            {
                int   idx   = (head - 1 - i + PilotController.MaxSamples * 2) % PilotController.MaxSamples;
                float xFrac = 1f - (float)i / (PilotController.MaxSamples - 1);
                float px    = xFrac * r.width;

                // Helm and current headings: 0° at top, 360° at bottom.
                float gy = controller.GoalHistory[idx] / 360f * r.height;
                plot.Quad(px, gy, 2, 2, GoalDot);

                float cy = controller.CurrentHistory[idx] / 360f * r.height;
                plot.Quad(px, cy, 2, 2, CurrentDot);

                // PID output: 0 = middle; positive (port correction) = up.
                float outNorm = 0.5f - controller.OutputHistory[idx] / (2f * GraphOutputMax);
                float oy = Mathf.Clamp01(outNorm) * r.height;
                plot.Quad(px, oy, 2, 2, Color.red);
            }
        }

        private static Texture2D BuildCircleRing()
        {
            var   tex    = new Texture2D(CircleSize, CircleSize);
            var   pixels = new Color[CircleSize * CircleSize];
            int   outerSq = CircleRadius * CircleRadius;
            int   innerSq = (CircleRadius - 5) * (CircleRadius - 5);
            Color ring    = new Color(0.7f, 0.7f, 0.7f, 1f);
            Color spoke   = new Color(0.45f, 0.45f, 0.45f, 0.7f);

            // Radial spokes every 22.5° (16 total), drawn before the ring so the ring paints on top.
            int spokeEnd = CircleRadius - 6;
            for (int tick = 0; tick < 16; tick++)
            {
                float angle = tick * 22.5f * Mathf.Deg2Rad;
                float cosA  = Mathf.Cos(angle);
                float sinA  = Mathf.Sin(angle);
                for (int dist = 0; dist <= spokeEnd; dist++)
                {
                    int px = CircleRadius + Mathf.RoundToInt(dist * cosA);
                    int py = CircleRadius + Mathf.RoundToInt(dist * sinA);
                    if ((uint)px < CircleSize && (uint)py < CircleSize)
                        pixels[py * CircleSize + px] = spoke;
                }
            }

            // Ring drawn on top so it cleanly terminates the spokes.
            for (int y = 0; y < CircleSize; y++)
            for (int x = 0; x < CircleSize; x++)
            {
                int dx = x - CircleRadius, dy = y - CircleRadius;
                int distSq = dx * dx + dy * dy;
                if (distSq >= innerSq && distSq <= outerSq)
                    pixels[y * CircleSize + x] = ring;
            }

            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }

        /// <summary>
        /// Coloured rectangles (the compass dots and wind line, the history graph's samples) drawn as one mesh,
        /// positioned like IMGUI rects: x right and y down from the top left of the graphic.
        /// </summary>
        private sealed class PilotingPlot : MaskableGraphic
        {
            internal Action<PilotingPlot> Draw;
            private VertexHelper _vh;

            protected override void OnPopulateMesh(VertexHelper vh)
            {
                vh.Clear();
                if (Draw == null) return;
                _vh = vh;
                Draw(this);
                _vh = null;
            }

            internal void Quad(float x, float y, float w, float h, Color32 c)
            {
                if (_vh == null) return;
                Rect r = rectTransform.rect;
                float left = r.xMin + x, top = r.yMax - y;
                int start = _vh.currentVertCount;
                _vh.AddVert(new Vector3(left, top - h), c, Vector2.zero);
                _vh.AddVert(new Vector3(left, top), c, Vector2.zero);
                _vh.AddVert(new Vector3(left + w, top), c, Vector2.zero);
                _vh.AddVert(new Vector3(left + w, top - h), c, Vector2.zero);
                _vh.AddTriangle(start, start + 1, start + 2);
                _vh.AddTriangle(start + 2, start + 3, start);
            }
        }

        private sealed class CompassClick : MonoBehaviour, IPointerDownHandler
        {
            internal PilotingWindow Owner;

            public void OnPointerDown(PointerEventData e)
            {
                var rect = (RectTransform)transform;
                if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, e.position, e.pressEventCamera, out var local))
                    return;
                Rect r = rect.rect;
                Owner.OnCompassClick(new Vector2(local.x - r.xMin, r.yMax - local.y));
            }
        }
    }
}
