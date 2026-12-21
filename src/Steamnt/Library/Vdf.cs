using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Steamnt.Library
{
    /// <summary>Nodo de un fichero KeyValues de Valve (.vdf / .acf).</summary>
    public sealed class VdfNode
    {
        private readonly Dictionary<string, object> _items =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        public IEnumerable<KeyValuePair<string, object>> Items { get { return _items; } }

        internal void Set(string key, object value) { _items[key] = value; }

        public string GetString(string key)
        {
            object v;
            return _items.TryGetValue(key, out v) ? v as string : null;
        }

        public VdfNode GetNode(string key)
        {
            object v;
            return _items.TryGetValue(key, out v) ? v as VdfNode : null;
        }

        public long GetLong(string key)
        {
            long r;
            return long.TryParse(GetString(key), out r) ? r : 0;
        }
    }

    /// <summary>Parser mínimo del formato de texto KeyValues.</summary>
    public static class Vdf
    {
        public static VdfNode ParseFile(string path)
        {
            return Parse(File.ReadAllText(path, Encoding.UTF8));
        }

        public static VdfNode Parse(string text)
        {
            int pos = 0;
            var root = new VdfNode();
            ParseInto(root, text, ref pos, false);
            return root;
        }

        private static void ParseInto(VdfNode node, string s, ref int pos, bool nested)
        {
            string key, val;
            bool keyQuoted, valQuoted;
            while (NextToken(s, ref pos, out key, out keyQuoted))
            {
                if (!keyQuoted && key == "}")
                {
                    if (nested) return;
                    continue;
                }
                if (!NextToken(s, ref pos, out val, out valQuoted)) return;
                if (!valQuoted && val == "{")
                {
                    var child = new VdfNode();
                    ParseInto(child, s, ref pos, true);
                    node.Set(key, child);
                }
                else
                {
                    node.Set(key, val);
                }
            }
        }

        private static bool NextToken(string s, ref int pos, out string token, out bool quoted)
        {
            token = null;
            quoted = false;
            int len = s.Length;
            while (pos < len)
            {
                char c = s[pos];
                if (char.IsWhiteSpace(c)) { pos++; continue; }
                if (c == '/' && pos + 1 < len && s[pos + 1] == '/')
                {
                    while (pos < len && s[pos] != '\n') pos++;
                    continue;
                }
                if (c == '[')
                {
                    // Condicionales tipo [$WIN32]: se ignoran.
                    while (pos < len && s[pos] != ']') pos++;
                    pos++;
                    continue;
                }
                if (c == '{' || c == '}')
                {
                    token = c.ToString();
                    pos++;
                    return true;
                }
                var sb = new StringBuilder();
                if (c == '"')
                {
                    quoted = true;
                    pos++;
                    while (pos < len && s[pos] != '"')
                    {
                        if (s[pos] == '\\' && pos + 1 < len)
                        {
                            char n = s[pos + 1];
                            switch (n)
                            {
                                case 'n': sb.Append('\n'); break;
                                case 't': sb.Append('\t'); break;
                                default: sb.Append(n); break;
                            }
                            pos += 2;
                        }
                        else
                        {
                            sb.Append(s[pos]);
                            pos++;
                        }
                    }
                    pos++; // comilla de cierre
                }
                else
                {
                    while (pos < len && !char.IsWhiteSpace(s[pos]) && s[pos] != '{' && s[pos] != '}' && s[pos] != '"')
                    {
                        sb.Append(s[pos]);
                        pos++;
                    }
                }
                token = sb.ToString();
                return true;
            }
            return false;
        }
    }
}
