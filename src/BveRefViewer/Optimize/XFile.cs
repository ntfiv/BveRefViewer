using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BveRefViewer
{
    /// <summary>
    /// テキスト形式の .x を、元のバイト列を変えずに部分的に書き換えるための簡単な解析。
    /// 文字列は Latin1 で読む(1 バイト = 1 文字なので、書き換えない部分はバイト単位でそのまま残る)。
    /// </summary>
    internal sealed class XFile
    {
        public static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        public static readonly Encoding Sjis = Encoding.GetEncoding(932);

        public string Text;
        public bool IsText;
        public readonly List<XObj> Top = new List<XObj>();
        private List<Tok> toks;

        internal enum T { Name, Number, Str, Guid, LBrace, RBrace, Semi, Comma, LBracket, RBracket }
        internal struct Tok { public T Type; public int Start, End; }

        internal sealed class XObj
        {
            public string Type, Name;
            public int Start;      // 種類名の先頭の文字位置
            public int Open, Close; // { と } の文字位置
            public readonly List<string> Data = new List<string>();  // 数・文字列(順番どおり)
            public readonly List<XObj> Children = new List<XObj>();
            public readonly List<string> Refs = new List<string>();  // { 名前 } の参照
            /// <summary>子(オブジェクトと参照)を出てきた順に。参照は Type = null, Name = 名前。</summary>
            public readonly List<XObj> Ordered = new List<XObj>();
            public bool IsRef => Type == null;
        }

        public static XFile Load(string path)
        {
            var x = new XFile { Text = Latin1.GetString(File.ReadAllBytes(path)) };
            x.IsText = x.Text.StartsWith("xof ") && x.Text.Length >= 16 && x.Text.Substring(8, 4).Equals("txt ", StringComparison.OrdinalIgnoreCase);
            if (!x.IsText) return x;
            x.toks = Tokenize(x.Text);
            int i = 0;
            while (i < x.toks.Count)
            {
                var o = x.ParseObj(ref i);
                if (o == null) { i++; continue; }
                if (o.Type != "template") x.Top.Add(o);
            }
            return x;
        }

        private static List<Tok> Tokenize(string s)
        {
            var list = new List<Tok>();
            int i = 16, n = s.Length;
            while (i < n)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '#' || (c == '/' && i + 1 < n && s[i + 1] == '/')) { while (i < n && s[i] != '\n') i++; continue; }
                int st = i;
                switch (c)
                {
                    case '{': list.Add(new Tok { Type = T.LBrace, Start = i, End = ++i }); continue;
                    case '}': list.Add(new Tok { Type = T.RBrace, Start = i, End = ++i }); continue;
                    case ';': list.Add(new Tok { Type = T.Semi, Start = i, End = ++i }); continue;
                    case ',': list.Add(new Tok { Type = T.Comma, Start = i, End = ++i }); continue;
                    case '[': list.Add(new Tok { Type = T.LBracket, Start = i, End = ++i }); continue;
                    case ']': list.Add(new Tok { Type = T.RBracket, Start = i, End = ++i }); continue;
                    case '"':
                        i++;
                        while (i < n && s[i] != '"') i++;
                        i = Math.Min(n, i + 1);
                        list.Add(new Tok { Type = T.Str, Start = st, End = i });
                        continue;
                    case '<':
                        while (i < n && s[i] != '>') i++;
                        i = Math.Min(n, i + 1);
                        list.Add(new Tok { Type = T.Guid, Start = st, End = i });
                        continue;
                }
                if (char.IsDigit(c) || c == '-' || c == '+' || c == '.')
                {
                    i++;
                    while (i < n && (char.IsLetterOrDigit(s[i]) || s[i] == '.' || s[i] == '-' || s[i] == '+')) i++;
                    list.Add(new Tok { Type = T.Number, Start = st, End = i });
                    continue;
                }
                i++;
                while (i < n && !char.IsWhiteSpace(s[i]) && "{};,[]\"<".IndexOf(s[i]) < 0) i++;
                list.Add(new Tok { Type = T.Name, Start = st, End = i });
            }
            return list;
        }

        private string S(Tok t) => Text.Substring(t.Start, t.End - t.Start);

        /// <summary>i の位置からオブジェクト「種類 [名前] { … }」を読む。オブジェクトでなければ null。</summary>
        private XObj ParseObj(ref int i)
        {
            if (i >= toks.Count || toks[i].Type != T.Name) return null;
            int j = i + 1;
            string name = null;
            if (j < toks.Count && toks[j].Type == T.Name) { name = S(toks[j]); j++; }
            if (j >= toks.Count || toks[j].Type != T.LBrace) return null;
            var o = new XObj { Type = S(toks[i]), Name = name, Start = toks[i].Start, Open = toks[j].Start };
            j++;
            if (o.Type == "template")
            {
                int depth = 1;
                while (j < toks.Count && depth > 0) { if (toks[j].Type == T.LBrace) depth++; else if (toks[j].Type == T.RBrace) depth--; j++; }
                o.Close = toks[j - 1].Start;
                i = j;
                return o;
            }
            while (j < toks.Count && toks[j].Type != T.RBrace)
            {
                var t = toks[j];
                if (t.Type == T.LBrace)
                {
                    // 参照 { 名前 } / { <GUID> } / { 名前 <GUID> }
                    int k = j + 1;
                    string rn = null;
                    while (k < toks.Count && toks[k].Type != T.RBrace) { if (toks[k].Type == T.Name && rn == null) rn = S(toks[k]); k++; }
                    if (rn != null) { o.Refs.Add(rn); o.Ordered.Add(new XObj { Name = rn, Start = t.Start, Open = t.Start, Close = toks[Math.Min(k, toks.Count - 1)].Start }); }
                    j = k + 1;
                    continue;
                }
                if (t.Type == T.Name)
                {
                    int save = j;
                    var child = ParseObj(ref j);
                    if (child != null) { o.Children.Add(child); o.Ordered.Add(child); continue; }
                    j = save + 1;
                    o.Data.Add(S(t));
                    continue;
                }
                if (t.Type == T.Guid && o.Data.Count == 0 && o.Children.Count == 0) { j++; continue; }
                if (t.Type == T.Number || t.Type == T.Str) o.Data.Add(S(t));
                j++;
            }
            o.Close = j < toks.Count ? toks[j].Start : Text.Length - 1;
            i = j + 1;
            return o;
        }

        public IEnumerable<XObj> All()
        {
            var st = new Stack<XObj>(Top.AsEnumerable().Reverse());
            while (st.Count > 0)
            {
                var o = st.Pop();
                yield return o;
                for (int k = o.Children.Count - 1; k >= 0; k--) st.Push(o.Children[k]);
            }
        }

        /// <summary>頂点数・面数の合計(メモリーの見積もり用)。</summary>
        public void CountGeometry(out long vertices, out long faces, out int meshes, out int materials)
        {
            vertices = 0; faces = 0; meshes = 0; materials = 0;
            foreach (var m in All().Where(o => o.Type == "Mesh"))
            {
                meshes++;
                if (m.Data.Count == 0 || !int.TryParse(m.Data[0], out int nv)) continue;
                vertices += nv;
                int fi = 1 + nv * 3;
                if (fi < m.Data.Count && int.TryParse(m.Data[fi], out int nf)) faces += nf;
                var ml = m.Children.FirstOrDefault(c => c.Type == "MeshMaterialList");
                if (ml != null && ml.Data.Count > 0 && int.TryParse(ml.Data[0], out int nm)) materials += nm;
            }
        }

        /// <summary>
        /// メモリーの見積もり用: 頂点の数と、面に割り当てるマテリアルの枠ごとの画像(.x からの相対パス。画像の無い枠は null)。
        /// 名前で参照するマテリアル({ 名前 })も、その定義の画像で数える。同じ画像を使う枠が 2 つあれば 2 つ数える(BVE6 の実測で、枠ごとに使っていた)。
        /// </summary>
        public void CountForMemory(out long vertices, out List<string> slotTextures)
        {
            vertices = 0;
            slotTextures = new List<string>();
            var named = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var o in All().Where(o => o.Type == "Material" && !string.IsNullOrEmpty(o.Name)))
                named[o.Name] = TextureOf(o);
            foreach (var m in All().Where(o => o.Type == "Mesh"))
            {
                if (m.Data.Count > 0 && int.TryParse(m.Data[0], out int nv)) vertices += nv;
                var ml = m.Children.FirstOrDefault(c => c.Type == "MeshMaterialList");
                if (ml == null) continue;
                foreach (var c in ml.Ordered)
                {
                    if (c.IsRef) { if (named.TryGetValue(c.Name, out string t)) slotTextures.Add(t); }
                    else if (c.Type == "Material") slotTextures.Add(TextureOf(c));
                }
            }
        }

        /// <summary>マテリアルの画像のファイル名(Shift_JIS として読む。無ければ null)。</summary>
        private static string TextureOf(XObj material)
        {
            var tf = material.Children.FirstOrDefault(c => string.Equals(c.Type, "TextureFilename", StringComparison.OrdinalIgnoreCase));
            if (tf == null || tf.Data.Count == 0) return null;
            string s = tf.Data[0].Trim().Trim('"');
            if (s.Length == 0) return null;
            return Sjis.GetString(Latin1.GetBytes(s));
        }

        // ------------------------------------------------------------------
        // マテリアルの整理
        // ------------------------------------------------------------------

        public sealed class MaterialResult
        {
            public int Meshes, RemovedUnused, Merged;
            public readonly HashSet<string> TexturesBefore = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> TexturesAfter = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public bool Changed => RemovedUnused > 0 || Merged > 0;
        }

        private static readonly Regex TexRegex = new Regex(@"TextureFilename\s*\{\s*""(?<p>[^""]*)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex NumRegex = new Regex(@"-?\d+(\.\d+)?([eE][-+]?\d+)?", RegexOptions.Compiled);

        /// <summary>マテリアルの中身を比べるための文字列(数は小数 4 桁に丸める、空白は詰める、大文字小文字は区別しない)。</summary>
        private string MaterialKey(XObj m)
        {
            string body = Text.Substring(m.Open + 1, m.Close - m.Open - 1);
            body = Regex.Replace(body, @"//[^\n]*|#[^\n]*", "");
            body = NumRegex.Replace(body, mm => double.TryParse(mm.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
                ? Math.Round(d, 4).ToString("R", CultureInfo.InvariantCulture) : mm.Value);
            body = Regex.Replace(body, @"\s+", "");
            return body.ToLowerInvariant();
        }

        /// <summary>
        /// 面に使われていないマテリアルを外し(removeUnused)、中身が同じマテリアルを 1 つにまとめる(merge)。
        /// 書き換えたら Text が変わる。
        /// </summary>
        public MaterialResult CleanMaterials(bool removeUnused, bool merge)
        {
            var r = new MaterialResult();
            var named = new Dictionary<string, XObj>(StringComparer.Ordinal);
            foreach (var o in Top) if (o.Type == "Material" && o.Name != null && !named.ContainsKey(o.Name)) named[o.Name] = o;
            foreach (Match m in TexRegex.Matches(Text)) r.TexturesBefore.Add(m.Groups["p"].Value);

            var edits = new List<(int start, int end, string text)>();
            foreach (var mesh in All().Where(o => o.Type == "Mesh"))
            {
                var ml = mesh.Children.FirstOrDefault(c => c.Type == "MeshMaterialList");
                if (ml == null) continue;
                r.Meshes++;
                if (ml.Data.Count < 2 || !int.TryParse(ml.Data[0], out int nMat) || !int.TryParse(ml.Data[1], out int nIdx)) continue;
                if (ml.Data.Count < 2 + nIdx) continue;
                var mats = ml.Ordered.Where(c => c.IsRef || c.Type == "Material").ToList();
                if (mats.Count != nMat || nMat == 0 || nIdx == 0) continue;
                var idx = new int[nIdx];
                bool ok = true;
                for (int k = 0; k < nIdx; k++) if (!int.TryParse(ml.Data[2 + k], out idx[k]) || idx[k] < 0 || idx[k] >= nMat) { ok = false; break; }
                if (!ok) continue;

                // 比べるための中身(参照は名前の付いたマテリアルの中身)
                var keys = new string[nMat];
                for (int k = 0; k < nMat; k++)
                {
                    var def = mats[k].IsRef ? (named.TryGetValue(mats[k].Name, out var d) ? d : null) : mats[k];
                    keys[k] = def != null ? MaterialKey(def) : "ref:" + mats[k].Name + ":" + k; // 見つからない参照はまとめない
                }
                var used = new bool[nMat];
                foreach (int v in idx) used[v] = true;
                var newIndexOf = new int[nMat];
                var keep = new List<int>();
                var byKey = new Dictionary<string, int>();
                int removed = 0, merged = 0;
                for (int k = 0; k < nMat; k++) newIndexOf[k] = -1;
                // 使われている順(最初に出てくる面の順)ではなく、元の並びの順に残す
                for (int k = 0; k < nMat; k++)
                {
                    if (!used[k] && removeUnused) { removed++; continue; }
                    if (merge && byKey.TryGetValue(keys[k], out int to)) { newIndexOf[k] = to; merged++; continue; }
                    newIndexOf[k] = keep.Count;
                    byKey[keys[k]] = keep.Count;
                    keep.Add(k);
                }
                if (removed == 0 && merged == 0) continue;
                if (keep.Count == 0) continue; // 全部使っていない(あり得ないが念のため)
                r.RemovedUnused += removed; r.Merged += merged;

                var sb = new StringBuilder();
                sb.Append("\r\n  ").Append(keep.Count).Append(";\r\n  ").Append(nIdx).Append(";\r\n");
                for (int k = 0; k < nIdx; k++)
                {
                    sb.Append("  ").Append(newIndexOf[idx[k]]);
                    sb.Append(k == nIdx - 1 ? ";\r\n" : ",\r\n");
                }
                foreach (int k in keep)
                {
                    var mo = mats[k];
                    sb.Append("  ").Append(Text, mo.Start, mo.Close - mo.Start + 1).Append("\r\n");
                }
                sb.Append(" ");
                edits.Add((ml.Open + 1, ml.Close, sb.ToString()));
            }
            if (edits.Count > 0)
            {
                var sbAll = new StringBuilder(Text.Length);
                int pos = 0;
                foreach (var e in edits.OrderBy(e => e.start))
                {
                    if (e.start < pos) continue; // 入れ子(起こらないはず)
                    sbAll.Append(Text, pos, e.start - pos).Append(e.text);
                    pos = e.end;
                }
                sbAll.Append(Text, pos, Text.Length - pos);
                Text = sbAll.ToString();
            }
            // 書き換え後に使っているテクスチャ(名前の付いたマテリアルは、どこからも参照されなくても残るので数に入れる)
            foreach (Match m in TexRegex.Matches(Text)) r.TexturesAfter.Add(m.Groups["p"].Value);
            return r;
        }

        /// <summary>
        /// テクスチャのパスを書き換える。map は 旧フルパス → 新フルパス。書き換えた数を返す。
        /// .x の文字列は Shift_JIS として解釈する(BVE の .x はたいてい Shift_JIS)。
        /// </summary>
        public int RenameTextures(string xPath, IDictionary<string, string> map)
        {
            string dir = Path.GetDirectoryName(xPath);
            int count = 0;
            Text = TexRegex.Replace(Text, m =>
            {
                string raw = m.Groups["p"].Value;
                string rel = Sjis.GetString(Latin1.GetBytes(raw)).Replace("\\\\", "\\").Trim();
                if (rel.Length == 0) return m.Value;
                string full;
                try { full = Path.GetFullPath(Path.Combine(dir, rel)); } catch { return m.Value; }
                if (!map.TryGetValue(full, out string nf)) return m.Value;
                string newRel;
                if (string.Equals(Path.GetDirectoryName(nf), Path.GetDirectoryName(full), StringComparison.OrdinalIgnoreCase))
                {
                    // 同じフォルダ: 書いてあったパスのファイル名の部分だけを変える(区切りの書き方を保つ)
                    int cut = Math.Max(rel.LastIndexOf('\\'), rel.LastIndexOf('/'));
                    string prefixRaw = cut < 0 ? "" : raw.Substring(0, raw.Length - Latin1.GetString(Sjis.GetBytes(rel.Substring(cut + 1))).Length);
                    newRel = prefixRaw + Latin1.GetString(Sjis.GetBytes(Path.GetFileName(nf)));
                }
                else
                {
                    string r2 = RefScanner.MakeRelativePath(dir, nf).Replace("\\", "\\\\");
                    newRel = Latin1.GetString(Sjis.GetBytes(r2));
                }
                count++;
                return m.Value.Substring(0, m.Groups["p"].Index - m.Index) + newRel + "\"";
            });
            return count;
        }

        public void Save(string path) => File.WriteAllBytes(path, Latin1.GetBytes(Text));

        private static readonly Regex ImageExtRegex = new Regex(@"\.(png|bmp|jpe?g|dds|tga|gif)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// バイナリ形式の .x のテクスチャのファイル名(書いてあるまま)。読み方は BveRefViewer と同じ
        /// (RefScanner.ReadBinaryXTextures: トークンを順に読み、名前「TextureFilename」の次の文字列を拾う)。
        /// 圧縮形式(bzip / tzip)と、読めないトークンがあったものは unreadable を true にして空を返す。
        /// </summary>
        public static List<string> BinaryTextures(string path, out bool unreadable)
        {
            var b = File.ReadAllBytes(path);
            string fmt = b.Length >= 16 ? Encoding.ASCII.GetString(b, 8, 4) : "";
            unreadable = true;
            if (fmt != "bin ") return new List<string>();
            var info = new RefScanner.XTextureInfo();
            if (!RefScanner.ReadBinaryXTextures(b, info)) return new List<string>();
            unreadable = false;
            return info.Textures.Select(t => t.path).ToList();
        }

        /// <summary>バイナリ形式の .x が使う画像のフルパス(中を読めないものは、同じフォルダの画像すべて)。</summary>
        public static List<string> BinaryTextureFiles(string xPath)
        {
            string dir = Path.GetDirectoryName(xPath);
            var names = BinaryTextures(xPath, out bool unreadable);
            if (unreadable)
                return Directory.EnumerateFiles(dir).Where(f => ImageExtRegex.IsMatch(f)).ToList();
            var r = new List<string>();
            foreach (var n in names)
            {
                try { string f = Path.GetFullPath(Path.Combine(dir, n)); if (File.Exists(f)) r.Add(f); } catch { }
            }
            return r;
        }
    }
}
