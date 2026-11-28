using System.Globalization;
using System.Text;

namespace SailwindVirtualCrew
{
    // Minimal single-line JSON object builder for diagnostic log records.
    internal sealed class DiagJson
    {
        private readonly StringBuilder _sb = new StringBuilder(256);
        private bool _first = true;
        private bool _closed;

        private DiagJson() { _sb.Append('{'); }

        // Every record starts with its kind and game time, in that order.
        internal static DiagJson Record(string kind, double gameHours)
        {
            var json = new DiagJson();
            json.Str("k", kind);
            json.Num("g", gameHours, 4);
            return json;
        }

        internal static DiagJson Object() => new DiagJson();

        internal DiagJson Str(string name, string value)
        {
            Key(name);
            AppendString(_sb, value);
            return this;
        }

        internal DiagJson Num(string name, double value, int decimals = 1)
        {
            Key(name);
            AppendNumber(_sb, value, decimals);
            return this;
        }

        internal DiagJson Int(string name, long value)
        {
            Key(name);
            _sb.Append(value.ToString(CultureInfo.InvariantCulture));
            return this;
        }

        internal DiagJson Bool(string name, bool value)
        {
            Key(name);
            _sb.Append(value ? "true" : "false");
            return this;
        }

        internal DiagJson Null(string name)
        {
            Key(name);
            _sb.Append("null");
            return this;
        }

        // Value must already be valid JSON (an array, object or literal).
        internal DiagJson Raw(string name, string json)
        {
            Key(name);
            _sb.Append(json);
            return this;
        }

        public override string ToString()
        {
            if (!_closed)
            {
                _sb.Append('}');
                _closed = true;
            }
            return _sb.ToString();
        }

        private void Key(string name)
        {
            if (!_first)
                _sb.Append(',');
            _first = false;
            AppendString(_sb, name);
            _sb.Append(':');
        }

        internal static void AppendNumber(StringBuilder sb, double value, int decimals)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                sb.Append("null");
                return;
            }

            sb.Append(System.Math.Round(value, decimals).ToString("0.####", CultureInfo.InvariantCulture));
        }

        internal static void AppendString(StringBuilder sb, string value)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }

            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ')
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
