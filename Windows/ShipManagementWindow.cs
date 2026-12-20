using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Ship Management: which of the crew serve on which of the player's vessels. A row per crewman on the roster, a
    /// column per vessel the player owns; a ticked cell means that crewman is aboard (and working) while that vessel
    /// is the active one. Everyone serves everywhere until left off. Crew left off the active vessel vanish at once
    /// (dropping what they were doing) and are frozen as they were; put back on, they appear at their rest spot. Pay
    /// does not change: the whole roster is paid wherever they serve.
    /// One posted to a ship (docs/Flotilla.md) serves on her and no other, whatever the ticks; "with you" is everyone else.
    /// </summary>
    public sealed class ShipManagementWindow : KitWindow
    {
        public override string WindowKey => "ShipManagementWindow";
        protected override string Title => "Ship Management";

        private const float NameWidth = 250f;
        private const float RowButtonWidth = 26f;
        private const float PostWidth = 120f;
        // Everything left of the ships' columns.
        private const float LeftWidth = NameWidth + 2f * (RowButtonWidth + 4f) + PostWidth + 4f;
        private const float ColumnWidth = 124f;
        private const float SmallestWidth = 380f;
        private const float RowHeight = 24f;

        protected override Rect DefaultRect
        {
            get
            {
                int columns = Mathf.Max(1, _vessels.Count);
                float width = Mathf.Max(SmallestWidth, LeftWidth + columns * (ColumnWidth + 4f) + 24f);
                return new Rect(300, 60, width, 460);
            }
        }

        // The matrix's columns are fixed, so a wider window would only add empty space: the width follows the ships.
        protected override KitResize Resizable => KitResize.Vertical;

        // Ship names (two lines: name, then how many are aboard), the column's All / None buttons and its Fill button.
        protected override float PinnedHeight => 102f;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        // The vessels and crew the widgets were built for, worked out in StructureVersion (cheap) and kept for Build.
        private readonly List<string> _vessels = new List<string>();
        private readonly List<Crewman> _crew = new List<Crewman>();

        private readonly List<KitLabel> _vesselHeaders = new List<KitLabel>();
        private readonly List<KitLabel> _rowNames = new List<KitLabel>();
        private readonly List<KitButton> _posts = new List<KitButton>();
        private readonly List<KitToggle[]> _cells = new List<KitToggle[]>();
        private KitLabel _gaps;

        protected override int StructureVersion
        {
            get
            {
                Collect();
                int hash = 17;
                foreach (var key in _vessels)
                    hash = hash * 31 + key.GetHashCode();
                hash = hash * 31 + _crew.Count;
                foreach (var c in _crew)
                    hash = hash * 31 + RuntimeHelpers.GetHashCode(c);
                return hash;
            }
        }

        private void Collect()
        {
            _vessels.Clear();
            foreach (var top in VesselIdentity.OwnedVessels())
            {
                string key = VesselIdentity.KeyFor(top);
                if (!string.IsNullOrEmpty(key) && !_vessels.Contains(key))
                    _vessels.Add(key);
            }
            _crew.Clear();
            _crew.AddRange(Manager.Roster.All);
        }

        protected override void BuildPinned(KitPanel pinned)
        {
            _vesselHeaders.Clear();
            var names = FixedRow(pinned);
            names.Label("Crew  (+ / − : every ship)", KitTextStyle.Body, TextAnchor.MiddleLeft)
                .Size(height: 40f, width: LeftWidth);
            foreach (var key in _vessels)
            {
                var header = names.Label("", KitTextStyle.Body, TextAnchor.MiddleCenter);
                header.Size(height: 40f, width: ColumnWidth);
                header.Text.fontSize = 12;
                _vesselHeaders.Add(header);
            }

            var bulk = FixedRow(pinned);
            bulk.Label("Whole ship:", KitTextStyle.Plain, TextAnchor.MiddleRight)
                .Size(height: 22f, width: LeftWidth);
            foreach (var key in _vessels)
            {
                var vesselKey = key;
                var cell = FixedRow(bulk, 2f);
                cell.Size(width: ColumnWidth);
                cell.Button("All", () => SetVessel(vesselKey, true), (ColumnWidth - 2f) / 2f);
                cell.Button("None", () => SetVessel(vesselKey, false), (ColumnWidth - 2f) / 2f);
            }

            var fill = FixedRow(pinned);
            fill.Label("Post the crew she needs, from those with you:", KitTextStyle.Plain, TextAnchor.MiddleRight)
                .Size(height: 22f, width: LeftWidth);
            foreach (var key in _vessels)
            {
                var vesselKey = key;
                fill.Button("Fill", () => Fill(vesselKey), ColumnWidth);
            }
        }

        protected override void Build(KitPanel body)
        {
            _rowNames.Clear();
            _posts.Clear();
            _cells.Clear();
            _gaps = null;

            if (_vessels.Count == 0)
            {
                body.Label("No vessels of yours found. Board one of your ships.", KitTextStyle.Plain);
                return;
            }
            if (_crew.Count == 0)
            {
                body.Label("No crew on the roster. Hire crew from a port trader.", KitTextStyle.Plain);
                return;
            }

            foreach (var crewman in _crew)
            {
                var c = crewman;
                var row = FixedRow(body);
                var name = row.Label("", KitTextStyle.Small, TextAnchor.MiddleLeft);
                name.Size(height: RowHeight, width: NameWidth);
                OneLine(name);
                _rowNames.Add(name);
                row.Button("+", () => SetCrewman(c, true), RowButtonWidth);
                row.Button("−", () => SetCrewman(c, false), RowButtonWidth);
                _posts.Add(row.Button("", () => CyclePost(c), PostWidth));

                var cells = new KitToggle[_vessels.Count];
                for (int i = 0; i < _vessels.Count; i++)
                {
                    string key = _vessels[i];
                    var toggle = row.Toggle("", Manager.IsCrewActiveOnVessel(c, key), on => Manager.SetCrewActiveOnVessel(c, key, on));
                    toggle.Size(height: RowHeight, width: ColumnWidth);
                    cells[i] = toggle;
                }
                _cells.Add(cells);
            }

            body.Space(6);
            _gaps = body.Label("", KitTextStyle.Small, TextAnchor.UpperLeft);
            body.Label("Ticked crew serve aboard while that ship is the one you are on. Everyone on the roster is "
                       + "paid, whichever ship they serve on. One posted to a ship serves on her alone.", KitTextStyle.Small, TextAnchor.UpperLeft);
        }

        protected override void Refresh()
        {
            var mgr = Manager;
            string active = mgr.CurrentVesselKey;

            for (int i = 0; i < _vesselHeaders.Count && i < _vessels.Count; i++)
            {
                string key = _vessels[i];
                int aboard = _crew.Count(c => mgr.IsCrewActiveOnVessel(c, key));
                bool isActive = key == active;
                _vesselHeaders[i].Set((isActive ? "► " : "") + mgr.Vessels.DisplayName(key) + "\n" + aboard + "/" + _crew.Count + " aboard");
                _vesselHeaders[i].Color = isActive ? KitTheme.ButtonSelected : (Color?)null;
            }

            for (int r = 0; r < _rowNames.Count && r < _crew.Count; r++)
            {
                var c = _crew[r];
                _rowNames[r].Set(c.Name + "  (" + c.RoleInfo.DisplayName + ")");
                string posted = mgr.Vessels.PostedVessel(c.Id);
                _posts[r].Set(posted == null ? "with you" : mgr.Vessels.DisplayName(posted));
                _posts[r].Selected = posted != null;
                var cells = _cells[r];
                for (int i = 0; i < cells.Length; i++)
                    cells[i].Value = mgr.IsCrewActiveOnVessel(c, _vessels[i]);
            }

            if (_gaps != null)
                _gaps.Set(RoleGaps(mgr));
        }

        // Roles someone on the roster fills that a ship would sail without (a ship with nobody aboard says so).
        private string RoleGaps(VirtualCrewManager mgr)
        {
            var roles = _crew.Select(c => c.RoleId).Distinct().ToList();
            var lines = new List<string>();
            foreach (var key in _vessels)
            {
                var aboard = _crew.Where(c => mgr.IsCrewActiveOnVessel(c, key)).ToList();
                string name = mgr.Vessels.DisplayName(key);
                if (aboard.Count == 0)
                {
                    lines.Add(name + ": nobody aboard.");
                    continue;
                }
                var missing = roles.Where(role => !aboard.Any(c => c.RoleId == role))
                    .Select(role => _crew.First(c => c.RoleId == role).RoleInfo.DisplayName)
                    .ToList();
                if (missing.Count > 0)
                    lines.Add(name + ": no " + string.Join(", ", missing.ToArray()) + " aboard.");
                if (_crew.Any(c => mgr.Vessels.PostedVessel(c.Id) == key))
                {
                    string needs = FlotillaShips.Needs(key);
                    lines.Add(name + (needs == null ? ": crewed to sail on her own." : ": needs " + needs + " to sail on her own."));
                }
            }
            return lines.Count == 0 ? "Every role on the roster is covered on every ship." : string.Join("\n", lines.ToArray());
        }

        private static readonly Core.CommandSource Source = Core.CommandSource.Player("Ship Management");

        private static bool TryPost(Crewman c, string key, out string reason) => CrewCommands.PostCrew(Source, c, key, out reason);

        // The next ship that can take them, round to "with you".
        private void CyclePost(Crewman c)
        {
            var stops = new List<string>(_vessels) { null };
            int at = stops.IndexOf(Manager.Vessels.PostedVessel(c.Id));
            string reason = null;
            for (int i = 1; i < stops.Count; i++)
            {
                string key = stops[((at < 0 ? stops.Count - 1 : at) + i) % stops.Count];
                if (TryPost(c, key, out string why))
                {
                    reason = null;
                    break;
                }
                reason = reason ?? why;
            }
            if (reason != null)
                NotificationUi.instance?.ShowNotification(reason);
            AfterInput();
        }

        private void Fill(string key)
        {
            var spare = _crew.Where(c => Manager.Vessels.PostedVessel(c.Id) == null);
            string reason = null;
            foreach (var c in Core.FlotillaCrewRules.Fill(FlotillaShips.SizeOf(key), FlotillaShips.PostedTo(key), spare))
                if (!TryPost(c, key, out string why))
                    reason = reason ?? why;
            if (reason != null)
                NotificationUi.instance?.ShowNotification(reason);
            AfterInput();
        }

        private void SetVessel(string key, bool active)
        {
            foreach (var c in _crew.ToList())
                Manager.SetCrewActiveOnVessel(c, key, active);
            AfterInput();
        }

        private void SetCrewman(Crewman c, bool active)
        {
            foreach (var key in _vessels.ToList())
                Manager.SetCrewActiveOnVessel(c, key, active);
            AfterInput();
        }

        // A name on one line, so a long one never spills into the rows below.
        private static void OneLine(KitLabel label) => label.Text.horizontalOverflow = HorizontalWrapMode.Overflow;

        // A row whose fixed-width widgets keep their widths.
        private static KitPanel FixedRow(KitPanel parent, float spacing = 4f)
        {
            var row = parent.Row(spacing);
            row.Go.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
            return row;
        }
    }
}
