using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace W11DI.Inf
{
    /// <summary>One line of an INF section: "key = value" or a bare value.</summary>
    public sealed class InfLine
    {
        public string Key;            // null for a line without '='
        public string Value;          // raw text after '=' (or the whole line)
        public List<string> Values;   // Value split at commas outside quotes, trimmed and unquoted
    }

    /// <summary>
    /// A small, forgiving INF reader: sections, key/value lines, comments, line continuation and
    /// [Strings] substitution. It reads what the driver-matching needs, not the whole INF language.
    /// </summary>
    public sealed class InfFile
    {
        private readonly Dictionary<string, List<InfLine>> sections =
            new Dictionary<string, List<InfLine>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> strings =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public IEnumerable<string> SectionNames { get { return sections.Keys; } }

        public List<InfLine> Section(string name)
        {
            List<InfLine> list;
            return sections.TryGetValue(name, out list) ? list : null;
        }

        public string GetValue(string section, string key)
        {
            var lines = Section(section);
            if (lines == null) return null;
            foreach (var l in lines)
                if (l.Key != null && l.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) return l.Value;
            return null;
        }

        public static InfFile Load(string path)
        {
            return Parse(Decode(File.ReadAllBytes(path)));
        }

        /// <summary>INFs come as UTF-16 (with or without BOM), UTF-8 with BOM, or the ANSI code page.</summary>
        public static string Decode(byte[] b)
        {
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
            if (b.Length >= 4 && b[0] != 0 && b[1] == 0 && b[3] == 0) return Encoding.Unicode.GetString(b);
            return Encoding.Default.GetString(b);
        }

        public static InfFile Parse(string text)
        {
            var inf = new InfFile();
            List<InfLine> current = null;
            var raw = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var pending = new StringBuilder();
            foreach (var rawLine in raw)
            {
                string line = StripComment(rawLine).TrimEnd();
                if (line.EndsWith("\\", StringComparison.Ordinal))
                {
                    // A trailing backslash joins the next line to this one.
                    pending.Append(line, 0, line.Length - 1).Append(' ');
                    continue;
                }
                pending.Append(line);
                string full = pending.ToString().Trim();
                pending.Clear();
                if (full.Length == 0) continue;

                if (full[0] == '[')
                {
                    int end = full.IndexOf(']');
                    string name = (end > 0 ? full.Substring(1, end - 1) : full.Substring(1)).Trim();
                    if (!inf.sections.TryGetValue(name, out current))
                    {
                        current = new List<InfLine>();
                        inf.sections[name] = current;
                    }
                    continue;
                }
                if (current == null) continue;

                var il = new InfLine();
                int eq = IndexOutsideQuotes(full, '=');
                if (eq >= 0)
                {
                    il.Key = Unquote(full.Substring(0, eq).Trim());
                    il.Value = full.Substring(eq + 1).Trim();
                }
                else
                {
                    il.Value = full;
                }
                il.Values = SplitList(il.Value);
                current.Add(il);
            }
            inf.LoadStrings();
            return inf;
        }

        private void LoadStrings()
        {
            // [Strings] first; keys it lacks come from the US English section, then from any other language.
            var order = new List<string>();
            foreach (var name in sections.Keys)
                if (name.Equals("Strings", StringComparison.OrdinalIgnoreCase)) order.Insert(0, name);
            foreach (var name in sections.Keys)
                if (name.Equals("Strings.0409", StringComparison.OrdinalIgnoreCase)) order.Add(name);
            foreach (var name in sections.Keys)
                if (name.StartsWith("Strings.", StringComparison.OrdinalIgnoreCase) && !order.Contains(name)) order.Add(name);

            foreach (var name in order)
                foreach (var l in sections[name])
                    if (l.Key != null && !strings.ContainsKey(l.Key))
                        strings[l.Key] = Unquote(l.Value);
        }

        /// <summary>Replaces %token% with its [Strings] value; %% stands for a single percent sign.</summary>
        public string Expand(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf('%') < 0) return s;
            var sb = new StringBuilder();
            int i = 0;
            while (i < s.Length)
            {
                if (s[i] != '%') { sb.Append(s[i]); i++; continue; }
                int end = s.IndexOf('%', i + 1);
                if (end < 0) { sb.Append(s, i, s.Length - i); break; }
                if (end == i + 1) { sb.Append('%'); i += 2; continue; }
                string token = s.Substring(i + 1, end - i - 1);
                string val;
                if (strings.TryGetValue(token, out val)) sb.Append(val);
                else sb.Append(s, i, end - i + 1);
                i = end + 1;
            }
            return sb.ToString();
        }

        internal static string StripComment(string line)
        {
            bool inQuote = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"') inQuote = !inQuote;
                else if (c == ';' && !inQuote) return line.Substring(0, i);
            }
            return line;
        }

        internal static int IndexOutsideQuotes(string s, char ch)
        {
            bool inQuote = false;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '"') inQuote = !inQuote;
                else if (s[i] == ch && !inQuote) return i;
            }
            return -1;
        }

        internal static List<string> SplitList(string value)
        {
            var list = new List<string>();
            if (value == null) return list;
            bool inQuote = false;
            int start = 0;
            for (int i = 0; i <= value.Length; i++)
            {
                if (i < value.Length && value[i] == '"') { inQuote = !inQuote; continue; }
                if (i == value.Length || (value[i] == ',' && !inQuote))
                {
                    list.Add(Unquote(value.Substring(start, i - start).Trim()));
                    start = i + 1;
                }
            }
            return list;
        }

        internal static string Unquote(string s)
        {
            if (s == null) return null;
            s = s.Trim();
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
                return s.Substring(1, s.Length - 2).Replace("\"\"", "\"");
            return s;
        }
    }
}
