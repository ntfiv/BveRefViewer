using System;
using System.Collections.Generic;
using System.IO;

namespace BveRefViewer
{
    /// <summary>
    /// 「[セクション]」と「キー = 値」の形のファイル(PluginParameters.txt など)を読む。
    /// 「;」「#」以降はコメント。同じセクションが何度出てきても1つにまとめ、同じキーは後の値を使う。
    /// </summary>
    internal sealed class IniFile
    {
        /// <summary>セクション名(大文字小文字を区別しない) → キー → 値。セクションの前のキーは "" に入る。</summary>
        public readonly Dictionary<string, Dictionary<string, string>> Sections =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>キーが書かれている行番号(1始まり)。「セクション\nキー」で引く。</summary>
        public readonly Dictionary<string, int> KeyLines = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>セクションの見出しの行番号(1始まり)。同じセクションが複数あれば最初のもの。</summary>
        public readonly Dictionary<string, int> SectionLines = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public string Path;
        public BveTextFile Text;

        /// <summary>読めなければnull。</summary>
        public static IniFile Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                return Parse(path, BveText.Read(path));
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static IniFile Parse(string path, BveTextFile text)
        {
            var ini = new IniFile { Path = path, Text = text };
            string section = "";
            var cur = ini.Get("");
            for (int i = 0; i < text.Lines.Length; i++)
            {
                if (i == 0 && text.FirstLineIsHeader) continue;
                string line = text.Lines[i];
                int cut = line.IndexOfAny(new[] { ';', '#' });
                if (cut >= 0) line = line.Substring(0, cut);
                line = line.Trim();
                if (line.Length == 0) continue;
                if (line[0] == '[')
                {
                    int close = line.IndexOf(']');
                    section = (close > 0 ? line.Substring(1, close - 1) : line.Substring(1)).Trim();
                    cur = ini.Get(section);
                    if (!ini.SectionLines.ContainsKey(section)) ini.SectionLines[section] = i + 1;
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                cur[key] = line.Substring(eq + 1).Trim();
                ini.KeyLines[section + "\n" + key] = i + 1;
            }
            return ini;
        }

        private Dictionary<string, string> Get(string section)
        {
            if (!Sections.TryGetValue(section, out var d))
                Sections[section] = d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            return d;
        }

        /// <summary>値(無ければnull)。</summary>
        public string Value(string section, string key)
            => Sections.TryGetValue(section, out var d) && d.TryGetValue(key, out var v) ? v : null;
    }
}
