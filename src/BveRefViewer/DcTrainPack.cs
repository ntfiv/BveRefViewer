using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace BveRefViewer
{
    // =====================================================================
    // 気動車車両パック BveDcTrainPack(https://github.com/mikangogo/BveDcTrainPack )の版の情報
    // =====================================================================

    /// <summary>
    /// パックの全コミットについて、どのファイルがあったか・ブレーキの DLL が何を必須にしていたかの情報。
    /// exe に埋め込んだ DcTrainPack.dat(tools\DcPackData で生成)から読む。
    /// </summary>
    internal sealed class DcPackData
    {
        internal sealed class Commit
        {
            public int Index;
            public string Id, Date, Subject;
            public string Label => $"{Id}({Date})";
        }

        /// <summary>AutomaticBrakeSystem.dll の1つの版が知っている方式の名前と、方式ごとの必須の項目。</summary>
        internal sealed class BrakeDll
        {
            public bool[] At;
            public readonly HashSet<string> Systems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> Formations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string[]> Required = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        }

        public readonly List<Commit> Commits = new List<Commit>();
        /// <summary>パス(小文字、/ 区切り) → 各版にあるか。</summary>
        private readonly Dictionary<string, bool[]> files = new Dictionary<string, bool[]>();
        /// <summary>フォルダ(小文字、/ 区切り) → 各版にあるか(中にファイルが1つでもあれば「ある」)。</summary>
        private readonly Dictionary<string, bool[]> dirs = new Dictionary<string, bool[]>();
        /// <summary>DLL(小文字のパス, blob id) → その中身だった版。</summary>
        public readonly Dictionary<(string path, string oid), bool[]> DllBlobs = new Dictionary<(string, string), bool[]>();
        public readonly List<BrakeDll> Brakes = new List<BrakeDll>();
        /// <summary>方式ごとの古いブレーキ DLL(c26.dll など) → その DLL がある版。</summary>
        public readonly Dictionary<string, bool[]> OldBrakeDlls = new Dictionary<string, bool[]>(StringComparer.OrdinalIgnoreCase);
        /// <summary>古いブレーキ DLL(ファイル名) → 項目名 → その項目名を知っている版(全部の版が知っている項目は入っていない)。</summary>
        public readonly Dictionary<string, Dictionary<string, bool[]>> OldBrakeWords =
            new Dictionary<string, Dictionary<string, bool[]>>(StringComparer.OrdinalIgnoreCase);
        public readonly List<(string from, string to, string note)> Renames = new List<(string, string, string)>();
        public readonly List<(string from, string note)> Moves = new List<(string, string)>();

        public Commit Latest => Commits[Commits.Count - 1];

        private static readonly Lazy<DcPackData> instance = new Lazy<DcPackData>(Load);
        /// <summary>埋め込みのデータ(読めなければnull)。</summary>
        public static DcPackData Instance => instance.Value;

        private static DcPackData Load()
        {
            try
            {
                using (var s = typeof(DcPackData).Assembly.GetManifestResourceStream("DcTrainPack.dat"))
                using (var r = new StreamReader(s, Encoding.UTF8))
                    return Parse(r.ReadToEnd());
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static DcPackData Parse(string text)
        {
            var d = new DcPackData();
            var lines = text.Replace("\r\n", "\n").Split('\n');
            // コミットの数が分かってから範囲を読むので、先にコミットだけ数える
            foreach (var l in lines)
                if (l.StartsWith("C\t"))
                {
                    var p = l.Split('\t');
                    d.Commits.Add(new Commit { Index = d.Commits.Count, Id = p[1], Date = p[2], Subject = p.Length > 3 ? p[3] : "" });
                }
            int n = d.Commits.Count;
            BrakeDll cur = null;
            string curRange = null;
            foreach (var l in lines)
            {
                if (l.Length < 2 || l[1] != '\t') continue;
                var p = l.Split('\t');
                switch (l[0])
                {
                    case 'F':
                    {
                        var at = ParseRanges(p[1], n);
                        string path = p[2].ToLowerInvariant();
                        d.files[path] = at;
                        for (int i = path.IndexOf('/'); i >= 0; i = path.IndexOf('/', i + 1))
                        {
                            string dir = path.Substring(0, i);
                            if (!d.dirs.TryGetValue(dir, out var da)) d.dirs[dir] = da = new bool[n];
                            for (int k = 0; k < n; k++) da[k] |= at[k];
                        }
                        break;
                    }
                    case 'H':
                        d.DllBlobs[(p[2].ToLowerInvariant(), p[3])] = ParseRanges(p[1], n);
                        break;
                    case 'S':
                    case 'B':
                    case 'Q':
                        if (cur == null || p[1] != curRange)
                        {
                            cur = new BrakeDll { At = ParseRanges(p[1], n) };
                            curRange = p[1];
                            d.Brakes.Add(cur);
                        }
                        if (l[0] == 'S') foreach (var x in Split(p[2])) cur.Systems.Add(x);
                        else if (l[0] == 'B') foreach (var x in Split(p.Length > 2 ? p[2] : "")) cur.Formations.Add(x);
                        else cur.Required[p[2]] = Split(p[3]);
                        break;
                    case 'D':
                        d.OldBrakeDlls[p[1]] = ParseRanges(p[2], n);
                        break;
                    case 'W':
                        if (!d.OldBrakeWords.TryGetValue(p[1], out var words))
                            d.OldBrakeWords[p[1]] = words = new Dictionary<string, bool[]>(StringComparer.OrdinalIgnoreCase);
                        words[p[3]] = ParseRanges(p[2], n);
                        break;
                    case 'R':
                        d.Renames.Add((p[1], p[2], p.Length > 3 ? p[3] : ""));
                        break;
                    case 'M':
                        d.Moves.Add((p[1], p.Length > 2 ? p[2] : ""));
                        break;
                }
            }
            return d;
        }

        private static string[] Split(string s) => s.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);

        private static bool[] ParseRanges(string s, int n)
        {
            var at = new bool[n];
            foreach (var part in Split(s))
            {
                int dash = part.IndexOf('-');
                int a = int.Parse(dash < 0 ? part : part.Substring(0, dash), CultureInfo.InvariantCulture);
                int b = dash < 0 ? a : int.Parse(part.Substring(dash + 1), CultureInfo.InvariantCulture);
                for (int i = a; i <= b && i < n; i++) at[i] = true;
            }
            return at;
        }

        /// <summary>その版にファイルかフォルダがあるか(rel は / 区切り、末尾の / は無し)。</summary>
        public bool Exists(string rel, int commit)
        {
            string r = rel.ToLowerInvariant();
            return (files.TryGetValue(r, out var f) && f[commit]) || (dirs.TryGetValue(r, out var d) && d[commit]);
        }

        /// <summary>パックの中のファイルとして、どれかの版にあったか(パックに関係ないパスを除くのに使う)。</summary>
        public bool EverExists(string rel)
        {
            string r = rel.ToLowerInvariant();
            return files.ContainsKey(r) || dirs.ContainsKey(r);
        }

        public BrakeDll BrakeAt(int commit) => Brakes.FirstOrDefault(b => b.At[commit]);

        /// <summary>今入っているパックの版を見分けるのに、ファイルの有無を比べるパス(ノッチ曲線・PluginSettings・DLL)。</summary>
        internal static bool IsListed(string rel)
            => rel.StartsWith("notch/") || rel.StartsWith("pluginsettings/") || IsPluginDll(rel);

        internal static bool IsPluginDll(string rel)
            => rel.EndsWith(".dll") && (rel.StartsWith("plugin/") || rel.StartsWith("plugin64/"));

        /// <summary>その版にあった「比べるパス」の一覧。</summary>
        public HashSet<string> ListedAt(int commit)
            => new HashSet<string>(files.Where(kv => kv.Value[commit] && IsListed(kv.Key)).Select(kv => kv.Key));

        /// <summary>範囲の表示。例: 「c94a444(2024-09-18)〜a1667cf(2024-09-18)、bf1717a(2024-09-30)〜最新」</summary>
        public string Ranges(Func<int, bool> ok, int max = 3)
        {
            var parts = new List<string>();
            int start = -1;
            for (int i = 0; i <= Commits.Count; i++)
            {
                bool good = i < Commits.Count && ok(i);
                if (good && start < 0) start = i;
                if (!good && start >= 0)
                {
                    int end = i - 1;
                    parts.Add(end == Commits.Count - 1 ? $"{Commits[start].Label}〜最新"
                        : start == end ? Commits[start].Label
                        : $"{Commits[start].Label}〜{Commits[end].Label}");
                    start = -1;
                }
            }
            if (parts.Count == 0) return "なし";
            return (parts.Count > max ? "…、" : "") + string.Join("、", parts.Skip(Math.Max(0, parts.Count - max)));
        }
    }

    // =====================================================================
    // 車両ごとの照合
    // =====================================================================

    /// <summary>車両から気動車パックへの参照1つ。</summary>
    internal sealed class DcPackRef
    {
        /// <summary>パックのフォルダ(例: G:\BVE\Scenarios\BveDcTrainPack-master)。</summary>
        public string PackDir;
        /// <summary>パックの中のパス(/ 区切り。例: Plugin/AirBrake/AutomaticBrakeSystem.dll)。</summary>
        public string Rel;
        /// <summary>参照を書いているファイルと行(1始まり)。分からなければ0。</summary>
        public string SourceFile;
        public int SourceLine;
        /// <summary>そのファイルに書かれていた値そのもの。</summary>
        public string RawValue;
    }

    /// <summary>[AutomaticBrakeSystem.dll] に書かれたブレーキの方式。</summary>
    internal sealed class DcBrakeConfig
    {
        public string File;
        /// <summary>"SystemType" か "CombinedFormationType"。</summary>
        public string Kind;
        public string Value;
        /// <summary>そのセクションに書かれている項目。</summary>
        public HashSet<string> Keys;
    }

    /// <summary>
    /// 方式ごとの古いブレーキ DLL([C26.dll] など)の設定。古い DLL は必須の項目を読み出せないので、
    /// 書かれた項目名を各版の DLL が知っているかで、合う版を推定する。
    /// </summary>
    internal sealed class DcOldBrakeConfig
    {
        public string File;
        /// <summary>DLL のファイル名(小文字。例: c26.dll)。</summary>
        public string Dll;
        /// <summary>版ごとの「その版の DLL が知らない項目名」(DLL の無い版は null)。</summary>
        public List<string>[] Unknown;
        /// <summary>知らない項目名がいちばん少ない版での数(= この設定が書かれた版での数とみなす)。</summary>
        public int MinUnknown;

        /// <summary>この数以上、いちばん合う版より知らない項目名が多い版は「合わない」とする(推定)。</summary>
        public const int Tolerance = 3;

        public bool Fits(int commit) => Unknown[commit] == null || Unknown[commit].Count - MinUnknown < Tolerance;
    }

    /// <summary>1つの版での照合結果。</summary>
    internal sealed class DcCheck
    {
        public readonly List<string> Missing = new List<string>();
        public readonly List<string> Lacks = new List<string>();
        /// <summary>照合以前の問題(パックそのものが無いなど)。あればこれだけを表示する。</summary>
        public string Fatal;
        public bool Ok => Fatal == null && Missing.Count == 0 && Lacks.Count == 0;

        public string Describe(int max = 4)
        {
            if (Fatal != null) return Fatal;
            var parts = new List<string>();
            if (Missing.Count > 0)
                parts.Add($"無いファイル {Missing.Count} 個(" + string.Join("、", Missing.Take(max)) + (Missing.Count > max ? " …" : "") + ")");
            if (Lacks.Count > 0) parts.Add("足りない・合わない設定: " + string.Join("、", Lacks));
            return string.Join("。", parts);
        }
    }

    /// <summary>今入っているパック(ディスク上のフォルダ)の版。</summary>
    internal sealed class DcPackInstall
    {
        public string Dir;
        public bool Found;
        /// <summary>中身が同じ版(DLL・ノッチ曲線・PluginSettings で比べる)。</summary>
        public readonly List<int> Matching = new List<int>();
        public int Nearest = -1, NearestDiff;
        /// <summary>入っている AutomaticBrakeSystem.dll と同じ中身の版(無ければ空。データより新しい版の可能性)。</summary>
        public readonly List<int> BrakeDllVersions = new List<int>();
        public bool HasBrakeDll;
        private readonly HashSet<string> onDisk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>入っている Plugin・Plugin64 の DLL(小文字のパス) → git の blob id。</summary>
        public readonly Dictionary<string, string> DllHashes = new Dictionary<string, string>();

        public bool ExistsOnDisk(string rel) => onDisk.Contains(rel.ToLowerInvariant());

        public bool IsLatest(DcPackData d) => Matching.Contains(d.Latest.Index);

        public string Describe(DcPackData d)
        {
            if (!Found) return "見つからない";
            if (Matching.Count == 1) return $"{d.Commits[Matching[0]].Label} と同じ" + (IsLatest(d) ? "(最新版)" : "");
            if (Matching.Count > 1)
                return $"{d.Commits[Matching[0]].Label}〜{d.Commits[Matching[Matching.Count - 1]].Label} と同じ"
                       + (IsLatest(d) ? "(最新版)" : "");
            if (HasBrakeDll && BrakeDllVersions.Count == 0)
                return "どの版とも一致しない(ブレーキの DLL が同梱データに無いので、データより新しい版か、手を加えたパックの可能性)";
            return Nearest >= 0
                ? $"どの版とも一致しない(いちばん近いのは {d.Commits[Nearest].Label}、違うファイル {NearestDiff} 個)"
                : "どの版とも一致しない";
        }

        internal static DcPackInstall Detect(string dir, DcPackData d)
        {
            var ps = new DcPackInstall { Dir = dir, Found = Directory.Exists(dir) };
            if (!ps.Found) return ps;
            var listed = new HashSet<string>();
            var hashes = ps.DllHashes;
            foreach (var f in EnumerateFiles(dir))
            {
                string rel = f.Substring(dir.TrimEnd('\\').Length + 1).Replace('\\', '/').ToLowerInvariant();
                ps.onDisk.Add(rel);
                for (int i = rel.IndexOf('/'); i >= 0; i = rel.IndexOf('/', i + 1)) ps.onDisk.Add(rel.Substring(0, i));
                if (!DcPackData.IsListed(rel)) continue;
                listed.Add(rel);
                if (DcPackData.IsPluginDll(rel))
                {
                    try { hashes[rel] = BlobId(f); } catch (Exception) { }
                }
            }
            // 版ごとの DLL の中身
            var dllAt = new Dictionary<string, string>[d.Commits.Count];
            for (int c = 0; c < d.Commits.Count; c++) dllAt[c] = new Dictionary<string, string>();
            foreach (var kv in d.DllBlobs)
                for (int c = 0; c < d.Commits.Count; c++)
                    if (kv.Value[c]) dllAt[c][kv.Key.path] = kv.Key.oid;

            int best = int.MaxValue;
            for (int c = 0; c < d.Commits.Count; c++)
            {
                var tree = d.ListedAt(c);
                int diff = tree.Count(p => !listed.Contains(p)) + listed.Count(p => !tree.Contains(p));
                foreach (var h in hashes)
                    if (dllAt[c].TryGetValue(h.Key, out var oid) && oid != h.Value) diff++;
                if (diff == 0) ps.Matching.Add(c);
                if (diff <= best) { best = diff; ps.Nearest = c; ps.NearestDiff = diff; }
            }
            const string brakeDll = "plugin/airbrake/automaticbrakesystem.dll";
            if (hashes.TryGetValue(brakeDll, out var brakeOid))
            {
                ps.HasBrakeDll = true;
                foreach (var kv in d.DllBlobs)
                    if (kv.Key.path == brakeDll && kv.Key.oid == brakeOid)
                        for (int c = 0; c < d.Commits.Count; c++) if (kv.Value[c]) ps.BrakeDllVersions.Add(c);
            }
            return ps;
        }

        private static IEnumerable<string> EnumerateFiles(string dir)
        {
            var stack = new Stack<string>();
            stack.Push(dir);
            while (stack.Count > 0)
            {
                string cur = stack.Pop();
                string[] fs, ds;
                try { fs = Directory.GetFiles(cur); ds = Directory.GetDirectories(cur); }
                catch (Exception) { continue; }
                foreach (var f in fs) yield return f;
                foreach (var s in ds) stack.Push(s);
            }
        }

        /// <summary>git の blob id(「blob 長さ\0」+中身 の SHA-1)。</summary>
        private static string BlobId(string path)
        {
            byte[] data = File.ReadAllBytes(path);
            byte[] head = Encoding.ASCII.GetBytes("blob " + data.Length + "\0");
            using (var sha = SHA1.Create())
            {
                sha.TransformBlock(head, 0, head.Length, null, 0);
                sha.TransformFinalBlock(data, 0, data.Length);
                return string.Concat(sha.Hash.Select(b => b.ToString("x2")));
            }
        }
    }

    /// <summary>1つの車両の照合結果。</summary>
    internal sealed class DcPackVehicle
    {
        public RefNode Vehicle;
        public readonly List<DcPackRef> Refs = new List<DcPackRef>();
        public readonly List<DcBrakeConfig> Brakes = new List<DcBrakeConfig>();
        public readonly List<DcOldBrakeConfig> OldBrakes = new List<DcOldBrakeConfig>();
        public readonly List<string> Notes = new List<string>();
        /// <summary>版ごとの結果(古い順)。</summary>
        public DcCheck[] ByCommit;
        /// <summary>今入っているパックでの結果。</summary>
        public DcCheck Installed;
        public readonly List<DcPackInstall> Packs = new List<DcPackInstall>();
        /// <summary>今入っているパックのブレーキの DLL が同梱データに無く、必須の項目を確かめられなかった。</summary>
        public bool InstalledBrakeUnknown;

        public bool LatestOk => ByCommit[ByCommit.Length - 1].Ok;
        public DcCheck LatestCheck => ByCommit[ByCommit.Length - 1];
    }

    /// <summary>参照ツリーから、気動車パックを使う車両を探して照合する。</summary>
    internal static class DcPackAnalysis
    {
        /// <summary>パックのフォルダ名(BveDcTrainPack-master など。名前を変えたもの「BveDcTrainPack-a1667cf」も含む)。</summary>
        internal static bool IsPackFolderName(string name)
            => name.StartsWith("BveDcTrainPack", StringComparison.OrdinalIgnoreCase);

        /// <summary>パスがパックの中なら、パックのフォルダとパックの中のパス(/ 区切り)を返す。</summary>
        internal static bool SplitPackPath(string fullPath, out string packDir, out string rel)
        {
            packDir = rel = null;
            if (string.IsNullOrEmpty(fullPath)) return false;
            string[] segs = fullPath.Split('\\');
            for (int i = 0; i < segs.Length; i++)
            {
                if (!IsPackFolderName(segs[i])) continue;
                packDir = string.Join("\\", segs, 0, i + 1);
                rel = string.Join("/", segs, i + 1, segs.Length - i - 1).Trim('/');
                return true;
            }
            return false;
        }

        public static List<DcPackVehicle> Run(RefNode root)
        {
            var result = new List<DcPackVehicle>();
            var data = DcPackData.Instance;
            if (data == null || root == null) return result;
            var installs = new Dictionary<string, DcPackInstall>(StringComparer.OrdinalIgnoreCase);

            foreach (var v in root.DescendantsAndSelf().Where(n => RefScanner.IsLoadedVehicle(n) && !n.Duplicate).ToList())
            {
                var dv = new DcPackVehicle { Vehicle = v };
                CollectTreeRefs(v, dv);
                foreach (var pp in v.DescendantsAndSelf().Where(n => n.Exists && n.Kind == FileKind.PluginConfig &&
                             Path.GetFileName(n.FullPath).Equals(RefScanner.PluginParametersName, StringComparison.OrdinalIgnoreCase))
                             .Select(n => n.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
                    ReadPluginParameters(pp, dv);
                if (dv.Refs.Count == 0) continue; // パックを使っていない車両

                // 重複を除く
                var uniq = dv.Refs.GroupBy(r => (r.PackDir.ToLowerInvariant(), r.Rel.ToLowerInvariant())).Select(g => g.First()).ToList();
                dv.Refs.Clear();
                dv.Refs.AddRange(uniq);

                foreach (var dir in dv.Refs.Select(r => r.PackDir).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!installs.TryGetValue(dir, out var ins)) installs[dir] = ins = DcPackInstall.Detect(dir, data);
                    dv.Packs.Add(ins);
                }

                dv.ByCommit = new DcCheck[data.Commits.Count];
                for (int c = 0; c < data.Commits.Count; c++)
                {
                    int cc = c;
                    dv.ByCommit[c] = Check(dv, rel => data.Exists(rel, cc), data.BrakeAt(c), ob => ob.Fits(cc));
                }

                // 今入っているパック: ファイルはディスク上の有無、必須の項目は入っているブレーキの DLL と同じ版のもの
                DcPackData.BrakeDll installedBrake = null;
                var withDll = dv.Packs.FirstOrDefault(p => p.HasBrakeDll);
                if (withDll != null)
                {
                    if (withDll.BrakeDllVersions.Count > 0) installedBrake = data.BrakeAt(withDll.BrakeDllVersions[withDll.BrakeDllVersions.Count - 1]);
                    else dv.InstalledBrakeUnknown = true;
                }
                if (dv.Packs.Any(p => p.Found))
                    dv.Installed = Check(dv, rel => dv.Packs.Any(p => p.Found && p.ExistsOnDisk(rel)), installedBrake,
                                         ob => InstalledOldBrakeFits(ob, dv.Packs, data));
                else
                {
                    // パックそのものが置かれていない(ファイルを1つずつ並べても分かりにくいので、まとめて書く)
                    dv.Installed = new DcCheck { Fatal = "パックのフォルダが見つからない(" + string.Join("、", dv.Packs.Select(p => p.Dir)) + ")" };
                }
                result.Add(dv);

                // ツリーの車両にも結果を出す
                if (!dv.Installed.Ok)
                    v.Warnings.Add("気動車車両パック: 今入っているパックでは読み込めない可能性があります(" + dv.Installed.Describe(2) + ")");
                else if (!dv.LatestOk)
                    v.Note = (v.Note == null ? "" : v.Note + "、") + "気動車車両パックの最新版では読み込めない可能性";
            }
            return result;
        }

        /// <summary>
        /// ツリーの中で、車両側のファイルからパックの中を指している参照を集める
        /// (パックの中のファイルどうしの参照は、パックの版が変わればまとめて変わるので見ない)。
        /// </summary>
        private static void CollectTreeRefs(RefNode vehicle, DcPackVehicle dv)
        {
            foreach (var n in vehicle.DescendantsAndSelf().Skip(1))
            {
                if (n.Parent == null || n.Parent.Kind == FileKind.Folder || n.Line <= 0) continue;
                if (!SplitPackPath(n.FullPath, out var packDir, out var rel)) continue;
                if (SplitPackPath(n.Parent.FullPath, out _, out _)) continue;
                dv.Refs.Add(new DcPackRef
                {
                    PackDir = packDir, Rel = rel, SourceFile = n.Parent.FullPath, SourceLine = n.Line, RawValue = n.RawValue,
                });
            }
        }

        /// <summary>
        /// PluginParameters.txt から、パックへの参照(値にパックのフォルダを含むもの)と、
        /// [AutomaticBrakeSystem.dll] のブレーキの方式を読む。
        /// </summary>
        private static void ReadPluginParameters(string file, DcPackVehicle dv)
        {
            var ini = IniFile.Load(file);
            if (ini == null) return;
            string dir = Path.GetDirectoryName(file);
            foreach (var sec in ini.Sections)
                foreach (var kv in sec.Value)
                {
                    if (kv.Value.IndexOf("BveDcTrainPack", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    string full = Resolve(dir, kv.Value);
                    if (full == null || !SplitPackPath(full, out var packDir, out var rel)) continue;
                    ini.KeyLines.TryGetValue(sec.Key + "\n" + kv.Key, out int line);
                    dv.Refs.Add(new DcPackRef { PackDir = packDir, Rel = rel, SourceFile = file, SourceLine = line, RawValue = kv.Value });
                }

            // 方式ごとの古いブレーキ DLL の設定([C26.dll] など)
            var data = DcPackData.Instance;
            foreach (var sec in ini.Sections)
            {
                if (!data.OldBrakeDlls.TryGetValue(sec.Key, out var dllAt) || sec.Value.Count == 0) continue;
                data.OldBrakeWords.TryGetValue(sec.Key, out var words);
                var ob = new DcOldBrakeConfig { File = file, Dll = sec.Key.ToLowerInvariant(), Unknown = new List<string>[data.Commits.Count] };
                int min = int.MaxValue;
                for (int c = 0; c < data.Commits.Count; c++)
                {
                    if (!dllAt[c]) continue;
                    // 一部の版だけが知っている項目名のうち、この版が知らないもの
                    ob.Unknown[c] = sec.Value.Keys.Where(k => words != null && words.TryGetValue(k, out var wa) && !wa[c]).ToList();
                    min = Math.Min(min, ob.Unknown[c].Count);
                }
                ob.MinUnknown = min == int.MaxValue ? 0 : min;
                dv.OldBrakes.Add(ob);
            }

            if (!ini.Sections.TryGetValue("AutomaticBrakeSystem.dll", out var a)) return;
            if (a.TryGetValue("SystemType", out var st))
                dv.Brakes.Add(new DcBrakeConfig { File = file, Kind = "SystemType", Value = st, Keys = new HashSet<string>(a.Keys, StringComparer.OrdinalIgnoreCase) });
            if (!a.TryGetValue("CombinedFormationType", out var cf)) return;
            dv.Brakes.Add(new DcBrakeConfig { File = file, Kind = "CombinedFormationType", Value = cf, Keys = new HashSet<string>(a.Keys, StringComparer.OrdinalIgnoreCase) });

            // 編成の書き方: [AutomaticBrakeSystem.dll.Car.N] の PluginParametersFileName が、各車の設定ファイル
            a.TryGetValue("CombinedFormationPluginParametersRootPath", out var rootPath);
            string rootFull = Resolve(dir, rootPath ?? "") ?? dir;
            foreach (var sec in ini.Sections)
            {
                if (!sec.Key.StartsWith("AutomaticBrakeSystem.dll.Car.", StringComparison.OrdinalIgnoreCase)) continue;
                if (!sec.Value.TryGetValue("PluginParametersFileName", out var fn)) continue;
                string carFile = Resolve(rootFull, fn);
                if (carFile == null) continue;
                ini.KeyLines.TryGetValue(sec.Key + "\nPluginParametersFileName", out int line);
                if (SplitPackPath(carFile, out var packDir, out var rel))
                {
                    // パック同梱の設定(PluginSettings\Dc54.txt など)。版ごとの有無は参照として照合する
                    dv.Refs.Add(new DcPackRef { PackDir = packDir, Rel = rel, SourceFile = file, SourceLine = line, RawValue = fn });
                    continue;
                }
                var car = IniFile.Load(carFile);
                if (car == null) { dv.Notes.Add($"[{sec.Key}] の {fn} が見つからない({carFile})"); continue; }
                if (car.Sections.TryGetValue("AutomaticBrakeSystem.dll", out var ca) && ca.TryGetValue("SystemType", out var cst))
                    dv.Brakes.Add(new DcBrakeConfig { File = carFile, Kind = "SystemType", Value = cst, Keys = new HashSet<string>(ca.Keys, StringComparer.OrdinalIgnoreCase) });
            }
        }

        private static string Resolve(string baseDir, string value)
        {
            try
            {
                string v = value.Trim().Trim('"').Replace('/', '\\').Replace('¥', '\\');
                if (v.Length == 0 || v.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
                return Path.GetFullPath(Path.IsPathRooted(v) ? v : Path.Combine(baseDir, v)).TrimEnd('\\');
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 今入っているパックの古いブレーキ DLL に、設定の項目名が合うか。DLL の中身が同梱データのどの版とも
        /// 一致しなければ確かめられないので「合う」とする(DLL が無いことは、ファイルの有無の照合で分かる)。
        /// </summary>
        private static bool InstalledOldBrakeFits(DcOldBrakeConfig ob, List<DcPackInstall> packs, DcPackData data)
        {
            foreach (var p in packs)
                foreach (var h in p.DllHashes)
                {
                    if (!h.Key.StartsWith("plugin/airbrake/") || !h.Key.EndsWith("/" + ob.Dll)) continue;
                    var at = data.DllBlobs.Where(kv => kv.Key.path == h.Key && kv.Key.oid == h.Value).Select(kv => kv.Value).FirstOrDefault();
                    if (at == null) continue;
                    int last = Array.LastIndexOf(at, true);
                    if (last >= 0) return ob.Fits(last);
                }
            return true;
        }

        private static DcCheck Check(DcPackVehicle v, Func<string, bool> exists, DcPackData.BrakeDll brake, Func<DcOldBrakeConfig, bool> oldFits)
        {
            var r = new DcCheck();
            foreach (var rel in v.Refs.Select(x => x.Rel).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                if (rel.Length > 0 && !exists(rel)) r.Missing.Add(rel);
            foreach (var ob in v.OldBrakes)
                if (!oldFits(ob))
                    r.Lacks.Add($"{Path.GetFileName(ob.File)} の [{ob.Dll}] の項目名がこの版の DLL と合わない(推定)");
            if (brake != null)
            {
                foreach (var b in v.Brakes)
                {
                    bool known = b.Kind == "SystemType" ? brake.Systems.Contains(b.Value) : brake.Formations.Contains(b.Value);
                    if (!known) { r.Lacks.Add($"{b.Kind} = {b.Value} をこの版は知らない"); continue; }
                    if (b.Kind != "SystemType" || !brake.Required.TryGetValue(b.Value, out var req)) continue;
                    foreach (var k in req)
                        if (!b.Keys.Contains(k) && !r.Lacks.Contains(k)) r.Lacks.Add(k);
                }
            }
            return r;
        }
    }

    // =====================================================================
    // 最新版への応急修復
    // =====================================================================

    /// <summary>ファイルへの書き換え1つ。</summary>
    internal sealed class DcRepairEdit
    {
        public string File;
        /// <summary>対象の行(1始まり)。Insert のときはこの行の後ろに足す。</summary>
        public int Line;
        /// <summary>行の中で置き換える文字列(null なら行を足す)。</summary>
        public string Find, Replace;
        /// <summary>足す行。</summary>
        public List<string> Insert;
        /// <summary>画面に出す説明。</summary>
        public string Description;
    }

    /// <summary>修復の計画: 自動で直せるものと、手で直す必要があるもの。</summary>
    internal sealed class DcRepairPlan
    {
        public readonly List<DcRepairEdit> Edits = new List<DcRepairEdit>();
        public readonly List<string> Manual = new List<string>();
        public readonly List<string> Cautions = new List<string>();
        public bool HasWork => Edits.Count > 0;

        /// <summary>修復について必ず表示する注意(画面・コマンドライン出力の両方で使う)。</summary>
        public const string Notice =
            "この機能は車両データのファイルを書き換えます。ほかの方が作った車両を書き換えることは、改造にあたります。\r\n" +
            "・修復した車両データを、配布・再配布しないでください。\r\n" +
            "・修復した車両を使った画像・動画などを SNS などに公開するときは、元の作者の規約を確認し、取り扱いに注意してください。\r\n" +
            "・修復は動くようにするための応急的なものです。元の作者が意図したとおりに動くとは限りません。\r\n" +
            "・書き換える前のファイルは、同じフォルダに「元の名前.bak_日時」として残します。";

        public static DcRepairPlan Build(List<DcPackVehicle> vehicles)
        {
            var plan = new DcRepairPlan();
            var data = DcPackData.Instance;
            if (data == null) return plan;
            var doneKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var doneRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var v in vehicles.Where(x => !x.LatestOk))
            {
                string name = Path.GetFileName(v.Vehicle.FullPath);
                var latest = v.LatestCheck;

                // 1. 無くなったファイル: 名前が変わっただけなら書き換える。それ以外は案内だけ
                foreach (var rel in latest.Missing)
                {
                    var rename = data.Renames.FirstOrDefault(x => rel.StartsWith(x.from, StringComparison.OrdinalIgnoreCase));
                    string newRel = rename.from != null ? rename.to.TrimEnd('/') + "/" + rel.Substring(rename.from.Length) : null;
                    if (newRel != null && data.Exists(newRel.TrimEnd('/'), data.Latest.Index))
                    {
                        string oldName = rename.from.TrimEnd('/').Split('/').Last();
                        string newName = rename.to.TrimEnd('/').Split('/').Last();
                        foreach (var r in v.Refs.Where(x => x.Rel.Equals(rel, StringComparison.OrdinalIgnoreCase) && x.SourceLine > 0))
                        {
                            if (!doneRefs.Add(r.SourceFile + "\n" + r.SourceLine)) continue;
                            plan.Edits.Add(new DcRepairEdit
                            {
                                File = r.SourceFile, Line = r.SourceLine, Find = oldName, Replace = newName,
                                Description = $"{oldName} → {newName}({rename.note})",
                            });
                        }
                        continue;
                    }
                    var move = data.Moves.FirstOrDefault(x => rel.StartsWith(x.from, StringComparison.OrdinalIgnoreCase));
                    plan.Manual.Add($"{name}: {rel} は最新版にありません" + (move.from != null ? "。" + move.note : "。手で書き換える必要があります"));
                }

                // 2. 足りない設定: PistonArea・ShoeFriction は車両の性能ファイルの [Brake] と同じ値を足す
                var brakeParams = v.Vehicle.Children.FirstOrDefault(c => c.Kind == FileKind.Parameters && c.Exists);
                var pIni = brakeParams != null ? IniFile.Load(brakeParams.FullPath) : null;
                var latestBrake = data.BrakeAt(data.Latest.Index);
                foreach (var b in v.Brakes.Where(x => x.Kind == "SystemType"))
                {
                    if (!latestBrake.Systems.Contains(b.Value))
                    {
                        var hint = b.Value.Equals("C3", StringComparison.OrdinalIgnoreCase)
                            ? "SystemType = C3 は 2024-09-30 に廃止。CombinedFormationType = jr_dc80 に書き換える必要があります"
                            : $"SystemType = {b.Value} を最新版は知りません";
                        plan.Manual.Add($"{name}: {Path.GetFileName(b.File)} の {hint}");
                        continue;
                    }
                    if (!latestBrake.Required.TryGetValue(b.Value, out var req)) continue;
                    var lacks = req.Where(k => !b.Keys.Contains(k)).ToList();
                    if (lacks.Count == 0) continue;
                    var ini = IniFile.Load(b.File);
                    int insertAfter = ini == null ? 0 : ini.KeyLines.Where(kv => kv.Key.StartsWith("AutomaticBrakeSystem.dll\n", StringComparison.OrdinalIgnoreCase))
                                                               .Select(kv => kv.Value).DefaultIfEmpty(0).Max();
                    var lines = new List<string>();
                    foreach (var k in lacks)
                    {
                        string val = (k == "PistonArea" || k == "ShoeFriction") ? pIni?.Value("Brake", k) : null;
                        if (val == null)
                        {
                            plan.Manual.Add($"{name}: {Path.GetFileName(b.File)} の [AutomaticBrakeSystem.dll] に {k} が必要です"
                                + (k == "PistonArea" || k == "ShoeFriction" ? "(車両の性能ファイルの [Brake] にも無いため、値が決まりません)" : "(値は車両に合わせて決める必要があります)"));
                            continue;
                        }
                        if (doneKeys.Add(b.File + "\n" + k)) lines.Add($"{k} = {val}");
                    }
                    if (lines.Count == 0 || insertAfter == 0) continue;
                    lines.Insert(0, $"; 気動車車両パック最新版に合わせて BveRefViewer の応急修復で追加({DateTime.Now:yyyy-MM-dd})。値は性能ファイル {Path.GetFileName(brakeParams.FullPath)} の [Brake] と同じ");
                    plan.Edits.Add(new DcRepairEdit
                    {
                        File = b.File, Line = insertAfter, Insert = lines,
                        Description = $"[AutomaticBrakeSystem.dll] に {string.Join("・", lacks.Where(k => lines.Any(l => l.StartsWith(k + " "))))} を追加(性能ファイルの [Brake] と同じ値)",
                    });
                }
                foreach (var b in v.Brakes.Where(x => x.Kind == "CombinedFormationType" && !latestBrake.Formations.Contains(x.Value)))
                    plan.Manual.Add($"{name}: CombinedFormationType = {b.Value} を最新版は知りません");
                foreach (var l in latest.Lacks.Where(x => x.EndsWith("をこの版は知らない")))
                    if (!plan.Manual.Any(m => m.Contains(l.Replace(" をこの版は知らない", "")))) plan.Manual.Add($"{name}: {l.Replace("この版", "最新版")}");
            }

            // 今入っているパックが最新版でなければ、修復後は最新版のパックが必要になる
            foreach (var p in vehicles.SelectMany(v => v.Packs).Distinct())
                if (p.Found && !p.IsLatest(data))
                    plan.Cautions.Add($"今入っているパック {p.Dir} は最新版ではありません({p.Describe(data)})。修復後は、最新版 {data.Latest.Label} のパックに入れ替える必要があります。");
            plan.Manual.Sort(StringComparer.Ordinal);
            return plan;
        }

        /// <summary>計画の説明(書き換える前と後の行を含む)。画面とコマンドラインの出力で使う。</summary>
        public string Describe()
        {
            var sb = new StringBuilder();
            var data = DcPackData.Instance;
            sb.AppendLine($"■ 自動で直す項目({Edits.Count} 件)  目標: 最新版 {data?.Latest.Label}");
            if (Edits.Count == 0) sb.AppendLine("  ありません");
            foreach (var g in Edits.GroupBy(e => e.File, StringComparer.OrdinalIgnoreCase))
            {
                sb.AppendLine("  " + g.Key);
                string[] lines = null;
                try { lines = BveText.Read(g.Key, int.MaxValue).Lines; } catch (Exception) { }
                foreach (var e in g.OrderBy(x => x.Line))
                {
                    sb.AppendLine($"    {e.Line} 行目: {e.Description}");
                    string cur = lines != null && e.Line - 1 < lines.Length ? lines[e.Line - 1] : null;
                    if (e.Insert != null)
                    {
                        if (cur != null) sb.AppendLine("        " + cur.Trim() + "   ← この行の後ろに足す");
                        foreach (var l in e.Insert) sb.AppendLine("      + " + l);
                    }
                    else if (cur != null)
                    {
                        int pos = cur.IndexOf(e.Find, StringComparison.OrdinalIgnoreCase);
                        sb.AppendLine("      - " + cur.Trim());
                        if (pos >= 0) sb.AppendLine("      + " + (cur.Substring(0, pos) + e.Replace + cur.Substring(pos + e.Find.Length)).Trim());
                    }
                }
            }
            sb.AppendLine();
            sb.AppendLine($"■ 手で直す必要がある項目({Manual.Count} 件)");
            if (Manual.Count == 0) sb.AppendLine("  ありません");
            foreach (var m in Manual) sb.AppendLine("  ・" + m);
            if (Cautions.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("■ 注意");
                foreach (var c in Cautions) sb.AppendLine("  ・" + c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// 計画どおりに書き換える。書き換える前のファイルは「元の名前.bak_日時」として残す。
        /// 文字コード・BOM・改行の形は元のファイルに合わせる。戻り値は結果の説明。
        /// </summary>
        public List<string> Apply()
        {
            var log = new List<string>();
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            foreach (var g in Edits.GroupBy(e => e.File, StringComparer.OrdinalIgnoreCase))
            {
                string file = g.Key;
                try
                {
                    var text = BveText.Read(file, int.MaxValue);
                    var lines = text.Lines.ToList();
                    // 行番号がずれないよう、後ろの行から直す
                    foreach (var e in g.OrderByDescending(x => x.Line))
                    {
                        int idx = e.Line - 1;
                        if (idx < 0 || idx >= lines.Count) { log.Add($"✗ {file} {e.Line} 行目: 行がありません"); continue; }
                        if (e.Insert != null)
                        {
                            lines.InsertRange(idx + 1, e.Insert);
                        }
                        else
                        {
                            int pos = lines[idx].IndexOf(e.Find, StringComparison.OrdinalIgnoreCase);
                            if (pos < 0) { log.Add($"✗ {file} {e.Line} 行目: 「{e.Find}」が見つかりません"); continue; }
                            lines[idx] = lines[idx].Substring(0, pos) + e.Replace + lines[idx].Substring(pos + e.Find.Length);
                        }
                        log.Add($"✓ {file} {e.Line} 行目: {e.Description}");
                    }
                    string backup = file + ".bak_" + stamp;
                    File.Copy(file, backup, false);
                    var enc = text.Encoding ?? new UTF8Encoding(false);
                    string body = string.Join(text.CrLf ? "\r\n" : "\n", lines);
                    using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write))
                    {
                        if (text.HasBom) { var pre = enc.GetPreamble(); fs.Write(pre, 0, pre.Length); }
                        var bytes = enc.GetBytes(body);
                        fs.Write(bytes, 0, bytes.Length);
                    }
                    log.Add($"  元のファイル: {backup}");
                }
                catch (Exception ex)
                {
                    log.Add($"✗ {file}: 書き換えられませんでした({ex.Message})");
                }
            }
            return log;
        }
    }
}
