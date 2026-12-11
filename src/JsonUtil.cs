using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CpaManager
{
    public static class JsonUtil
    {
        public static object Parse(string text)
        {
            if (text == null)
            {
                throw new FormatException("JSON 内容为空。");
            }
            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                text = text.Substring(1);
            }
            Parser parser = new Parser(text);
            object value = parser.ParseValue();
            parser.SkipWhitespace();
            if (!parser.AtEnd)
            {
                throw new FormatException("JSON 存在多余内容，位置 " + parser.Index);
            }
            return value;
        }

        public static Dictionary<string, object> ParseDict(string text)
        {
            object val = Parse(text);
            Dictionary<string, object> dict = val as Dictionary<string, object>;
            if (dict == null)
            {
                throw new FormatException("JSON 根节点必须是对象。");
            }
            return dict;
        }

        public static string Stringify(object value, bool indent)
        {
            StringBuilder sb = new StringBuilder(256);
            WriteValue(sb, value, indent ? 0 : -1);
            return sb.ToString();
        }

        public static string GetString(Dictionary<string, object> dict, string key, string fallback)
        {
            if (dict == null) return fallback;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return fallback;
            string s = val as string;
            return s != null ? s : fallback;
        }

        public static bool TryGetExactBool(Dictionary<string, object> dict, string key, out bool value)
        {
            value = false;
            if (dict == null) return false;
            object val;
            if (!dict.TryGetValue(key, out val) || !(val is bool)) return false;
            value = (bool)val;
            return true;
        }

        public static bool GetBool(Dictionary<string, object> dict, string key, bool fallback)
        {
            if (dict == null) return fallback;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return fallback;
            if (val is bool) return (bool)val;
            if (val is long) return (long)val != 0;
            if (val is int) return (int)val != 0;
            if (val is double) return Math.Abs((double)val) > double.Epsilon;
            if (val is string)
            {
                string s = ((string)val).Trim();
                if (s.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
                if (s.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
            }
            return fallback;
        }

        public static long? GetLong(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return null;
            if (val is long) return (long)val;
            if (val is int) return (long)(int)val;
            if (val is double)
            {
                double d = (double)val;
                if (Math.Floor(d) == d && d >= long.MinValue && d <= long.MaxValue) return (long)d;
            }
            return null;
        }

        public static double? GetDouble(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return null;
            if (val is double) return (double)val;
            if (val is long) return (double)(long)val;
            if (val is int) return (double)(int)val;
            return null;
        }

        public static int GetInt(Dictionary<string, object> dict, string key, int fallback)
        {
            long? l = GetLong(dict, key);
            if (l.HasValue && l.Value >= int.MinValue && l.Value <= int.MaxValue)
            {
                return (int)l.Value;
            }
            return fallback;
        }

        public static Dictionary<string, object> GetDict(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object val;
            if (!dict.TryGetValue(key, out val)) return null;
            return val as Dictionary<string, object>;
        }

        public static List<object> GetList(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object val;
            if (!dict.TryGetValue(key, out val)) return null;
            return val as List<object>;
        }

        public static object DeepClone(object value)
        {
            if (value == null) return null;
            Dictionary<string, object> dict = value as Dictionary<string, object>;
            if (dict != null)
            {
                Dictionary<string, object> copy = new Dictionary<string, object>(dict.Count, StringComparer.Ordinal);
                foreach (KeyValuePair<string, object> kv in dict)
                {
                    copy[kv.Key] = DeepClone(kv.Value);
                }
                return copy;
            }
            List<object> list = value as List<object>;
            if (list != null)
            {
                List<object> copy = new List<object>(list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    copy.Add(DeepClone(list[i]));
                }
                return copy;
            }
            return value;
        }

        public static bool JsonEquals(object a, object b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            Dictionary<string, object> da = a as Dictionary<string, object>;
            Dictionary<string, object> db = b as Dictionary<string, object>;
            if (da != null || db != null)
            {
                if (da == null || db == null || da.Count != db.Count) return false;
                foreach (KeyValuePair<string, object> kv in da)
                {
                    object other;
                    if (!db.TryGetValue(kv.Key, out other) || !JsonEquals(kv.Value, other)) return false;
                }
                return true;
            }
            List<object> la = a as List<object>;
            List<object> lb = b as List<object>;
            if (la != null || lb != null)
            {
                if (la == null || lb == null || la.Count != lb.Count) return false;
                for (int i = 0; i < la.Count; i++)
                {
                    if (!JsonEquals(la[i], lb[i])) return false;
                }
                return true;
            }
            if ((a is long || a is int) && (b is long || b is int))
            {
                return Convert.ToInt64(a) == Convert.ToInt64(b);
            }
            if ((a is double || a is long || a is int) && (b is double || b is long || b is int))
            {
                return Math.Abs(Convert.ToDouble(a) - Convert.ToDouble(b)) < 1e-12;
            }
            return a.Equals(b);
        }

        public static string BuildDefaultCliYaml(string apiKey)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("api-keys:");
            sb.AppendLine("- " + apiKey);
            sb.AppendLine("auth-dir: ./auth");
            sb.AppendLine("host: 127.0.0.1");
            sb.AppendLine("port: 8317");
            return sb.ToString();
        }

        public static void ParseSimpleCliYaml(string text, out string host, out int port)
        {
            if (text == null)
            {
                throw new FormatException("配置为空");
            }
            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                text = text.Substring(1);
            }
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            bool hasAnyMapping = false;
            bool inServer = false;
            int serverIndent = -1;
            string topHost = null;
            int? topPort = null;
            bool topHostInvalid = false;
            bool topPortInvalid = false;
            string serverHost = null;
            int? serverPort = null;
            bool serverHostInvalid = false;
            bool serverPortInvalid = false;
            bool hasServerKey = false;
            bool serverNotObject = false;

            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i];
                string stripped = StripYamlComment(raw);
                if (string.IsNullOrWhiteSpace(stripped)) continue;
                int indent = 0;
                while (indent < raw.Length && raw[indent] == ' ') indent++;
                if (indent < raw.Length && raw[indent] == '\t')
                {
                    throw new FormatException("YAML 缩进无效");
                }
                string trimmed = stripped.Trim();
                if (trimmed == "---" || trimmed == "...") continue;
                if (trimmed.StartsWith("-", StringComparison.Ordinal))
                {
                    if (inServer && indent <= serverIndent)
                    {
                        inServer = false;
                    }
                    continue;
                }

                if (inServer && indent <= serverIndent)
                {
                    inServer = false;
                }

                int colon = FindYamlColon(trimmed);
                if (colon <= 0)
                {
                    if (!inServer && indent == 0)
                    {
                        throw new FormatException("YAML 格式错误");
                    }
                    continue;
                }
                hasAnyMapping = true;
                string key = UnquoteYamlScalar(trimmed.Substring(0, colon).Trim());
                string valPart = trimmed.Substring(colon + 1).Trim();

                if (indent == 0)
                {
                    if (key == "server")
                    {
                        hasServerKey = true;
                        if (string.IsNullOrEmpty(valPart))
                        {
                            inServer = true;
                            serverIndent = indent;
                        }
                        else if (valPart.StartsWith("{", StringComparison.Ordinal) && valPart.EndsWith("}", StringComparison.Ordinal))
                        {
                            ParseInlineYamlServer(valPart, out serverHost, out serverPort, out serverHostInvalid, out serverPortInvalid);
                        }
                        else
                        {
                            serverNotObject = true;
                        }
                    }
                    else if (key == "host")
                    {
                        string parsedHost;
                        if (TryParseYamlString(valPart, out parsedHost)) topHost = parsedHost;
                        else topHostInvalid = true;
                    }
                    else if (key == "port")
                    {
                        int parsedPort;
                        if (TryParseYamlInt(valPart, out parsedPort)) topPort = parsedPort;
                        else topPortInvalid = true;
                    }
                }
                else if (inServer && indent <= serverIndent + 4)
                {
                    if (key == "host")
                    {
                        string parsedHost;
                        if (TryParseYamlString(valPart, out parsedHost)) serverHost = parsedHost;
                        else serverHostInvalid = true;
                    }
                    else if (key == "port")
                    {
                        int parsedPort;
                        if (TryParseYamlInt(valPart, out parsedPort)) serverPort = parsedPort;
                        else serverPortInvalid = true;
                    }
                }
            }

            if (!hasAnyMapping)
            {
                throw new InvalidOperationException("服务配置必须是 YAML 对象。");
            }
            if (hasServerKey)
            {
                if (serverNotObject)
                {
                    throw new InvalidOperationException("server 配置必须是对象。");
                }
                if (serverHostInvalid || serverPortInvalid)
                {
                    throw new InvalidOperationException("配置中的 host 必须是字符串，port 必须是 1～65535 的整数。");
                }
                host = serverHost != null ? serverHost : "";
                port = serverPort.HasValue ? serverPort.Value : 8317;
            }
            else
            {
                if (topHostInvalid || topPortInvalid)
                {
                    throw new InvalidOperationException("配置中的 host 必须是字符串，port 必须是 1～65535 的整数。");
                }
                host = topHost != null ? topHost : "";
                port = topPort.HasValue ? topPort.Value : 8317;
            }
            if (port < 1 || port > 65535)
            {
                throw new InvalidOperationException("配置中的 host 必须是字符串，port 必须是 1～65535 的整数。");
            }
        }

        private static void ParseInlineYamlServer(string inlineObj, out string host, out int? port, out bool hostInvalid, out bool portInvalid)
        {
            host = null;
            port = null;
            hostInvalid = false;
            portInvalid = false;
            string inner = inlineObj.Substring(1, inlineObj.Length - 2).Trim();
            if (string.IsNullOrEmpty(inner)) return;
            string[] parts = inner.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                int colon = FindYamlColon(part);
                if (colon <= 0) continue;
                string k = UnquoteYamlScalar(part.Substring(0, colon).Trim());
                string v = part.Substring(colon + 1).Trim();
                if (k == "host")
                {
                    string h;
                    if (TryParseYamlString(v, out h)) host = h;
                    else hostInvalid = true;
                }
                else if (k == "port")
                {
                    int p;
                    if (TryParseYamlInt(v, out p)) port = p;
                    else portInvalid = true;
                }
            }
        }

        private static bool IsEscapedQuote(string text, int index)
        {
            int slashes = 0;
            for (int i = index - 1; i >= 0 && text[i] == '\\'; i--) slashes++;
            return (slashes % 2) == 1;
        }

        private static string StripYamlComment(string line)
        {
            bool inSingle = false;
            bool inDouble = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '\'' && !inDouble)
                {
                    inSingle = !inSingle;
                }
                else if (c == '"' && !inSingle)
                {
                    if (!IsEscapedQuote(line, i)) inDouble = !inDouble;
                }
                else if (c == '#' && !inSingle && !inDouble)
                {
                    if (i == 0 || char.IsWhiteSpace(line[i - 1]))
                    {
                        return line.Substring(0, i);
                    }
                }
            }
            return line;
        }

        private static int FindYamlColon(string text)
        {
            bool inSingle = false;
            bool inDouble = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\'' && !inDouble) inSingle = !inSingle;
                else if (c == '"' && !inSingle && !IsEscapedQuote(text, i)) inDouble = !inDouble;
                else if (c == ':' && !inSingle && !inDouble)
                {
                    if (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1])) return i;
                }
            }
            return -1;
        }

        private static string UnquoteYamlScalar(string raw)
        {
            if (raw.Length >= 2 && ((raw[0] == '"' && raw[raw.Length - 1] == '"') || (raw[0] == '\'' && raw[raw.Length - 1] == '\'')))
            {
                return raw.Substring(1, raw.Length - 2);
            }
            return raw;
        }

        private static bool TryParseYamlString(string raw, out string value)
        {
            value = null;
            if (string.IsNullOrEmpty(raw) || raw == "null" || raw == "~")
            {
                return false;
            }
            if (raw.Length >= 2 && ((raw[0] == '"' && raw[raw.Length - 1] == '"') || (raw[0] == '\'' && raw[raw.Length - 1] == '\'')))
            {
                value = raw.Substring(1, raw.Length - 2);
                return true;
            }
            if (raw == "\"\"" || raw == "''")
            {
                value = "";
                return true;
            }
            if (raw == "\"" || raw == "'")
            {
                return false;
            }
            if (raw == "true" || raw == "false" || raw == "True" || raw == "False")
            {
                return false;
            }
            long dummy;
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out dummy))
            {
                return false;
            }
            value = raw;
            return true;
        }

        private static bool TryParseYamlInt(string raw, out int value)
        {
            value = 0;
            if (string.IsNullOrEmpty(raw)) return false;
            if (raw[0] == '"' || raw[0] == '\'') return false;
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static void WriteValue(StringBuilder sb, object value, int depth)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }
            string s = value as string;
            if (s != null)
            {
                WriteString(sb, s);
                return;
            }
            if (value is bool)
            {
                sb.Append((bool)value ? "true" : "false");
                return;
            }
            if (value is int || value is long)
            {
                sb.Append(Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is double || value is float || value is decimal)
            {
                double d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d))
                {
                    sb.Append("null");
                }
                else
                {
                    sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                }
                return;
            }
            IDictionary dict = value as IDictionary;
            if (dict != null)
            {
                if (dict.Count == 0)
                {
                    sb.Append("{}");
                    return;
                }
                sb.Append('{');
                bool first = true;
                int nextDepth = depth >= 0 ? depth + 1 : -1;
                foreach (DictionaryEntry entry in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    if (nextDepth >= 0)
                    {
                        sb.Append('\n');
                        sb.Append(' ', nextDepth * 2);
                    }
                    else
                    {
                        sb.Append(' ');
                    }
                    WriteString(sb, Convert.ToString(entry.Key, CultureInfo.InvariantCulture));
                    sb.Append(':');
                    sb.Append(' ');
                    WriteValue(sb, entry.Value, nextDepth);
                }
                if (depth >= 0)
                {
                    sb.Append('\n');
                    sb.Append(' ', depth * 2);
                }
                sb.Append('}');
                return;
            }
            IEnumerable list = value as IEnumerable;
            if (list != null)
            {
                List<object> items = new List<object>();
                foreach (object item in list) items.Add(item);
                if (items.Count == 0)
                {
                    sb.Append("[]");
                    return;
                }
                sb.Append('[');
                int nextDepth = depth >= 0 ? depth + 1 : -1;
                for (int i = 0; i < items.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    if (nextDepth >= 0)
                    {
                        sb.Append('\n');
                        sb.Append(' ', nextDepth * 2);
                    }
                    else if (i > 0)
                    {
                        sb.Append(' ');
                    }
                    WriteValue(sb, items[i], nextDepth);
                }
                if (depth >= 0)
                {
                    sb.Append('\n');
                    sb.Append(' ', depth * 2);
                }
                sb.Append(']');
                return;
            }
            WriteString(sb, Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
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
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
        }

        private sealed class Parser
        {
            private readonly string _s;
            public int Index;

            public Parser(string s)
            {
                _s = s;
                Index = 0;
            }

            public bool AtEnd { get { return Index >= _s.Length; } }

            public void SkipWhitespace()
            {
                while (Index < _s.Length)
                {
                    char c = _s[Index];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') Index++;
                    else break;
                }
            }

            private const int MaxDepth = 64;
            private int _depth;

            public object ParseValue()
            {
                SkipWhitespace();
                if (AtEnd) throw new FormatException("JSON 意外结束。");
                char c = _s[Index];
                if (c == '{') return ParseObject();
                if (c == '[') return ParseArray();
                if (c == '"') return ParseString();
                if (c == 't') return ParseLiteral("true", true);
                if (c == 'f') return ParseLiteral("false", false);
                if (c == 'n') return ParseLiteral("null", null);
                if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                throw new FormatException("JSON 非法字符 '" + c + "'，位置 " + Index);
            }

            private Dictionary<string, object> ParseObject()
            {
                if (++_depth > MaxDepth) throw new FormatException("JSON 嵌套层级过深。");
                try
                {
                    Index++; // {
                    Dictionary<string, object> dict = new Dictionary<string, object>(StringComparer.Ordinal);
                    SkipWhitespace();
                    if (!AtEnd && _s[Index] == '}')
                    {
                        Index++;
                        return dict;
                    }
                    while (true)
                    {
                        SkipWhitespace();
                        if (AtEnd || _s[Index] != '"')
                        {
                            throw new FormatException("JSON 对象键必须是字符串，位置 " + Index);
                        }
                        string key = ParseString();
                        SkipWhitespace();
                        if (AtEnd || _s[Index] != ':')
                        {
                            throw new FormatException("JSON 缺少冒号，位置 " + Index);
                        }
                        Index++;
                        object val = ParseValue();
                        dict[key] = val;
                        SkipWhitespace();
                        if (AtEnd) throw new FormatException("JSON 对象未闭合。");
                        if (_s[Index] == '}')
                        {
                            Index++;
                            return dict;
                        }
                        if (_s[Index] != ',') throw new FormatException("JSON 对象缺少逗号，位置 " + Index);
                        Index++;
                    }
                }
                finally
                {
                    _depth--;
                }
            }

            private List<object> ParseArray()
            {
                if (++_depth > MaxDepth) throw new FormatException("JSON 嵌套层级过深。");
                try
                {
                    Index++; // [
                    List<object> list = new List<object>();
                    SkipWhitespace();
                    if (!AtEnd && _s[Index] == ']')
                    {
                        Index++;
                        return list;
                    }
                    while (true)
                    {
                        list.Add(ParseValue());
                        SkipWhitespace();
                        if (AtEnd) throw new FormatException("JSON 数组未闭合。");
                        if (_s[Index] == ']')
                        {
                            Index++;
                            return list;
                        }
                        if (_s[Index] != ',') throw new FormatException("JSON 数组缺少逗号，位置 " + Index);
                        Index++;
                    }
                }
                finally
                {
                    _depth--;
                }
            }

            private string ParseString()
            {
                Index++; // "
                StringBuilder sb = new StringBuilder();
                while (Index < _s.Length)
                {
                    char c = _s[Index++];
                    if (c == '"') return sb.ToString();
                    if (c < 0x20) throw new FormatException("JSON 字符串包含未转义控制字符，位置 " + Index);
                    if (c == '\\')
                    {
                        if (Index >= _s.Length) throw new FormatException("JSON 转义不完整。");
                        char esc = _s[Index++];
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
                                if (Index + 4 > _s.Length) throw new FormatException("JSON Unicode 转义不完整。");
                                string hex = _s.Substring(Index, 4);
                                Index += 4;
                                int code;
                                if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                {
                                    throw new FormatException("JSON Unicode 转义无效：" + hex);
                                }
                                sb.Append((char)code);
                                break;
                            default:
                                throw new FormatException("JSON 未知转义 \\" + esc);
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                throw new FormatException("JSON 字符串未闭合。");
            }

            private object ParseLiteral(string literal, object result)
            {
                if (Index + literal.Length > _s.Length || string.CompareOrdinal(_s, Index, literal, 0, literal.Length) != 0)
                {
                    throw new FormatException("JSON 无效字面量，位置 " + Index);
                }
                Index += literal.Length;
                return result;
            }

            private object ParseNumber()
            {
                int start = Index;
                if (_s[Index] == '-') Index++;
                if (Index >= _s.Length || _s[Index] < '0' || _s[Index] > '9')
                {
                    throw new FormatException("JSON 数字格式无效，位置 " + start);
                }
                if (_s[Index] == '0')
                {
                    Index++;
                }
                else
                {
                    while (Index < _s.Length && _s[Index] >= '0' && _s[Index] <= '9') Index++;
                }
                bool isFloat = false;
                if (Index < _s.Length && _s[Index] == '.')
                {
                    isFloat = true;
                    Index++;
                    if (Index >= _s.Length || _s[Index] < '0' || _s[Index] > '9')
                    {
                        throw new FormatException("JSON 小数格式无效，位置 " + start);
                    }
                    while (Index < _s.Length && _s[Index] >= '0' && _s[Index] <= '9') Index++;
                }
                if (Index < _s.Length && (_s[Index] == 'e' || _s[Index] == 'E'))
                {
                    isFloat = true;
                    Index++;
                    if (Index < _s.Length && (_s[Index] == '+' || _s[Index] == '-')) Index++;
                    if (Index >= _s.Length || _s[Index] < '0' || _s[Index] > '9')
                    {
                        throw new FormatException("JSON 指数格式无效，位置 " + start);
                    }
                    while (Index < _s.Length && _s[Index] >= '0' && _s[Index] <= '9') Index++;
                }
                string token = _s.Substring(start, Index - start);
                if (!isFloat)
                {
                    long l;
                    if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out l))
                    {
                        return l;
                    }
                }
                double d;
                if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                {
                    return d;
                }
                throw new FormatException("JSON 数字解析失败：" + token);
            }
        }
    }
}
