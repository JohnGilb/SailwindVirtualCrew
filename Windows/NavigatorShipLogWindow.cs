using System;
using System.Collections.Generic;
using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    public sealed class NavigatorShipLogWindow : KitWindow
    {
        public override string WindowKey => "NavigatorShipLogWindow";
        protected override string Title => "Ship Log";
        protected override Rect DefaultRect => new Rect(1140, 80, 450, 420);
        protected override float RefreshSeconds => 0.5f;
        // A table of fixed-width columns: only its height is worth changing.
        protected override KitResize Resizable => KitResize.Vertical;

        private const float NameWidth = 114f;
        private const float LatitudeWidth = 96f;
        private const float LongitudeWidth = 104f;
        private const float SamplesWidth = 92f;

        private static readonly Comparison<NavigatorShipLogEntrySaveData> NewestFirst = (a, b) =>
            Core.NavigationRules.FixHours(b).CompareTo(Core.NavigationRules.FixHours(a));

        // The positioned entries, newest first; refreshed from the manager each refresh.
        private readonly List<NavigatorShipLogEntrySaveData> _entries = new List<NavigatorShipLogEntrySaveData>();
        private readonly List<KitLabel[]> _rows = new List<KitLabel[]>();
        private int _builtCount = -1;

        // Called by the Navigator Map's "Ship Log" button.
        public void ToggleVisible() => ToggleWindow();

        protected override void Build(KitPanel body)
        {
            _rows.Clear();
            CollectEntries();
            _builtCount = _entries.Count;
            body.Space(4);

            if (_entries.Count == 0)
            {
                body.Label("No ship positions logged.", KitTextStyle.Body, TextAnchor.MiddleCenter);
                return;
            }

            Row(body, "Sight", "Latitude", "Longitude", "Samples");
            for (int i = 0; i < _entries.Count; i++)
                _rows.Add(Row(body, "", "", "", ""));
            ShowEntries();
        }

        protected override void Refresh()
        {
            CollectEntries();
            if (_entries.Count != _builtCount)
            {
                RequestRebuild();
                return;
            }
            ShowEntries();
        }

        private void CollectEntries()
        {
            _entries.Clear();
            var log = VirtualCrewManager.Instance.NavigatorShipLog;
            for (int i = 0; i < log.Count; i++)
            {
                var entry = log[i];
                if (entry != null && entry.HasPosition)
                    _entries.Add(entry);
            }
            // Stable newest-first order (List.Sort is not stable; keep log order within a day as OrderByDescending did).
            InsertionSort(_entries);
        }

        private static void InsertionSort(List<NavigatorShipLogEntrySaveData> list)
        {
            for (int i = 1; i < list.Count; i++)
            {
                var item = list[i];
                int j = i - 1;
                while (j >= 0 && NewestFirst(list[j], item) > 0)
                {
                    list[j + 1] = list[j];
                    j--;
                }
                list[j + 1] = item;
            }
        }

        private void ShowEntries()
        {
            for (int i = 0; i < _rows.Count && i < _entries.Count; i++)
            {
                var entry = _entries[i];
                var row = _rows[i];
                row[0].Set(Core.NavigationRules.TrackLabel(entry));
                row[1].Set(FormatLatitude(entry.Latitude));
                row[2].Set(FormatLongitude(entry.Longitude));
                row[3].Set(entry.latitudeCount + "/" + entry.longitudeCount);
            }
        }

        private static KitLabel[] Row(KitPanel body, string day, string latitude, string longitude, string samples)
        {
            var row = body.Row();
            row.Go.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
            return new[]
            {
                Cell(row, day, NameWidth),
                Cell(row, latitude, LatitudeWidth),
                Cell(row, longitude, LongitudeWidth),
                Cell(row, samples, SamplesWidth),
            };
        }

        private static KitLabel Cell(KitPanel row, string text, float width)
        {
            var label = row.Label(text, KitTextStyle.Body, TextAnchor.MiddleLeft);
            label.Size(width: width);
            return label;
        }

        private static string FormatLatitude(float latitude)
        {
            return FormatCoordinate(latitude, "N", "S");
        }

        private static string FormatLongitude(float longitude)
        {
            return FormatCoordinate(longitude, "E", "W");
        }

        private static string FormatCoordinate(float value, string positiveHemisphere, string negativeHemisphere)
        {
            string hemisphere = value < 0f ? negativeHemisphere : positiveHemisphere;
            return Math.Abs(value).ToString("0.00") + " " + hemisphere;
        }
    }
}
