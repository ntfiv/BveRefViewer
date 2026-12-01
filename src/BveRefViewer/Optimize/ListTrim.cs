using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BveRefViewer
{
    /// <summary>
    /// シナリオ専用のストラクチャー・サウンド・3D サウンドのリストを作る。
    /// マップ(include 先を含む)・他列車ファイル・信号現示リストに出てくるキーだけを残す。
    /// 判定は「残しすぎ」の側に倒す: マップの文字列はすべてキーの候補とみなし、値の決まらない式(rand など)は
    /// 「*」としてキーに当てはめる。キーの式がまったく決まらない文があれば、そのリストは削らない。
    /// </summary>
    internal sealed class ListTrim
    {
        public sealed class ListResult
        {
            public string Path, Kind;
            public int EntriesBefore, EntriesAfter;
            public bool Skipped;
            public string Reason;
            public readonly List<string> RemovedKeys = new List<string>();
        }

        public readonly HashSet<string> Literals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly List<Regex> Patterns = new List<Regex>();
        public readonly List<string> PatternTexts = new List<string>();
        /// <summary>キーの式が決まらなかった文(リストの種類 → 例)。</summary>
        public readonly Dictionary<string, string> Unresolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public int MapFiles, Statements;
        /// <summary>メモリーの見積もり用: ストラクチャーを置く文・Repeater で置かれる数(区間÷間隔)・3D サウンドを置く文の数。</summary>
        public long Puts, RepeaterPlacements, Sound3DPuts;
        private double distance, lastDistance;
        /// <summary>
        /// メモリーの見積もり用: 始まりの位置(最初の Station[…].Put の距離程)の近くに置かれるストラクチャーのキー。
        /// BVE6 の実測で、置いたときに増える分は始まりの近くに置いたものだけだった(遠くに置いたものはリストに書くだけと同じ)。
        /// </summary>
        public readonly HashSet<string> NearStartKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>始まりの近くに置かれるキーの式のうち、1 つに決まらないもの('Pe' + $n など。* を含む形)。</summary>
        public readonly List<Regex> NearStartPatterns = new List<Regex>();
        private double? startDistance, lastStationDistance;
        private readonly List<(double at, string key)> putKeys = new List<(double, string)>();
        private readonly List<(double from, double to, List<string> keys)> repeaterKeys = new List<(double, double, List<string>)>();
        private readonly Dictionary<string, (double from, List<string> keys)> openRepeaterKeys = new Dictionary<string, (double, List<string>)>(StringComparer.OrdinalIgnoreCase);
        private static readonly Regex StationPutRegex = new Regex(@"^station\s*\[[^\]]*\]\s*\.\s*put", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private readonly Dictionary<string, (double from, double interval)> repeaters = new Dictionary<string, (double, double)>(StringComparer.OrdinalIgnoreCase);
        private static readonly Regex PutRegex = new Regex(@"^structure\s*\[[^\]]*\]\s*\.\s*put", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Sound3DPutRegex = new Regex(@"^sound3d\s*\[[^\]]*\]\s*\.\s*put", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RepeaterRegex = new Regex(@"^repeater\s*\[(?<k>[^\]]*)\]\s*\.\s*(?<m>begin0|begin|end)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly Dictionary<string, RefScanner.MapValue> vars = new Dictionary<string, RefScanner.MapValue>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static readonly Regex QuotedRegex = new Regex(@"'([^']*)'", RegexOptions.Compiled);
        private static readonly Regex AssignRegex = new Regex(@"^\$(?<name>[A-Za-z0-9_]+)\s*=(?!=)(?<expr>.*)$", RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex IncludeRegex = new Regex(@"^include\b(?<e>.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
        // オブジェクト[キー] の形(Structure['a'].Put、Sound3D[$x].Put、Repeater['r'].Begin など)
        private static readonly Regex IndexedRegex = new Regex(@"^(?<obj>[A-Za-z0-9_]+)\s*\[", RegexOptions.Compiled);
        private static readonly Regex RepeaterBeginRegex = new Regex(@"^repeater\s*\[[^\]]*\]\s*\.\s*(?<m>begin0|begin)\s*\(", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex BackgroundRegex = new Regex(@"^background\s*\.\s*change\s*\(", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>マップを読んでキーの候補を集める(route は最上位のマップ)。</summary>
        public void CollectFromMap(string route)
        {
            // 路線ごとに変数と読んだファイルを空にする(同じリストを使う路線が複数あれば、全部のキーの候補を合わせる)
            vars.Clear();
            visiting.Clear();
            repeaters.Clear();
            distance = lastDistance = 0;
            startDistance = lastStationDistance = null;
            putKeys.Clear(); repeaterKeys.Clear(); openRepeaterKeys.Clear();
            string baseDir = System.IO.Path.GetDirectoryName(route);
            ReadMap(route, baseDir);
            // 終わりの無い Repeater は、最後の駅まで置かれるとみなす(駅が無ければマップの最後の距離程まで)。
            // マップの最後の距離程は使わない(使わないものを 1,000 km 先に置くマップがあり、数え過ぎる)
            double end = lastStationDistance ?? lastDistance;
            foreach (var r in repeaters.Values) RepeaterPlacements += Count(r.from, end, r.interval);
            repeaters.Clear();
            foreach (var r in openRepeaterKeys.Values) repeaterKeys.Add((r.from, end, r.keys));
            openRepeaterKeys.Clear();
            // 始まりの近く(MemoryModel.NearStartBehind〜NearStartAhead)に置かれるキー
            double s0 = startDistance ?? 0, lo = s0 - MemoryModel.NearStartBehind, hi = s0 + MemoryModel.NearStartAhead;
            foreach (var (at, key) in putKeys) if (at >= lo && at <= hi) AddNear(key);
            foreach (var (from, to, keys) in repeaterKeys) if (from <= hi && to >= lo) foreach (var k in keys) AddNear(k);
        }

        private void AddNear(string key)
        {
            // 印は制御文字なので、序数で比べる(カルチャの比べ方では無視され、どのキーにも当てはまってしまう)
            if (!key.StartsWith(PatternMark, StringComparison.Ordinal)) { NearStartKeys.Add(key); return; }
            string p = key.Substring(PatternMark.Length);
            if (NearStartPatterns.Any(r => r.ToString() == PatternRegex(p))) return;
            NearStartPatterns.Add(new Regex(PatternRegex(p), RegexOptions.IgnoreCase));
        }

        private static string PatternRegex(string p) => "^" + Regex.Escape(p.Trim()).Replace("\\*", ".*") + "$";
        private const string PatternMark = "\u0001";

        /// <summary>このキーのストラクチャーが始まりの近くに置かれるか(メモリーの見積もり用)。</summary>
        public bool IsNearStart(string key)
        {
            key = key.Trim();
            if (NearStartKeys.Contains(key)) return true;
            foreach (var r in NearStartPatterns) if (r.IsMatch(key)) return true;
            return false;
        }

        /// <summary>キーの式の値(1 つに決まらない式は PatternMark を付けた * を含む形。読めない式は null)。</summary>
        private string LiteralKey(string expr)
        {
            expr = expr.Trim();
            if (expr.Length == 0) return null;
            if (expr.StartsWith("'") && expr.EndsWith("'") && expr.Length >= 2 && expr.IndexOf('\'', 1) == expr.Length - 1) return expr.Substring(1, expr.Length - 2).Trim();
            if (expr.All(c => char.IsDigit(c))) return expr;
            var v = RefScanner.EvalMapExpr(expr, vars);
            if (v == null) return null;
            // 1 つに決まらない式(* を含む形)は、印を付けて返す(AddNear で照らし合わせる形にする)
            return v.Value.Pattern ? PatternMark + v.Value.Text : v.Value.Text.Trim();
        }

        private void ReadMap(string path, string baseDir)
        {
            if (!File.Exists(path) || !visiting.Add(path)) return;
            MapFiles++;
            using (var text = BveText.OpenLines(path))
            {
                foreach (var stmt in Statements_(text.Lines, text.FirstLineIsHeader))
                {
                    Statements++;
                    foreach (Match q in QuotedRegex.Matches(stmt)) Literals.Add(q.Groups[1].Value.Trim());
                    Match m;
                    CountForMemory(stmt);
                    if ((m = AssignRegex.Match(stmt)).Success)
                    {
                        var v = RefScanner.EvalMapExpr(m.Groups["expr"].Value, vars);
                        if (v != null) { vars[m.Groups["name"].Value] = v.Value; if (v.Value.Pattern) AddPattern(v.Value.Text); }
                        else vars.Remove(m.Groups["name"].Value);
                        continue;
                    }
                    if ((m = IncludeRegex.Match(stmt)).Success)
                    {
                        var v = RefScanner.EvalMapExpr(m.Groups["e"].Value, vars);
                        if (v == null) continue;
                        if (!v.Value.Pattern) ReadMap(Resolve(baseDir, v.Value.Text), baseDir);
                        else foreach (var rel in RefScanner.MatchPattern(baseDir, v.Value.Text, 500)) ReadMap(Resolve(baseDir, rel), baseDir);
                        // 同じファイルを 2 回 include していても 1 回だけ読む(キーの候補は同じなので)
                        continue;
                    }
                    if ((m = IndexedRegex.Match(stmt)).Success)
                    {
                        string obj = m.Groups["obj"].Value.ToLowerInvariant();
                        string kind = obj == "structure" ? "structure" : obj == "sound" ? "sound" : obj == "sound3d" ? "sound3d" : null;
                        var args = RefScanner.SplitMapArgs(stmt.Substring(m.Length));
                        if (kind != null && args.Count >= 1) KeyExpr(args[0], kind, stmt);
                        if (kind == "structure" && args.Count >= 1 && PutRegex.IsMatch(stmt))
                        {
                            string key = LiteralKey(args[0]);
                            if (key != null) putKeys.Add((distance, key));
                        }
                        if (StationPutRegex.IsMatch(stmt))
                        {
                            if (startDistance == null) startDistance = distance;
                            lastStationDistance = Math.Max(lastStationDistance ?? distance, distance);
                        }
                        var rm = RepeaterRegex.Match(stmt);
                        if (rm.Success)
                        {
                            // 同じキーの Repeater が続けば、前の区間はそこで終わる
                            string rk = rm.Groups["k"].Value.Trim();
                            if (openRepeaterKeys.TryGetValue(rk, out var open)) { repeaterKeys.Add((open.from, distance, open.keys)); openRepeaterKeys.Remove(rk); }
                        }
                        var rb = RepeaterBeginRegex.Match(stmt);
                        if (rb.Success)
                        {
                            var rargs = RefScanner.SplitMapArgs(stmt.Substring(rb.Length));
                            int first = rb.Groups["m"].Value.Equals("begin0", StringComparison.OrdinalIgnoreCase) ? 4 : 10;
                            var keys = new List<string>();
                            for (int k = first; k < rargs.Count; k++)
                            {
                                KeyExpr(rargs[k], "structure", stmt);
                                string key = LiteralKey(rargs[k]);
                                if (key != null) keys.Add(key);
                            }
                            openRepeaterKeys[rm.Groups["k"].Value.Trim()] = (distance, keys);
                        }
                        continue;
                    }
                    if ((m = BackgroundRegex.Match(stmt)).Success)
                    {
                        var args = RefScanner.SplitMapArgs(stmt.Substring(m.Length));
                        if (args.Count >= 1) KeyExpr(args[0], "structure", stmt);
                    }
                }
            }
        }

        /// <summary>距離程の文・置く文を数える(メモリーの見積もり用)。距離程は数と $変数・四則の式だけを読む。</summary>
        private void CountForMemory(string stmt)
        {
            if (stmt.Length > 0 && (char.IsDigit(stmt[0]) || stmt[0] == '$' || stmt[0] == '(' || stmt[0] == '-' || stmt[0] == '.') && stmt.IndexOf('=') < 0)
            {
                var d = EvalNumber(stmt);
                if (d.HasValue) { distance = d.Value; lastDistance = Math.Max(lastDistance, distance); }
                return;
            }
            if (PutRegex.IsMatch(stmt)) { Puts++; return; }
            if (Sound3DPutRegex.IsMatch(stmt)) { Sound3DPuts++; return; }
            var m = RepeaterRegex.Match(stmt);
            if (!m.Success) return;
            string key = m.Groups["k"].Value.Trim();
            string method = m.Groups["m"].Value.ToLowerInvariant();
            if (repeaters.TryGetValue(key, out var open))
            {
                RepeaterPlacements += Count(open.from, distance, open.interval);
                repeaters.Remove(key);
            }
            if (method == "end") return;
            int paren = stmt.IndexOf('(', m.Length);
            if (paren < 0) return;
            var args = RefScanner.SplitMapArgs(stmt.Substring(paren + 1));
            int ii = method == "begin0" ? 3 : 9;
            double? interval = ii < args.Count ? EvalNumber(args[ii]) : null;
            if (interval.HasValue && interval.Value > 0) repeaters[key] = (distance, interval.Value);
        }

        private static long Count(double from, double to, double interval) => to > from ? (long)Math.Ceiling((to - from) / interval) : 0;

        /// <summary>数・$変数(値が数のもの)・+ - * / ・かっこの式の値。読めなければ null。</summary>
        private double? EvalNumber(string expr)
        {
            int pos = 0;
            string e = expr.Replace(" ", "").Replace("\t", "");
            try
            {
                double v = Sum(e, ref pos);
                return pos == e.Length ? v : (double?)null;
            }
            catch (FormatException) { return null; }
        }

        private double Sum(string e, ref int p)
        {
            double v = Product(e, ref p);
            while (p < e.Length && (e[p] == '+' || e[p] == '-')) { char op = e[p++]; double r = Product(e, ref p); v = op == '+' ? v + r : v - r; }
            return v;
        }

        private double Product(string e, ref int p)
        {
            double v = Atom(e, ref p);
            while (p < e.Length && (e[p] == '*' || e[p] == '/')) { char op = e[p++]; double r = Atom(e, ref p); v = op == '*' ? v * r : v / r; }
            return v;
        }

        private double Atom(string e, ref int p)
        {
            if (p >= e.Length) throw new FormatException();
            if (e[p] == '-') { p++; return -Atom(e, ref p); }
            if (e[p] == '(') { p++; double v = Sum(e, ref p); if (p >= e.Length || e[p] != ')') throw new FormatException(); p++; return v; }
            if (e[p] == '$')
            {
                int st = ++p;
                while (p < e.Length && (char.IsLetterOrDigit(e[p]) || e[p] == '_')) p++;
                if (vars.TryGetValue(e.Substring(st, p - st), out var mv) && !mv.Pattern
                    && double.TryParse(mv.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double dv)) return dv;
                throw new FormatException();
            }
            int s0 = p;
            while (p < e.Length && (char.IsDigit(e[p]) || e[p] == '.')) p++;
            if (p == s0 || !double.TryParse(e.Substring(s0, p - s0), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double n)) throw new FormatException();
            return n;
        }

        private static string Resolve(string baseDir, string rel)
        {
            try { return System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDir, rel.Replace('/', '\\'))); } catch { return rel; }
        }

        /// <summary>キーの式。文字列だけなら上で拾ってある。変数・関数を含むときは値を求め、決まらない部分は「*」にする。</summary>
        private void KeyExpr(string expr, string kind, string stmt)
        {
            expr = expr.Trim();
            if (expr.Length == 0) return;
            if (expr.StartsWith("'") && expr.EndsWith("'") && expr.IndexOf('\'', 1) == expr.Length - 1) return;
            if (expr.All(c => char.IsDigit(c))) { Literals.Add(expr); return; } // 数字だけのキー
            var v = RefScanner.EvalMapExpr(expr, vars);
            if (v == null)
            {
                if (!Unresolved.ContainsKey(kind)) Unresolved[kind] = stmt.Length > 120 ? stmt.Substring(0, 120) + "…" : stmt;
                return;
            }
            if (v.Value.Pattern) AddPattern(v.Value.Text);
            else Literals.Add(v.Value.Text.Trim());
        }

        private void AddPattern(string p)
        {
            if (PatternTexts.Contains(p, StringComparer.OrdinalIgnoreCase)) return;
            PatternTexts.Add(p);
            Patterns.Add(new Regex("^" + Regex.Escape(p.Trim()).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase));
        }

        /// <summary>他列車ファイル・信号現示リストなど、「キー = 値」や「,」区切りでキーを書くファイルからキーの候補を集める。</summary>
        public void CollectFromKeyFile(string path)
        {
            if (!File.Exists(path)) return;
            using (var text = BveText.OpenLines(path))
            {
                bool first = true;
                foreach (string raw in text.Lines)
                {
                    if (first && text.FirstLineIsHeader) { first = false; continue; }
                    first = false;
                    string line = raw;
                    int c = IndexOfComment(line);
                    if (c >= 0) line = line.Substring(0, c);
                    int eq = line.IndexOf('=');
                    if (eq >= 0) Literals.Add(line.Substring(eq + 1).Trim());
                    foreach (var tok in line.Split(',', '\t', '.')) if (tok.Trim().Length > 0) Literals.Add(tok.Trim());
                    foreach (var tok in line.Split(',', '\t')) if (tok.Trim().Length > 0) Literals.Add(tok.Trim());
                    // XML・JSON の「"値"」(Key="lamp on" / "Key": "lamp on")
                    foreach (Match q in DoubleQuotedRegex.Matches(raw)) Literals.Add(q.Groups[1].Value.Trim());
                }
            }
        }

        private static readonly Regex DoubleQuotedRegex = new Regex("\"([^\"]*)\"", RegexOptions.Compiled);

        /// <summary>
        /// .NET の DLL(BveEX のプラグインなど)に書かれた文字列(UTF-16)をキーの候補にする。
        /// マッププラグインはストラクチャーリストのキーを名前で使うことがある(DLL の中にキーの名前を持っているもの)。
        /// 英数字・記号・空白と日本語の文字が 2 文字以上続く所を拾う(余分に拾っても、リストに残る行が増えるだけ)。
        /// </summary>
        public void CollectFromDll(string path)
        {
            if (!File.Exists(path)) return;
            byte[] b;
            try { b = File.ReadAllBytes(path); } catch (IOException) { return; }
            var sb = new StringBuilder();
            for (int parity = 0; parity < 2; parity++)
            {
                sb.Clear();
                for (int i = parity; i + 1 < b.Length; i += 2)
                {
                    char ch = (char)(b[i] | (b[i + 1] << 8));
                    bool ok = (ch >= 0x20 && ch <= 0x7E) || (ch >= 0x3000 && ch <= 0x9FFF) || (ch >= 0xFF00 && ch <= 0xFFEF);
                    if (ok) { sb.Append(ch); continue; }
                    if (sb.Length >= 2) { DllStrings++; Literals.Add(sb.ToString().Trim()); }
                    sb.Clear();
                }
                if (sb.Length >= 2) Literals.Add(sb.ToString().Trim());
            }
        }

        /// <summary>DLL から拾った文字列の数(報告用)。</summary>
        public int DllStrings;

        private static int IndexOfComment(string line)
        {
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == ';' || line[i] == '#') return i;
                if (line[i] == '/' && i + 1 < line.Length && line[i + 1] == '/') return i;
            }
            return -1;
        }

        public bool IsUsed(string key)
        {
            key = key.Trim();
            if (Literals.Contains(key)) return true;
            foreach (var p in Patterns) if (p.IsMatch(key)) return true;
            return false;
        }

        /// <summary>
        /// リストを、使われるキーの行だけにして書き直す(path は書き換えてよいコピー)。
        /// 1 行目(ヘッダー)・文字コード・BOM・改行はそのまま。コメント行と空行は落とす。
        /// </summary>
        public ListResult Trim(string path, string kind)
        {
            var r = new ListResult { Path = path, Kind = kind };
            if (Unresolved.TryGetValue(kind, out string why))
            {
                r.Skipped = true; r.Reason = "キーの決まらない文があるため削らない: " + why;
            }
            byte[] bytes = File.ReadAllBytes(path);
            var tf = BveText.Decode(bytes);
            var enc = tf.Encoding ?? Encoding.GetEncoding(932);
            var lines = tf.Lines;
            var outLines = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (i == 0 && tf.FirstLineIsHeader) { outLines.Add(line); continue; }
                // 「;」はコメントにしない(BVE がそう読む。RefScanner.StripListComment と同じ)。「;キー,～.x」は使われないキーとして外れる
                string body = RefScanner.StripListComment(line);
                if (body.Trim().Length == 0) continue;
                var cols = body.Split(',');
                string key = cols[0].Trim();
                if (key.Length == 0) continue;
                if (cols.Length < 2 || cols[1].Trim().Length == 0)
                {
                    // ファイルの無い行(「Rail4,」)も、BVE はキーとして読む(何も置かないストラクチャー)。マップで使うキーなら残す。
                    // 「;//説明,」のような、どこからも使われない行は落とす(数にも入れない)
                    if (r.Skipped || IsUsed(key)) outLines.Add(line);
                    continue;
                }
                r.EntriesBefore++;
                if (r.Skipped || IsUsed(key)) { r.EntriesAfter++; outLines.Add(line); }
                else r.RemovedKeys.Add(key);
            }
            if (r.Skipped) return r;
            string nl = tf.CrLf ? "\r\n" : "\n";
            var data = enc.GetBytes(string.Join(nl, outLines) + nl);
            using (var fs = File.Create(path))
            {
                if (tf.HasBom) { var pre = enc.GetPreamble(); fs.Write(pre, 0, pre.Length); }
                fs.Write(data, 0, data.Length);
            }
            return r;
        }

        /// <summary>マップを文に分ける(RefScanner.MapStatements と同じ規則だが、引用符も $ も無い文も返す)。</summary>
        private static IEnumerable<string> Statements_(IEnumerable<string> lines, bool firstLineIsHeader)
        {
            var sb = new StringBuilder();
            bool inQuote = false;
            int i = -1;
            foreach (string line in lines)
            {
                i++;
                if (i == 0 && firstLineIsHeader) continue;
                for (int c = 0; c < line.Length; c++)
                {
                    char ch = line[c];
                    if (!inQuote)
                    {
                        if (ch == '#' || (ch == '/' && c + 1 < line.Length && line[c + 1] == '/')) break;
                        if (ch == ';')
                        {
                            string s = sb.ToString().Trim();
                            if (s.Length > 0) yield return s;
                            sb.Clear();
                            continue;
                        }
                    }
                    if (ch == '\'') inQuote = !inQuote;
                    sb.Append(ch);
                }
                inQuote = false;
                if (sb.Length > 0) sb.Append(' ');
            }
            string last = sb.ToString().Trim();
            if (last.Length > 0) yield return last;
        }
    }
}
