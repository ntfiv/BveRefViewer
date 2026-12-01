using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace BveRefViewer
{
    /// <summary>
    /// マップの「Structure.Load('～')」「Sound.Load('～')」「Sound3D.Load('～')」「include '～'」の、引用符で書いたファイル名を書き換える
    /// (シナリオ専用のリストを別の名前で作るとき)。式($変数 や + でつないだもの)で書いた文は対象にしない。
    /// パスは最上位のマップファイルのフォルダ(baseDir)が基準(include の中でも同じ)。
    /// </summary>
    internal static class MapEdit
    {
        private static readonly Regex StmtRegex = new Regex(
            @"(?:\b(?:Structure|Sound3D|Sound)\s*\.\s*Load\s*\(\s*'(?<p>[^']*)'\s*\)|\binclude\s+'(?<p>[^']*)'\s*;)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>file の中で、map のキー(フルパス)を指す文の数。</summary>
        public static int Count(string file, string baseDir, IDictionary<string, string> map) => Run(file, file, baseDir, map, false);

        /// <summary>
        /// src を読み、map(古いフルパス → 新しいフルパス。同じフォルダ)を指す文のファイル名を書き換えて dest に書く(src と同じでもよい)。
        /// 書いてあったパスのフォルダの部分はそのまま残し、ファイル名だけを変える。書き換えた数を返す。
        /// </summary>
        public static int Rewrite(string src, string dest, string baseDir, IDictionary<string, string> map) => Run(src, dest, baseDir, map, true);

        private static int Run(string src, string dest, string baseDir, IDictionary<string, string> map, bool write)
        {
            byte[] bytes = File.ReadAllBytes(src);
            var tf = BveText.Decode(bytes);
            var enc = tf.Encoding ?? Encoding.GetEncoding(932);
            string nl = tf.CrLf ? "\r\n" : "\n";
            string text = string.Join(nl, tf.Lines);
            int n = 0;
            string result = StmtRegex.Replace(text, m =>
            {
                var g = m.Groups["p"];
                string rel = g.Value.Trim();
                if (rel.Length == 0) return m.Value;
                string full;
                try { full = Path.GetFullPath(Path.Combine(baseDir, rel)); } catch (Exception) { return m.Value; }
                if (!map.TryGetValue(full, out var to)) return m.Value;
                n++;
                int cut = Math.Max(g.Value.LastIndexOf('\\'), g.Value.LastIndexOf('/'));
                string newLit = (cut < 0 ? "" : g.Value.Substring(0, cut + 1)) + Path.GetFileName(to);
                return m.Value.Substring(0, g.Index - m.Index) + newLit + m.Value.Substring(g.Index - m.Index + g.Length);
            });
            if (write)
            {
                var data = enc.GetBytes(result);
                using (var fs = File.Create(dest))
                {
                    if (tf.HasBom) { var pre = enc.GetPreamble(); fs.Write(pre, 0, pre.Length); }
                    fs.Write(data, 0, data.Length);
                }
            }
            return n;
        }
    }
}
