using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace SailwindVirtualCrew.Core
{
    /// <summary>Reads a latitude or longitude as the Captain types it: 31.25, 31 15, 31° 15' N, S 4 30, -4.5.</summary>
    public static class CoordinateText
    {
        private static readonly Regex Form = new Regex(
            @"^(?<before>[NSEW])?\s*(?<sign>[+-])?\s*(?<deg>\d+(?:[.,]\d+)?)\s*(?:°|º|deg(?:rees)?|d)?" +
            @"(?:[\s:]*(?<min>\d+(?:[.,]\d+)?)\s*(?:'|’|′|min(?:utes)?|m)?" +
            @"(?:[\s:]*(?<sec>\d+(?:[.,]\d+)?)\s*(?:""|”|″|''|sec(?:onds)?|s(?!\S))?)?)?\s*(?<after>[NSEW]|north|south|east|west)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>North and east are positive. False for anything that is not a coordinate of this kind.</summary>
        public static bool TryParse(string text, bool latitude, out float degrees)
        {
            degrees = 0f;
            var m = Form.Match((text ?? "").Trim().Replace('\u2212', '-'));
            if (!m.Success)
                return false;
            string before = m.Groups["before"].Value, after = m.Groups["after"].Value;
            // One way of saying which side, not two.
            if ((before.Length > 0 ? 1 : 0) + (after.Length > 0 ? 1 : 0) + (m.Groups["sign"].Success ? 1 : 0) > 1)
                return false;
            string side = (before + after).ToUpperInvariant();
            if (side.Length > 0 && (latitude ? "NS" : "EW").IndexOf(side[0]) < 0)
                return false;
            double deg = Number(m, "deg"), min = Number(m, "min"), sec = Number(m, "sec");
            bool parts = m.Groups["min"].Success;
            if (min >= 60 || sec >= 60 || parts && deg != Math.Floor(deg) || m.Groups["sec"].Success && min != Math.Floor(min))
                return false;
            double value = deg + min / 60 + sec / 3600;
            if (value > (latitude ? 90 : 180))
                return false;
            bool negative = m.Groups["sign"].Value == "-" || side.Length > 0 && (side[0] == 'S' || side[0] == 'W');
            degrees = (float)(negative ? -value : value);
            return true;
        }

        private static double Number(Match m, string group) =>
            m.Groups[group].Success ? double.Parse(m.Groups[group].Value.Replace(',', '.'), CultureInfo.InvariantCulture) : 0;
    }
}
