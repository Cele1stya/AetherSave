using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AetherSave.Core
{
    /// <summary>
    /// Zero-dependency recursive JSON parser and serializer compatible with both .NET Framework 4.8 and .NET 8/10.
    /// Parses objects into Dictionary&lt;string, object&gt; and arrays into List&lt;object&gt;.
    /// </summary>
    public static class JsonLite
    {
        public static object Parse(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            int index = 0;
            // Strip UTF-8 BOM if present
            if (json.Length > 0 && json[0] == '\uFEFF') index = 1;
            return ParseValue(json, ref index);
        }

        public static string Stringify(object obj, bool pretty = false)
        {
            StringBuilder sb = new StringBuilder();
            WriteValue(sb, obj, pretty, 0);
            return sb.ToString();
        }

        private static void SkipWhitespace(string s, ref int i)
        {
            while (i < s.Length)
            {
                char c = s[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') i++;
                else break;
            }
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWhitespace(s, ref i);
            if (i >= s.Length) return null;
            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (c == 't' || c == 'f') return ParseBool(s, ref i);
            if (c == 'n') return ParseNull(s, ref i);
            if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber(s, ref i);
            throw new FormatException("Unexpected character '" + c + "' at position " + i);
        }

        private static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            Dictionary<string, object> dict = new Dictionary<string, object>();
            i++; // skip '{'
            while (true)
            {
                SkipWhitespace(s, ref i);
                if (i >= s.Length) throw new FormatException("Unterminated JSON object.");
                if (s[i] == '}') { i++; break; }
                if (s[i] == ',') { i++; continue; }

                string key = (s[i] == '"') ? ParseString(s, ref i) : ParseUnquotedKey(s, ref i);
                SkipWhitespace(s, ref i);
                if (i >= s.Length || s[i] != ':')
                    throw new FormatException("Expected ':' after key '" + key + "' at position " + i);
                i++; // skip ':'
                object val = ParseValue(s, ref i);
                dict[key] = val;
            }
            return dict;
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            List<object> list = new List<object>();
            i++; // skip '['
            while (true)
            {
                SkipWhitespace(s, ref i);
                if (i >= s.Length) throw new FormatException("Unterminated JSON array.");
                if (s[i] == ']') { i++; break; }
                if (s[i] == ',') { i++; continue; }

                object val = ParseValue(s, ref i);
                list.Add(val);
            }
            return list;
        }

        private static string ParseString(string s, ref int i)
        {
            if (s[i] != '"') throw new FormatException("Expected '\"' at position " + i);
            i++;
            StringBuilder sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c == '\\')
                {
                    if (i >= s.Length) break;
                    char esc = s[i++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 <= s.Length)
                            {
                                string hex = s.Substring(i, 4);
                                i += 4;
                                int code = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                                sb.Append((char)code);
                            }
                            break;
                        default: sb.Append(esc); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            throw new FormatException("Unterminated JSON string.");
        }

        private static string ParseUnquotedKey(string s, ref int i)
        {
            // Supports Easy Save 3 unquoted numeric/enum dictionary keys like {0:false,1:true}
            int start = i;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == ':' || c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '}' || c == ',')
                    break;
                i++;
            }
            if (i == start)
                throw new FormatException("Expected object key at position " + i);
            return s.Substring(start, i - start);
        }

        private static object ParseBool(string s, ref int i)
        {
            if (i + 4 <= s.Length && s.Substring(i, 4) == "true") { i += 4; return true; }
            if (i + 5 <= s.Length && s.Substring(i, 5) == "false") { i += 5; return false; }
            throw new FormatException("Invalid boolean at position " + i);
        }

        private static object ParseNull(string s, ref int i)
        {
            if (i + 4 <= s.Length && s.Substring(i, 4) == "null") { i += 4; return null; }
            throw new FormatException("Invalid null at position " + i);
        }

        private static object ParseNumber(string s, ref int i)
        {
            int start = i;
            bool isFloat = false;
            if (s[i] == '-') i++;
            while (i < s.Length)
            {
                char c = s[i];
                if (c >= '0' && c <= '9') { i++; }
                else if (c == '.' || c == 'e' || c == 'E' || c == '+') { isFloat = true; i++; }
                else if (c == '-' && i > start) { isFloat = true; i++; }
                else break;
            }
            string numStr = s.Substring(start, i - start);
            if (!isFloat)
            {
                long l;
                if (long.TryParse(numStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out l))
                    return l;
            }
            double d;
            if (double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                return d;
            return 0L;
        }

        private static void WriteValue(StringBuilder sb, object val, bool pretty, int indent)
        {
            if (val == null) { sb.Append("null"); return; }
            if (val is bool) { sb.Append(((bool)val) ? "true" : "false"); return; }
            if (val is string) { WriteString(sb, (string)val); return; }
            if (val is int || val is long || val is short || val is byte || val is uint || val is ulong)
            {
                sb.Append(Convert.ToString(val, CultureInfo.InvariantCulture));
                return;
            }
            if (val is float || val is double || val is decimal)
            {
                double d = Convert.ToDouble(val, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("0");
                else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }

            IDictionary dict = val as IDictionary;
            if (dict != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry entry in dict)
                {
                    if (!first) sb.Append(',');
                    if (pretty) { sb.Append("\n"); AppendIndent(sb, indent + 1); }
                    WriteString(sb, Convert.ToString(entry.Key));
                    sb.Append(pretty ? ": " : ":");
                    WriteValue(sb, entry.Value, pretty, indent + 1);
                    first = false;
                }
                if (!first && pretty) { sb.Append("\n"); AppendIndent(sb, indent); }
                sb.Append('}');
                return;
            }

            IEnumerable list = val as IEnumerable;
            if (list != null)
            {
                sb.Append('[');
                bool first = true;
                foreach (object item in list)
                {
                    if (!first) sb.Append(',');
                    if (pretty) { sb.Append("\n"); AppendIndent(sb, indent + 1); }
                    WriteValue(sb, item, pretty, indent + 1);
                    first = false;
                }
                if (!first && pretty) { sb.Append("\n"); AppendIndent(sb, indent); }
                sb.Append(']');
                return;
            }

            // Reflection fallback for plain DTO classes
            var fields = val.GetType().GetFields();
            sb.Append('{');
            bool firstField = true;
            for (int f = 0; f < fields.Length; f++)
            {
                var fi = fields[f];
                if (!fi.IsPublic || fi.IsStatic) continue;
                // Skip raw byte buffers in API payloads
                if (fi.FieldType == typeof(byte[])) continue;
                if (fi.Name == "ParsedRoot") continue;
                if (!firstField) sb.Append(',');
                if (pretty) { sb.Append("\n"); AppendIndent(sb, indent + 1); }
                WriteString(sb, char.ToLowerInvariant(fi.Name[0]) + fi.Name.Substring(1));
                sb.Append(pretty ? ": " : ":");
                WriteValue(sb, fi.GetValue(val), pretty, indent + 1);
                firstField = false;
            }
            if (!firstField && pretty) { sb.Append("\n"); AppendIndent(sb, indent); }
            sb.Append('}');
        }

        private static void AppendIndent(StringBuilder sb, int level)
        {
            for (int i = 0; i < level; i++) sb.Append("  ");
        }

        public static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            if (s != null)
            {
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    switch (c)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\b': sb.Append("\\b"); break;
                        case '\f': sb.Append("\\f"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (c < 0x20)
                                sb.AppendFormat("\\u{0:x4}", (int)c);
                            else
                                sb.Append(c);
                            break;
                    }
                }
            }
            sb.Append('"');
        }

        /// <summary>
        /// Updates a nested value inside a parsed JSON tree by dot/bracket path (e.g. "player.stats[0].gold").
        /// </summary>
        public static bool SetByPath(object root, string path, object newValue)
        {
            if (root == null || string.IsNullOrEmpty(path)) return false;
            List<string> tokens = TokenizePath(path);
            if (tokens.Count == 0) return false;

            object current = root;
            for (int i = 0; i < tokens.Count - 1; i++)
            {
                string tok = tokens[i];
                if (tok.StartsWith("[") && tok.EndsWith("]"))
                {
                    int idx = int.Parse(tok.Substring(1, tok.Length - 2), CultureInfo.InvariantCulture);
                    List<object> arr = current as List<object>;
                    if (arr == null || idx < 0 || idx >= arr.Count) return false;
                    current = arr[idx];
                }
                else
                {
                    Dictionary<string, object> obj = current as Dictionary<string, object>;
                    if (obj == null || !obj.ContainsKey(tok)) return false;
                    current = obj[tok];
                }
            }

            string last = tokens[tokens.Count - 1];
            if (last.StartsWith("[") && last.EndsWith("]"))
            {
                int idx = int.Parse(last.Substring(1, last.Length - 2), CultureInfo.InvariantCulture);
                List<object> arr = current as List<object>;
                if (arr == null || idx < 0 || idx >= arr.Count) return false;
                arr[idx] = newValue;
                return true;
            }
            else
            {
                Dictionary<string, object> obj = current as Dictionary<string, object>;
                if (obj == null || !obj.ContainsKey(last)) return false;
                obj[last] = newValue;
                return true;
            }
        }

        private static List<string> TokenizePath(string path)
        {
            List<string> tokens = new List<string>();
            StringBuilder cur = new StringBuilder();
            bool inBracket = false;
            bool escaped = false;
            for (int i = 0; i < path.Length; i++)
            {
                char c = path[i];
                if (escaped) { cur.Append(c); escaped = false; continue; }
                if (c == '\\') { escaped = true; continue; }
                if (!inBracket && c == '.')
                {
                    if (cur.Length > 0) { tokens.Add(cur.ToString()); cur.Length = 0; }
                }
                else if (!inBracket && c == '[')
                {
                    if (cur.Length > 0) { tokens.Add(cur.ToString()); cur.Length = 0; }
                    inBracket = true;
                    cur.Append('[');
                }
                else if (inBracket && c == ']')
                {
                    cur.Append(']');
                    tokens.Add(cur.ToString());
                    cur.Length = 0;
                    inBracket = false;
                }
                else
                {
                    cur.Append(c);
                }
            }
            if (cur.Length > 0) tokens.Add(cur.ToString());
            return tokens;
        }
    }
}
