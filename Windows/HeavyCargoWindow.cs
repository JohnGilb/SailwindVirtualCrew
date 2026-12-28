using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Where heavy cargo starts: every type of goods in the player's game, densest at the top. Click the last one that is to
    /// count as heavy. Opened from the parts of the cargo area in the Supercargo window.
    /// </summary>
    public sealed class HeavyCargoWindow : KitWindow
    {
        public override string WindowKey => "HeavyCargoWindow";
        protected override string Title => "Heavy Cargo";
        protected override Rect DefaultRect => new Rect(540, 260, 360, 440);
        protected override float PinnedHeight => 58f;
        // The goods can't be read before the game has them.
        protected override int StructureVersion => CargoKindOf.Goods.Count;

        private sealed class GoodRow
        {
            internal CargoDensity Good;
            internal KitButton Name;
            internal KitLabel Density, Heavy;
        }

        private readonly List<GoodRow> _rows = new List<GoodRow>();
        private bool _shown, _find;

        protected override void Update()
        {
            if (showWindow != _shown)
            {
                _shown = showWindow;
                if (showWindow)
                {
                    CargoKindOf.ReadGoods();
                    RequestRebuild();
                }
            }
            base.Update();
        }

        protected override void BuildPinned(KitPanel pinned) =>
            pinned.Label("Click the goods that Heavy starts at.\nWeights are pounds per cubic metre.");

        protected override void Build(KitPanel body)
        {
            _rows.Clear();
            foreach (var good in CargoKindOf.Goods)
            {
                var row = body.Row();
                var made = new GoodRow { Good = good };
                made.Name = row.Button(Caption(good.Name), () => Plugin.HeavyStartsAt.Value = good.Name);
                made.Density = row.Label(good.Density.ToString("0"), anchor: TextAnchor.MiddleRight);
                made.Density.Size(width: 64f, flexibleWidth: 0f);
                made.Heavy = row.Label("");
                made.Heavy.Size(width: 72f, flexibleWidth: 0f);
                _rows.Add(made);
            }
            if (_rows.Count == 0)
                body.Label("No goods to list yet.");
            _find = true;
        }

        protected override void Refresh()
        {
            float line = CargoKindOf.HeavyLine;
            GoodRow last = null, chosen = null;
            foreach (var row in _rows)
            {
                bool heavy = row.Good.Density >= line;
                row.Heavy.Set(heavy ? "Heavy" : "");
                row.Name.Selected = false;
                if (!heavy)
                    continue;
                last = row;
                if (string.Equals(row.Good.Name, Plugin.HeavyStartsAt.Value.Trim(), System.StringComparison.OrdinalIgnoreCase))
                    chosen = row;
            }
            // When the goods chosen aren't in the game, the last that is heavy without them.
            last = chosen ?? last;
            if (last == null)
                return;
            last.Name.Selected = true;
            if (_find)
            {
                _find = false;
                ScrollIntoView(last.Name.Rect);
            }
        }

        internal static string Caption(string name) =>
            string.IsNullOrEmpty(name) ? "?" : char.ToUpper(name[0]) + name.Substring(1);
    }
}
