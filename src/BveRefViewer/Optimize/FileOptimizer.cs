using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace BveRefViewer
{
    // =====================================================================
    // 「公開用にまとめる」の「ファイルを最適化する」: まとめ先のファイルを軽くする。
    // 元のファイルは変えない(まとめ先の Scenarios の中だけを書き換える)。
    // 試作 BveSlimProto(ai_codes\BveSlimProto)で効果を測ったもの(日豊線 815 系で BVE6 のメモリー 1,298 MB → 715 MB)。
    // =====================================================================

    /// <summary>最適化でする処理。</summary>
    internal sealed class OptimizeOptions
    {
        /// <summary>ストラクチャー・サウンド・3Dサウンドのリストから、マップで使わないキーの行を外す。</summary>
        public bool TrimLists = true;
        /// <summary>.x の、面に使っていないマテリアルを外し、中身が同じマテリアルを 1 つにまとめる。</summary>
        public bool CleanX = true;
        /// <summary>.x のテクスチャを DDS(DXT1 / DXT5、ミップマップ付き)にする。運転台の画像は BVE が DDS を読まないので対象外。</summary>
        public bool Dds = true;
        /// <summary>DDS にしても、元の画像(PNG など)を消さずに残す(プラグインが元の名前で読むことがあるため)。</summary>
        public bool KeepPng = false;
        /// <summary>テクスチャの長辺の上限(画素)。0 なら縮小しない。</summary>
        public int MaxTexture = 0;
        /// <summary>WAV の周波数の上限(Hz)。0 なら変えない。</summary>
        public int WavMaxRate = 44100;
        /// <summary>24/32 ビットの WAV を 16 ビットにし、左右が同じステレオをモノラルにする。</summary>
        public bool WavFormat = true;

        public bool Any => TrimLists || CleanX || Dds || MaxTexture > 0 || WavMaxRate > 0 || WavFormat;

        /// <summary>選んだ処理(完了の画面に「適用した最適化」として出す。文言は OptimizeForm と同じ)。</summary>
        public List<string> Applied()
        {
            var list = new List<string>();
            if (TrimLists) list.Add("シナリオ専用のリストを作る");
            if (CleanX) list.Add(".x のマテリアルを整理する");
            if (Dds) list.Add("テクスチャを DDS にする");
            if (Dds && KeepPng) list.Add("元の PNG を残す");
            if (MaxTexture > 0) list.Add($"テクスチャを縮小する: 長辺 {MaxTexture} 画素");
            if (WavMaxRate > 0) list.Add($"WAV の周波数を下げる: {WavMaxRate:#,0} Hz");
            if (WavFormat) list.Add("WAV を 16 ビットにし、左右が同じならモノラルにする");
            return list;
        }

        /// <summary>設定ファイルに書く形(「キー:値」を「;」でつなぐ)。</summary>
        public string ToSetting() =>
            $"lists:{B(TrimLists)};x:{B(CleanX)};dds:{B(Dds)};keeppng:{B(KeepPng)};max:{MaxTexture};wav:{WavMaxRate};wavfmt:{B(WavFormat)}";

        private static string B(bool b) => b ? "1" : "0";

        public static OptimizeOptions FromSetting(string s)
        {
            var o = new OptimizeOptions();
            if (string.IsNullOrEmpty(s)) return o;
            foreach (var part in s.Split(';'))
            {
                int c = part.IndexOf(':');
                if (c < 0) continue;
                string k = part.Substring(0, c), v = part.Substring(c + 1);
                int.TryParse(v, out int n);
                switch (k)
                {
                    case "lists": o.TrimLists = v == "1"; break;
                    case "x": o.CleanX = v == "1"; break;
                    // "gather"(同じ画像を使う .x を 1 つのフォルダに集める、試し)も廃止。読み飛ばす
                    // "dedup"(中身が同じ画像を 1 つにまとめる)は廃止。前の設定に残っていても読み飛ばす
                    case "dds": o.Dds = v == "1"; break;
                    case "keeppng": o.KeepPng = v == "1"; break;
                    case "max": o.MaxTexture = n; break;
                    case "wav": o.WavMaxRate = n; break;
                    case "wavfmt": o.WavFormat = v == "1"; break;
                }
            }
            return o;
        }
    }

    /// <summary>最適化の前後の比較と、各処理の内容。</summary>
    internal sealed class OptimizeResult
    {
        public OptimizeInventory Before, After;
        public readonly List<(string name, List<string> lines)> Steps = new List<(string, List<string>)>();
        public int Deleted;
        public long DeletedBytes;

        public string Describe()
        {
            var sb = new StringBuilder();
            sb.AppendLine("■ 読み込まれるファイル(まとめ先。外部のフォルダは含まない)");
            sb.AppendLine();
            sb.AppendLine(Pad("", 28) + Pad("前", 22) + Pad("後", 22) + "差");
            Row(sb, "ファイルの数", Before.Files.Count, After.Files.Count, false);
            Row(sb, "容量", Before.TotalSize, After.TotalSize, true);
            Row(sb, "メモリーの見積もり(BVE6)", Before.TotalMem, After.TotalMem, true);
            sb.AppendLine();
            sb.AppendLine("  メモリーの見積もりは BVE6 での目安です(BVE 本体・車両の ATS プラグインの分は含みません)。");
            sb.AppendLine();
            sb.AppendLine("■ 種類ごと(数・容量・メモリーの見積もり)");
            sb.AppendLine();
            var bc = Before.ByCategory(); var ac = After.ByCategory();
            for (int i = 0; i < bc.Count; i++)
            {
                if (bc[i].Count == 0 && ac[i].Count == 0) continue;
                if (bc[i].Size == 0 && ac[i].Size == 0)
                    sb.AppendLine($"{bc[i].Name}: 文 {bc[i].Count:#,0} → {ac[i].Count:#,0} 個、{Fmt.MB(bc[i].Mem)} → {Fmt.MB(ac[i].Mem)}");
                else
                    sb.AppendLine($"{bc[i].Name}: {bc[i].Count:#,0} → {ac[i].Count:#,0} 個、{Fmt.MB(bc[i].Size)} → {Fmt.MB(ac[i].Size)}、{Fmt.MB(bc[i].Mem)} → {Fmt.MB(ac[i].Mem)}");
            }
            sb.AppendLine();
            foreach (var (name, lines) in Steps)
            {
                sb.AppendLine("■ " + name);
                foreach (var l in lines) sb.AppendLine("  " + l);
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private static string Pad(string s, int w)
        {
            int len = s.Sum(c => c > 0x7F ? 2 : 1);
            return s + new string(' ', Math.Max(1, w - len));
        }

        private static void Row(StringBuilder sb, string name, long b, long a, bool bytes)
        {
            string f(long v) => bytes ? Fmt.MB(v) : v.ToString("#,0");
            string diff = (bytes ? Fmt.MB(a - b) : (a - b).ToString("+#,0;-#,0;0")) + (b != 0 ? $"({(a - b) * 100.0 / b:+0.0;-0.0;0}%)" : "");
            sb.AppendLine(Pad(name, 28) + Pad(f(b), 22) + Pad(f(a), 22) + diff);
        }
    }

    internal static class Fmt
    {
        public static string MB(long b) => (b / 1048576.0).ToString(Math.Abs(b) < 10 * 1048576 ? "0.00" : "#,0.0") + " MB";
    }

    /// <summary>読み込まれるファイルの一覧と、容量・メモリーの見積もり(BVE6 の実測から決めた MemoryModel で数える)。</summary>
    internal sealed class OptimizeInventory
    {
        public sealed class FileRec
        {
            public string Path;
            public FileKind Kind;
            public long Size;
            public readonly HashSet<FileKind> ParentKinds = new HashSet<FileKind>();
            /// <summary>このファイルを参照しているファイル(.x のテクスチャなら、その .x)。</summary>
            public readonly HashSet<string> ParentFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public ImageInfo Img;
            public WavFile Wav;
            public long EstMem;
            public string Category;
            /// <summary>バイナリ形式の .x から使われる画像(.x を書き換えられないので、変換しない)。</summary>
            public bool FromBinaryX;
            /// <summary>
            /// ストラクチャーリストに書いてあるだけで、マップで置かれない .x(とそのテクスチャ)。BVE6 は読み込むが、置いたものより使うメモリーが少ない。
            /// メモリーの見積もりのときだけ決める。
            /// </summary>
            public bool ListedOnly;
            /// <summary>
            /// 始まりの位置の近くに置かれる .x(とそのテクスチャ)。BVE6 の実測で、置いたときに増える分はこれだけだった。
            /// ストラクチャーリスト以外(他列車など)から使われる .x も、近くとみなす。メモリーの見積もりのときだけ決める。
            /// </summary>
            public bool NearStart;
            /// <summary>.x の頂点の数・画像のあるマテリアルの枠の数・画像ごとの枠の数(メモリーの見積もり用。バイナリ形式は数えられない)。</summary>
            public long Vertices, TexturedSlots;
            public Dictionary<string, int> SlotsByImage;
        }

        public readonly List<RefNode> Roots = new List<RefNode>();
        public readonly Dictionary<string, FileRec> Files = new Dictionary<string, FileRec>(StringComparer.OrdinalIgnoreCase);
        /// <summary>マップの文・置いた数の分(見積もり)。</summary>
        public long MapMem;
        public long MapStatements, MapPuts;
        /// <summary>見積もりをしたか(しないときは EstMem もすべて 0)。</summary>
        public bool Estimated;

        /// <summary>
        /// 読み込まれるファイルを集める。estimate のときは、メモリーの見積もりもする(マップを読み直すので時間がかかる。最適化の前後の比べだけで使う)。
        /// </summary>
        public static OptimizeInventory Scan(IEnumerable<string> rootFiles, CancellationToken token, bool estimate = false)
        {
            var inv = new OptimizeInventory();
            var session = new ScanSession();
            var binaryX = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var listKeys = new List<(string file, string key)>(); // ストラクチャーリストから読まれる .x とそのキー
            foreach (var f in rootFiles)
            {
                token.ThrowIfCancellationRequested();
                var root = new RefScanner { CheckTextures = true, Session = session, Token = token }.ScanRoot(f);
                inv.Roots.Add(root);
                foreach (var n in root.DescendantsAndSelf())
                {
                    if (n.Kind == FileKind.Folder || !n.Exists) continue;
                    if (!inv.Files.TryGetValue(n.FullPath, out var rec))
                    {
                        rec = new FileRec { Path = n.FullPath, Kind = n.Kind };
                        try { rec.Size = new FileInfo(n.FullPath).Length; } catch (IOException) { }
                        inv.Files[n.FullPath] = rec;
                    }
                    if (n.Parent == null) continue;
                    rec.ParentKinds.Add(n.Parent.Kind);
                    rec.ParentFiles.Add(n.Parent.FullPath);
                    if (n.Parent.Kind == FileKind.Model && IsBinaryX(n.Parent.FullPath, binaryX)) rec.FromBinaryX = true;
                    if (n.Parent.Kind == FileKind.StructureList && n.Key != null) listKeys.Add((n.FullPath, n.Key));
                }
            }
            session.Clear();
            if (estimate) inv.Estimate(listKeys, token);
            else foreach (var rec in inv.Files.Values) Measure(rec); // 画像・WAV の情報は最適化の処理でも使う
            return inv;
        }

        /// <summary>
        /// メモリーの見積もり。マップ(シナリオの Route ごと)を読んで、置かれるストラクチャーのキー・文の数・置いた数を数え、
        /// ファイルごとに MemoryModel で数える。
        /// </summary>
        private void Estimate(List<(string file, string key)> listKeys, CancellationToken token)
        {
            Estimated = true;
            var nodes = Roots.SelectMany(r => r.DescendantsAndSelf()).ToList();
            var trim = new ListTrim();
            foreach (var route in nodes.Where(n => n.Kind == FileKind.Route && n.Parent?.Kind == FileKind.Scenario && n.Exists)
                                       .Select(n => n.FullPath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                trim.CollectFromMap(route);
            }
            foreach (var p in nodes.Where(n => n.Exists && (n.Kind == FileKind.OtherTrain || n.Kind == FileKind.SignalList || n.Kind == FileKind.StationList))
                                   .Select(n => n.FullPath).Distinct(StringComparer.OrdinalIgnoreCase))
                trim.CollectFromKeyFile(p);
            MapStatements = trim.Statements; MapPuts = trim.Puts + trim.RepeaterPlacements;
            MapMem = MemoryModel.Map(trim.Statements, trim.Puts, trim.RepeaterPlacements, trim.Sound3DPuts);

            // ストラクチャーリストからだけ読まれ、どのキーもマップで使われない .x は「書いてあるだけ」(キーの式が決まらないときは置かれる側に倒す)
            bool unresolved = trim.Unresolved.ContainsKey("structure");
            var placedByList = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var (file, key) in listKeys)
            {
                bool used = unresolved || trim.IsUsed(key);
                placedByList[file] = placedByList.TryGetValue(file, out bool b) ? b || used : used;
            }
            var nearByList = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var (file, key) in listKeys)
            {
                bool near = trim.IsNearStart(key);
                nearByList[file] = nearByList.TryGetValue(file, out bool b) ? b || near : near;
            }
            foreach (var r in Files.Values.Where(r => r.Kind == FileKind.Model))
            {
                bool onlyFromLists = r.ParentKinds.All(k => k == FileKind.StructureList);
                r.ListedOnly = placedByList.TryGetValue(r.Path, out bool placed) && !placed && onlyFromLists;
                r.NearStart = !onlyFromLists || (nearByList.TryGetValue(r.Path, out bool near) && near);
            }
            // テクスチャは、使う .x がすべて「書いてあるだけ」なら同じ扱い
            foreach (var r in Files.Values.Where(r => r.Kind == FileKind.Image && r.ParentKinds.Count > 0 && r.ParentKinds.All(k => k == FileKind.Model)))
                r.ListedOnly = r.ParentFiles.All(x => Files.TryGetValue(x, out var xr) && xr.ListedOnly);
            foreach (var rec in Files.Values) Measure(rec);
            // バイナリ形式の .x は枠を数えられないので、使う画像 1 枚につき 1 枠とする
            var imagesByX = Files.Values.Where(r => r.Kind == FileKind.Image).SelectMany(r => r.ParentFiles.Select(x => (x, r))).ToLookup(p => p.x, p => p.r, StringComparer.OrdinalIgnoreCase);
            foreach (var r in Files.Values.Where(r => r.Kind == FileKind.Model && r.SlotsByImage == null))
            {
                r.TexturedSlots = imagesByX[r.Path].Count();
                r.EstMem = MemoryModel.Mesh(0, r.TexturedSlots, r.NearStart);
            }
            // テクスチャはマテリアルの枠ごとに読み込まれるので、使う .x の枠の数だけ数える(始まりの近くに置いた .x からは、その分を足して)
            foreach (var r in Files.Values.Where(r => r.Kind == FileKind.Image && r.ParentKinds.Contains(FileKind.Model)))
            {
                long sum = 0;
                foreach (var x in r.ParentFiles)
                {
                    if (Files.TryGetValue(x, out var xr) && xr.Kind == FileKind.Model)
                    {
                        int slots = xr.SlotsByImage != null && xr.SlotsByImage.TryGetValue(r.Path, out int n) && n > 0 ? n : 1;
                        sum += slots * MemoryModel.Texture(r.Img, xr.NearStart);
                    }
                    else sum += MemoryModel.Image(r.Img);
                }
                r.EstMem = sum;
            }
        }

        private static bool IsBinaryX(string path, Dictionary<string, bool> cache)
        {
            if (cache.TryGetValue(path, out bool b)) return b;
            b = false;
            try
            {
                var h = new byte[16];
                using (var fs = File.OpenRead(path)) fs.Read(h, 0, 16);
                b = Encoding.ASCII.GetString(h, 8, 3) != "txt";
            }
            catch (IOException) { }
            return cache[path] = b;
        }

        private static void Measure(FileRec r)
        {
            string ext = System.IO.Path.GetExtension(r.Path).ToLowerInvariant();
            if (r.Kind == FileKind.Image)
            {
                r.Category = r.ParentKinds.Contains(FileKind.Model) ? "テクスチャ(ストラクチャー)" : "画像";
                r.Img = ImageInfo.Read(r.Path);
                r.EstMem = MemoryModel.Image(r.Img);
            }
            else if (ext == ".wav")
            {
                r.Category = "音";
                r.Wav = WavFile.ReadHeader(r.Path);
                r.EstMem = MemoryModel.Wav(r.Wav.Error == null ? r.Wav.DataBytes : r.Size);
            }
            else if (ext == ".x")
            {
                r.Category = "ストラクチャー(.x)";
                try
                {
                    var x = XFile.Load(r.Path);
                    // バイナリ形式の .x は数えられないので、ここでは数えない(Estimate で、使う画像の数から数える)
                    if (x.IsText)
                    {
                        x.CountForMemory(out long vertices, out var slots);
                        string dir = System.IO.Path.GetDirectoryName(r.Path);
                        r.Vertices = vertices;
                        r.SlotsByImage = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        foreach (var t in slots.Where(t => t != null))
                        {
                            r.TexturedSlots++;
                            string full;
                            try { full = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, t.Replace('/', '\\'))); }
                            catch (ArgumentException) { continue; }
                            catch (NotSupportedException) { continue; }
                            r.SlotsByImage[full] = r.SlotsByImage.TryGetValue(full, out int n) ? n + 1 : 1;
                        }
                        r.EstMem = MemoryModel.Mesh(r.Vertices, r.TexturedSlots, r.NearStart);
                    }
                }
                catch (Exception) { }
            }
            else if (ext == ".dll") r.Category = "プラグイン";
            else r.Category = "設定・マップなど";
        }

        public long TotalSize => Files.Values.Sum(f => f.Size);
        /// <summary>メモリーの見積もりの合計(ファイル+マップの文・置いた数。BVE 本体・プラグインの分は含まない)。</summary>
        public long TotalMem => Files.Values.Sum(f => f.EstMem) + MapMem;

        public sealed class CatSum { public string Name; public long Count; public long Size, Mem; }

        public static readonly string[] CategoryOrder =
            { "テクスチャ(ストラクチャー)", "画像", "ストラクチャー(.x)", "音", "設定・マップなど", "プラグイン" };

        public List<CatSum> ByCategory()
        {
            var list = CategoryOrder.Select(c =>
            {
                var fs = Files.Values.Where(f => f.Category == c).ToList();
                return new CatSum { Name = c, Count = fs.Count, Size = fs.Sum(f => f.Size), Mem = fs.Sum(f => f.EstMem) };
            }).ToList();
            list.Add(new CatSum { Name = "マップの文・置いた数", Count = MapStatements, Mem = MapMem });
            return list;
        }
    }

    /// <summary>まとめ先のファイルを最適化する。</summary>
    internal sealed class FileOptimizer
    {
        private readonly PublishPlan plan;
        private readonly OptimizeOptions opt;
        private readonly string outScenarios;
        private readonly List<string> roots;
        private readonly IProgress<string> progress;
        private readonly CancellationToken token;
        private readonly OptimizeResult result = new OptimizeResult();

        private FileOptimizer(PublishPlan plan, string outDir, OptimizeOptions opt, IProgress<string> progress, CancellationToken token)
        {
            this.plan = plan; this.opt = opt; this.progress = progress; this.token = token;
            outScenarios = Path.GetFullPath(Publisher.OutputScenarios(outDir)).TrimEnd('\\');
            // 調べ直す入口: まとめたシナリオ・車両ファイル(まとめ先のもの)
            roots = plan.Roots.Select(r => Publisher.RelativeTo(r.FullPath, plan.ScenariosRoot))
                              .Where(rel => !string.IsNullOrEmpty(rel))
                              .Select(rel => Path.Combine(outScenarios, rel))
                              .Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Publisher.Copy のあとに呼ぶ。まとめ先の Scenarios の中だけを書き換える。</summary>
        public static OptimizeResult Run(PublishPlan plan, string outDir, OptimizeOptions opt, IProgress<string> progress, CancellationToken token)
            => new FileOptimizer(plan, outDir, opt, progress, token).RunCore();

        private OptimizeResult RunCore()
        {
            Report("最適化の前のファイルを調べています…");
            result.Before = Rescan(true);
            var beforeFiles = new HashSet<string>(result.Before.Files.Keys, StringComparer.OrdinalIgnoreCase);
            // プラグイン(ATS・BveEX・ライブラリ)の DLL があるフォルダのファイルは変えない・消さない
            pluginFolders = Publisher.PluginFolders(result.Before.Roots,
                n => n.Kind == FileKind.AtsPlugin || n.Kind == FileKind.AtsExPlugin || n.Kind == FileKind.Library);
            if (opt.TrimLists) { Report("リストを削っています…"); TrimLists(); }
            if (opt.CleanX) { Report(".x のマテリアルを整理しています…"); CleanX(); }
            if (opt.Dds || opt.MaxTexture > 0) { Report("テクスチャを変換しています…"); Textures(); }
            if (opt.WavMaxRate > 0 || opt.WavFormat) { Report("WAV を変換しています…"); Wavs(); }
            Report("最適化のあとのファイルを調べています…");
            result.After = Rescan(true);
            RemoveOrphans(beforeFiles);
            int noOpt = plan.Items.Values.Count(i => i.Checked && i.NoOptimize);
            if (noOpt > 0)
                result.Steps.Add(("最適化しないファイル", new List<string> { $"「最適化しない」にしたファイル {noOpt:#,0} 個は変えていない" }));
            if (pluginFolders.Count > 0)
                result.Steps.Add(("プラグインのフォルダ", new List<string>
                {
                    $"プラグインの DLL があるフォルダ {pluginFolders.Count:#,0} か所のファイルは変えていない(プラグインが画像などを名前で読むことがあるため)",
                }));
            return result;
        }

        /// <summary>DDS にしたが、「元の PNG を残す」で消さない元の画像。</summary>
        private readonly HashSet<string> keepOriginals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>プラグインのフォルダ(Publisher.PluginFolders)。recursive なら下のフォルダも含む。</summary>
        private List<(string folder, bool recursive)> pluginFolders = new List<(string, bool)>();

        private bool InPluginFolder(string full)
        {
            string dir = Path.GetDirectoryName(full);
            foreach (var (folder, recursive) in pluginFolders)
            {
                if (recursive ? Publisher.IsUnder(dir, folder) : string.Equals(dir.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private void Report(string s) => progress?.Report(s);

        private OptimizeInventory Rescan(bool estimate = false) => OptimizeInventory.Scan(roots, token, estimate);

        /// <summary>書き換えてよいファイルか(まとめ先の Scenarios の中で、ジャンクションを通らない実ファイル)。</summary>
        private bool Writable(string path)
        {
            string full = Path.GetFullPath(path);
            if (!full.StartsWith(outScenarios + "\\", StringComparison.OrdinalIgnoreCase)) return false;
            if (InPluginFolder(full)) return false;
            // 利用者が「最適化しない」にしたファイル
            if (plan.Items.TryGetValue(Rel(full), out var pi) && pi.NoOptimize) return false;
            for (var d = new DirectoryInfo(Path.GetDirectoryName(full)); d != null && d.FullName.TrimEnd('\\').Length > outScenarios.Length; d = d.Parent)
                if ((d.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            return File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) == 0;
        }

        private string Rel(string p) => p.StartsWith(outScenarios + "\\", StringComparison.OrdinalIgnoreCase) ? p.Substring(outScenarios.Length + 1) : p;

        // ------------------------------------------------------------------
        // シナリオ専用のリスト
        // ------------------------------------------------------------------

        /// <summary>
        /// シナリオ専用のリスト: マップ(シナリオの Route)ごとに、使うキーの行だけにしたリストを「元の名前_マップの名前」の新しいファイルに作り、
        /// マップの Load の文をそのファイルに書き換える。元のリストは書き換えない(同じリストを使うほかのシナリオと混じらないように)。
        /// Load の文が include したファイルにあるときは、そのファイルも「元の名前_マップの名前」で写してから書き換える(ほかのマップと共有しているため)。
        /// Load・include を式で書いているなど、名前を書き換えられないリストは削らない。
        /// </summary>
        private void TrimLists()
        {
            var lines = new List<string>();
            var inv = Rescan();
            var nodes = inv.Roots.SelectMany(r => r.DescendantsAndSelf()).ToList();
            // 「上で展開済み」のノードは子を持たないので、同じファイルの展開済みのノードから子をたどる
            var expanded = new Dictionary<string, RefNode>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in nodes)
                if (n.Exists && !n.Duplicate && n.Children.Count > 0 && !expanded.ContainsKey(n.FullPath)) expanded[n.FullPath] = n;

            // BveEX のプラグインは、ストラクチャーリストのキーを名前で使うことがある(DLL の中にキーの名前を持っているもの)。
            // DLL の中の文字列と、プラグインのフォルダの設定ファイルの値もキーの候補にする(どのマップにも足す)
            var pluginDlls = new List<string>(); var pluginKeyFiles = new List<string>();
            foreach (var (folder, recursive) in Publisher.PluginFolders(inv.Roots, n => n.Kind == FileKind.AtsExPlugin))
            {
                var files = recursive ? FileWalker.EnumerateFileInfos(folder, token).Select(f => f.FullName)
                                      : FileWalker.Safe(() => Directory.EnumerateFiles(folder));
                foreach (var f in files.Take(3000))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext == ".dll") pluginDlls.Add(f);
                    else if (ext == ".xml" || ext == ".json" || ext == ".txt" || ext == ".csv" || ext == ".ini") pluginKeyFiles.Add(f);
                }
            }
            if (pluginDlls.Count > 0) lines.Add($"BveEX のプラグインの DLL {pluginDlls.Count:#,0} 個の中の文字列と、プラグインのフォルダの設定もキーの候補にした");

            var rootMaps = nodes.Where(n => n.Kind == FileKind.Route && n.Parent?.Kind == FileKind.Scenario && n.Exists)
                                .Select(n => n.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            int made = 0;
            foreach (var root in rootMaps)
            {
                token.ThrowIfCancellationRequested();
                // このマップから読まれるリスト(と、Load の文があるファイルまでの include のつながり)・キーの候補になるファイル
                var lists = new List<(RefNode list, List<string> chain)>();
                var keyFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                void Walk(string path, List<string> chain)
                {
                    if (!expanded.TryGetValue(path, out var node)) return;
                    foreach (var c in node.Children)
                    {
                        if (!c.Exists) continue;
                        if (c.Kind == FileKind.Route) { if (!chain.Contains(c.FullPath, StringComparer.OrdinalIgnoreCase)) Walk(c.FullPath, chain.Concat(new[] { c.FullPath }).ToList()); }
                        else if (c.Kind == FileKind.StructureList || c.Kind == FileKind.SoundList || c.Kind == FileKind.Sound3DList) lists.Add((c, chain));
                        else if (c.Kind == FileKind.OtherTrain || c.Kind == FileKind.SignalList || c.Kind == FileKind.StationList) keyFiles.Add(c.FullPath);
                    }
                }
                Walk(root, new List<string> { root });
                if (lists.Count == 0) continue;

                var trim = new ListTrim();
                trim.CollectFromMap(root);
                foreach (var kf in keyFiles) trim.CollectFromKeyFile(kf);
                foreach (var d in pluginDlls) trim.CollectFromDll(d);
                foreach (var kf in pluginKeyFiles) trim.CollectFromKeyFile(kf);
                foreach (var kv in trim.Unresolved) lines.Add($"{Rel(root)}: キーの決まらない文({kv.Key}): {kv.Value}");

                string baseDir = Path.GetDirectoryName(root);
                string suffix = Path.GetFileNameWithoutExtension(root);
                var newName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // 元 → 新しい名前(include の写しとリスト)
                var dirNames = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                string NewPath(string p)
                {
                    if (newName.TryGetValue(p, out var q)) return q;
                    string dir = Path.GetDirectoryName(p);
                    if (!dirNames.TryGetValue(dir, out var names))
                        dirNames[dir] = names = new HashSet<string>(FileWalker.Safe(() => Directory.EnumerateFiles(dir)).Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
                    return newName[p] = Path.Combine(dir, Unique(names, Path.GetFileNameWithoutExtension(p) + "_" + suffix + Path.GetExtension(p)));
                }
                var edits = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase); // 書き換えるファイル(元の場所) → 指す先の元 → 新
                void Edit(string file, string from, string to)
                {
                    if (!edits.TryGetValue(file, out var m)) edits[file] = m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    m[from] = to;
                }
                Dictionary<string, string> One(string from) => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [from] = from };
                var todo = new List<(string list, string newList, string kind)>();

                foreach (var (l, chain) in lists.GroupBy(x => x.list.FullPath, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
                {
                    string kind = l.Kind == FileKind.StructureList ? "structure" : l.Kind == FileKind.SoundList ? "sound" : "sound3d";
                    if (trim.Unresolved.TryGetValue(kind, out string why)) { lines.Add($"{Rel(l.FullPath)}: キーの決まらない文があるため削らない: {why}"); continue; }
                    if (!Writable(l.FullPath) || chain.Any(f => !Writable(f))) continue;
                    // Load の文と、そこまでの include が、引用符で書いたファイル名か(式なら書き換えられない)
                    bool ok = MapEdit.Count(chain[chain.Count - 1], baseDir, One(l.FullPath)) > 0;
                    for (int i = 1; ok && i < chain.Count; i++) ok = MapEdit.Count(chain[i - 1], baseDir, One(chain[i])) > 0;
                    if (!ok) { lines.Add($"{Rel(l.FullPath)}: マップで式を使って読み込んでいるため、名前を変えられず削らない"); continue; }
                    string nl = NewPath(l.FullPath);
                    Edit(chain[chain.Count - 1], l.FullPath, nl);
                    for (int i = 1; i < chain.Count; i++) Edit(chain[i - 1], chain[i], NewPath(chain[i]));
                    todo.Add((l.FullPath, nl, kind));
                }
                if (todo.Count == 0) continue;

                // 書き換える: マップ(最上位)はその場で、include したファイルは「_マップの名前」の写しに
                foreach (var kv in edits)
                {
                    string dest = string.Equals(kv.Key, root, StringComparison.OrdinalIgnoreCase) ? root : newName[kv.Key];
                    MapEdit.Rewrite(kv.Key, dest, baseDir, kv.Value);
                }
                int includes = edits.Keys.Count(k => !string.Equals(k, root, StringComparison.OrdinalIgnoreCase));
                foreach (var (list, newList, kind) in todo)
                {
                    File.Copy(list, newList, false);
                    var r = trim.Trim(newList, kind);
                    lines.Add($"{Rel(list)} → {Path.GetFileName(newList)}: {r.EntriesBefore:#,0} 行 → {r.EntriesAfter:#,0} 行");
                    made++;
                }
                lines.Add($"{Rel(root)}: リストを読み込む文を書き換えた" + (includes > 0 ? $"(include したファイル {includes:#,0} 個は「_{suffix}」を付けた写しにした)" : ""));
            }
            if (made == 0 && !lines.Any(l => l.Contains("削らない"))) lines.Add("リストはありません");
            result.Steps.Add(("シナリオ専用のリスト(使わないキーの行を外した、マップごとの新しいリスト)", lines));
        }

        /// <summary>フォルダの中で重ならない名前(重なれば「名前_2.拡張子」など)。決めた名前は names に足す。</summary>
        private static string Unique(HashSet<string> names, string name)
        {
            string n = name;
            for (int k = 2; names.Contains(n); k++) n = Path.GetFileNameWithoutExtension(name) + "_" + k + Path.GetExtension(name);
            names.Add(n);
            return n;
        }

        // ------------------------------------------------------------------
        // .x のマテリアル
        // ------------------------------------------------------------------

        private void CleanX()
        {
            var inv = Rescan();
            int files = 0, removed = 0, merged = 0;
            foreach (var f in inv.Files.Values.Where(f => f.Category == "ストラクチャー(.x)"))
            {
                token.ThrowIfCancellationRequested();
                if (!Writable(f.Path)) continue;
                var x = XFile.Load(f.Path);
                if (!x.IsText) continue;
                var r = x.CleanMaterials(true, true);
                if (!r.Changed) continue;
                x.Save(f.Path);
                files++; removed += r.RemovedUnused; merged += r.Merged;
            }
            result.Steps.Add((".x のマテリアルの整理", new List<string>
            {
                $"書き換えた .x {files:#,0} 個: 使っていないマテリアル {removed:#,0} 個を外し、同じマテリアル {merged:#,0} 個をまとめた",
            }));
        }

        // ------------------------------------------------------------------
        // テクスチャ(縮小・DDS)
        // ------------------------------------------------------------------

        private void Textures()
        {
            var lines = new List<string>();
            var inv = Rescan();
            // .x からだけ使われる画像(運転台・停車場リストなどからも使われるものは触らない。BVE は運転台の DDS を読まない)
            var texs = inv.Files.Values.Where(f => f.Img != null && f.Img.Error == null && f.ParentKinds.Count > 0
                                                   && f.ParentKinds.All(k => k == FileKind.Model) && !f.FromBinaryX && Writable(f.Path)
                                                   // 使う .x を全部書き換えられるときだけ(プラグインのフォルダの .x は書き換えない)
                                                   && f.ParentFiles.All(Writable)).ToList();
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // 中身が同じ画像を 1 つにまとめる処理は外した(.x から別のフォルダの画像を指すことになるが、BVE ではテクスチャに相対パスが使えないため)。
            // DDS は元の画像と同じフォルダに作るので、.x が指すフォルダは変わらない

            int resized = 0, toDds = 0, failed = 0, dxt1 = 0, dxt1a = 0, dxt5 = 0;
            foreach (var f in texs)
            {
                token.ThrowIfCancellationRequested();
                var info = f.Img;
                bool isDds = info.Format.StartsWith("DDS");
                if (isDds || info.Format == "TGA") continue; // DDS・TGA は変えない
                int tw = info.Width, th = info.Height;
                if (opt.MaxTexture > 0 && Math.Max(tw, th) > opt.MaxTexture)
                {
                    double s = (double)opt.MaxTexture / Math.Max(tw, th);
                    tw = Math.Max(1, (int)Math.Round(tw * s)); th = Math.Max(1, (int)Math.Round(th * s));
                }
                if (opt.Dds) { tw = NearPow2(tw, opt.MaxTexture); th = NearPow2(th, opt.MaxTexture); }
                bool wantResize = tw != info.Width || th != info.Height;
                if (!opt.Dds && !wantResize) continue;
                try
                {
                    var img = TextureImage.Load(f.Path);
                    if (wantResize) { img = TextureImage.Resize(img, tw, th); resized++; }
                    if (opt.Dds)
                    {
                        img.AlphaKind(out bool anyAlpha, out bool binary);
                        var kind = !anyAlpha ? DdsWriter.Kind.Dxt1 : binary ? DdsWriter.Kind.Dxt1Alpha : DdsWriter.Kind.Dxt5;
                        if (kind == DdsWriter.Kind.Dxt1) dxt1++; else if (kind == DdsWriter.Kind.Dxt1Alpha) dxt1a++; else dxt5++;
                        string dds = Path.ChangeExtension(f.Path, ".dds");
                        if (File.Exists(dds))
                            dds = Path.Combine(Path.GetDirectoryName(f.Path), Path.GetFileNameWithoutExtension(f.Path) + "_" + Path.GetExtension(f.Path).TrimStart('.') + ".dds");
                        DdsWriter.Write(dds, img, kind, true);
                        map[f.Path] = dds;
                        if (opt.KeepPng) keepOriginals.Add(f.Path);
                        toDds++;
                    }
                    else TextureImage.Save(img, f.Path, info.Format);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    failed++;
                    if (failed <= 10) lines.Add($"変換できない: {Rel(f.Path)}({ex.Message})");
                }
            }

            int xEdited = 0;
            foreach (var x in inv.Files.Values.Where(f => f.Category == "ストラクチャー(.x)" && Writable(f.Path)))
            {
                token.ThrowIfCancellationRequested();
                var xf = XFile.Load(x.Path);
                if (!xf.IsText) continue;
                if (xf.RenameTextures(x.Path, map) > 0) { xf.Save(x.Path); xEdited++; }
            }
            if (opt.MaxTexture > 0) lines.Add($"縮小した画像 {resized:#,0} 個(長辺 {opt.MaxTexture} 画素まで)");
            if (opt.Dds) lines.Add($"DDS にした画像 {toDds:#,0} 個(DXT1 {dxt1:#,0}・1 ビットの透明付き DXT1 {dxt1a:#,0}・DXT5 {dxt5:#,0})");
            if (opt.Dds && opt.KeepPng && toDds > 0) lines.Add($"元の画像 {toDds:#,0} 個は消さずに残す");
            if (failed > 0) lines.Add($"変換できなかった画像 {failed:#,0} 個(元のまま)");
            lines.Add($"テクスチャのパスを書き換えた .x {xEdited:#,0} 個");
            result.Steps.Add(("テクスチャ", lines));
        }

        /// <summary>近い 2 のべき乗(縮小を優先する。DXT は 4 の倍数が要る)。</summary>
        internal static int NearPow2(int v, int max)
        {
            int lo = 1; while (lo * 2 <= v) lo *= 2;
            int hi = lo * 2;
            int r = (v - lo) <= (hi - v) * 0.5 ? lo : hi;
            if (max > 0 && r > max) r = lo;
            return Math.Max(4, r);
        }

        // ------------------------------------------------------------------
        // WAV
        // ------------------------------------------------------------------

        private void Wavs()
        {
            var inv = Rescan();
            int n = 0, rate = 0, bits = 0, mono = 0, failed = 0;
            foreach (var f in inv.Files.Values.Where(f => f.Wav != null && f.Wav.Error == null))
            {
                token.ThrowIfCancellationRequested();
                var h = f.Wav;
                bool needRate = opt.WavMaxRate > 0 && h.SampleRate > opt.WavMaxRate;
                bool needBits = opt.WavFormat && h.Bits > 16;
                bool maybeMono = opt.WavFormat && h.Channels == 2;
                if (!needRate && !needBits && !maybeMono) continue;
                if (!Writable(f.Path)) continue;
                var w = WavFile.ReadAll(f.Path);
                if (w.Error != null) { failed++; continue; }
                bool doMono = maybeMono && w.IsDualMono();
                if (!needRate && !needBits && !doMono) continue;
                if (doMono) { w.ToMono(); mono++; }
                double ratio = 1;
                if (needRate) { int from = w.SampleRate; w.Resample(opt.WavMaxRate, w.LooksLooped()); ratio = (double)opt.WavMaxRate / from; rate++; }
                if (needBits) bits++;
                w.Write16(f.Path, ratio);
                n++;
            }
            var lines = new List<string> { $"書き換えた WAV {n:#,0} 個: 周波数を下げた {rate:#,0}・16 ビットにした {bits:#,0}・左右が同じなのでモノラルにした {mono:#,0}" };
            if (failed > 0) lines.Add($"読めなかった WAV {failed:#,0} 個(元のまま)");
            result.Steps.Add(("WAV", lines));
        }

        // ------------------------------------------------------------------
        // 使われなくなったファイル
        // ------------------------------------------------------------------

        /// <summary>
        /// 最適化の前は読み込まれていて、あとでは読み込まれなくなったファイルを消す(リストから外れたストラクチャー、DDS に置き換えた画像など)。
        /// 消すのは、まとめるときに読み込まれていたファイル(PublishItem.Referenced)だけ。利用者が加えたファイル・Readme などは消さない。
        /// </summary>
        private void RemoveOrphans(HashSet<string> before)
        {
            int n = 0; long bytes = 0;
            foreach (var f in before)
            {
                if (result.After.Files.ContainsKey(f) || !Writable(f) || keepOriginals.Contains(f)) continue;
                if (!plan.Items.TryGetValue(Rel(f), out var item) || !item.Referenced || item.Manual) continue;
                bytes += new FileInfo(f).Length;
                File.Delete(f); n++;
            }
            result.Deleted = n; result.DeletedBytes = bytes;
            result.Steps.Add(("読み込まれなくなったファイル", new List<string> { $"{n:#,0} 個・{Fmt.MB(bytes)} をまとめ先から消した" }));
        }
    }
}
