using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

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
            /// <summary>弁の設定(BrksSettings…)のどれかで必須の項目。どの方式がどの弁を使うかは分からない。</summary>
            public readonly HashSet<string> ValveRequired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            /// <summary>SystemType → 音の設定(Sound.txt の [AutomaticBrake])で必須の項目。音のクラスが無い版は空。</summary>
            public readonly Dictionary<string, string[]> SoundRequired = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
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
        /// <summary>埋め込みのデータを読めなかった理由(読めたらnull)。概要に出して、判定が黙って消えないようにする。</summary>
        public static string LoadError { get; private set; }

        private static DcPackData Load()
        {
            try
            {
                using (var s = typeof(DcPackData).Assembly.GetManifestResourceStream("DcTrainPack.dat"))
                {
                    if (s == null) { LoadError = "DcTrainPack.dat が exe に入っていません"; return null; }
                    using (var r = new StreamReader(s, Encoding.UTF8))
                    {
                        var d = Parse(r.ReadToEnd());
                        if (d.Commits.Count == 0) { LoadError = "DcTrainPack.dat に版のデータがありません"; return null; }
                        return d;
                    }
                }
            }
            catch (Exception ex)
            {
                LoadError = "DcTrainPack.dat を読めません(" + ex.Message + ")";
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
                    case 'Z':
                    case 'N':
                        if (cur == null || p[1] != curRange)
                        {
                            cur = new BrakeDll { At = ParseRanges(p[1], n) };
                            curRange = p[1];
                            d.Brakes.Add(cur);
                        }
                        if (l[0] == 'S') foreach (var x in Split(p[2])) cur.Systems.Add(x);
                        else if (l[0] == 'B') foreach (var x in Split(p.Length > 2 ? p[2] : "")) cur.Formations.Add(x);
                        else if (l[0] == 'Q') cur.Required[p[2]] = Split(p[3]);
                        else if (l[0] == 'N') cur.SoundRequired[p[2]] = Split(p[3]);
                        else foreach (var x in Split(p[3])) cur.ValveRequired.Add(x);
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

        /// <summary>
        /// 版を決める本体のパス(プラグイン DLL と PluginSettings)。
        /// ノッチ曲線は車両ごとに要・不要が分かれ、使わない分を消すことも多いので、版の判定には使わない。
        /// </summary>
        internal static bool IsCoreListed(string rel)
            => rel.StartsWith("pluginsettings/") || IsPluginDll(rel);

        /// <summary>その方式でその項目が必須になった最初の版の表示(どの版でも必須でなければnull)。</summary>
        public string RequiredSince(string system, string key)
        {
            for (int c = 0; c < Commits.Count; c++)
            {
                var b = BrakeAt(c);
                if (b != null && b.Required.TryGetValue(system, out var req) && req.Contains(key, StringComparer.OrdinalIgnoreCase))
                    return Commits[c].Label;
            }
            return null;
        }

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
        /// <summary>ブレーキの音の設定(SoundFilesRootPath が無ければnull)。</summary>
        public DcSoundFile Sound;
    }

    /// <summary>
    /// ブレーキの音の設定ファイル: SoundFilesRootPath のフォルダの OtherNoiseSoundTxtFileName(既定 Sound.txt)の、
    /// OtherNoiseSoundTxtSectionName(既定 AutomaticBrake)のセクション。最新版は必須の音の項目が無いと読み込みで止まる。
    /// </summary>
    internal sealed class DcSoundFile
    {
        public string Path;
        public string Section;
        public bool Exists;
        /// <summary>セクションに書かれている項目(ファイルが無ければ空)。</summary>
        public HashSet<string> Keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>セクションの見出しの行と最後の項目の行(1始まり。セクションが無ければ0)、ファイルの行数。</summary>
        public int HeaderLine, LastKeyLine, LineCount;

        /// <summary>[AutomaticBrakeSystem.dll] の項目から読む(SoundFilesRootPath が無ければnull)。</summary>
        internal static DcSoundFile Read(string configFile, IDictionary<string, string> sec)
        {
            if (!sec.TryGetValue("SoundFilesRootPath", out var root) || string.IsNullOrWhiteSpace(Strip(root))) return null;
            sec.TryGetValue("OtherNoiseSoundTxtFileName", out var fn);
            sec.TryGetValue("OtherNoiseSoundTxtSectionName", out var sn);
            fn = Strip(fn) ?? "Sound.txt";
            var s = new DcSoundFile { Section = Strip(sn) ?? "AutomaticBrake" };
            try
            {
                string dir = System.IO.Path.GetDirectoryName(configFile);
                s.Path = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, Strip(root).Replace('/', '\\'), fn));
            }
            catch (Exception) { return null; }
            var ini = IniFile.Load(s.Path);
            if (ini == null) return s;
            s.Exists = true;
            s.LineCount = ini.Text.Lines.Length;
            if (ini.Sections.TryGetValue(s.Section, out var keys)) s.Keys.UnionWith(keys.Keys);
            ini.SectionLines.TryGetValue(s.Section, out s.HeaderLine);
            s.LastKeyLine = ini.KeyLines.Where(kv => kv.Key.StartsWith(s.Section + "\n", StringComparison.OrdinalIgnoreCase))
                                       .Select(kv => kv.Value).DefaultIfEmpty(s.HeaderLine).Max();
            return s;
        }

        private static string Strip(string v)
        {
            if (v == null) return null;
            int c = v.IndexOfAny(new[] { ';', '#' });
            if (c >= 0) v = v.Substring(0, c);
            v = v.Trim().Trim('"');
            return v.Length == 0 ? null : v;
        }

        /// <summary>その方式で足りない音の項目。</summary>
        public List<string> Lacking(IEnumerable<string> required) => required.Where(k => !Keys.Contains(k)).ToList();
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
        /// <summary>ファイルに書かれているセクション名(例: C26.dll)。</summary>
        public string Section;
        /// <summary>書かれている項目と値。</summary>
        public Dictionary<string, string> Values;
        /// <summary>見出しの行と、セクションの最後の項目の行(1始まり)。</summary>
        public int HeaderLine, LastKeyLine;
        /// <summary>項目 → 書かれている行(1始まり。同じ項目が複数あれば最後のもの)。</summary>
        public Dictionary<string, int> KeyLines;
        /// <summary>同じファイルに [AutomaticBrakeSystem.dll] が既にあるか(あれば移行しない)。</summary>
        public bool HasNewSection;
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
        /// <summary>版の判定に使う本体(プラグイン DLL・PluginSettings)のファイルが1つでもあったか。</summary>
        public bool HasCore;
        /// <summary>版が決まった(または最も近い)版との、ノッチ曲線だけの差の数。版の判定には使わない。</summary>
        public int NotchDiff;
        /// <summary>そのうち、版に無いのにディスクにあるノッチ曲線の数(0 なら「消しただけ」)。</summary>
        public int NotchExtra;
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
            if (!HasCore) return "版を判定できません(プラグイン・PluginSettings のファイルがありません)";
            string notch = NotchDiff == 0 ? ""
                : NotchExtra == 0 ? $"。ノッチ曲線が {NotchDiff} 件少ない(使わない分を消したものとみなします)"
                : $"。ノッチ曲線に差 {NotchDiff} 件(版の判定には使っていません)";
            // 例: 「最新版 b4be0d4(2025-01-30) or a82a7b2(2025-07-07)」(中身が同じ版の最初と最後)
            if (Matching.Count > 0)
                return (IsLatest(d) ? "最新版 " : "") + d.Commits[Matching[0]].Label
                       + (Matching.Count > 1 ? " or " + d.Commits[Matching[Matching.Count - 1]].Label : "") + notch;
            if (HasBrakeDll && BrakeDllVersions.Count == 0)
                return "どの版とも一致しない(ブレーキの DLL が同梱データに無いので、データより新しい版か、手を加えたパックの可能性)" + notch;
            return Nearest >= 0
                ? $"どの版とも一致しない(いちばん近いのは {d.Commits[Nearest].Label}、本体の違うファイル {NearestDiff} 個)" + notch
                : "どの版とも一致しない" + notch;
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

            // 版は本体(プラグイン DLL と PluginSettings)で決める。ノッチ曲線は使わない車両の分を消すことが多く、
            // 含めると「どの版とも一致しない」になりやすいので、差の数だけを数えて別に伝える
            var core = new HashSet<string>(listed.Where(DcPackData.IsCoreListed));
            ps.HasCore = core.Count > 0;
            var notchOnDisk = new HashSet<string>(listed.Where(p => p.StartsWith("notch/")));
            var notchDiffs = new int[d.Commits.Count];
            var notchExtra = new int[d.Commits.Count]; // その版に無いのにディスクにある数(消しただけなら 0)
            int best = int.MaxValue;
            for (int c = 0; c < d.Commits.Count; c++)
            {
                var tree = d.ListedAt(c);
                var coreTree = new HashSet<string>(tree.Where(DcPackData.IsCoreListed));
                int diff = coreTree.Count(p => !core.Contains(p)) + core.Count(p => !coreTree.Contains(p));
                foreach (var h in hashes)
                    if (dllAt[c].TryGetValue(h.Key, out var oid) && oid != h.Value) diff++;
                var notchTree = new HashSet<string>(tree.Where(p => p.StartsWith("notch/")));
                notchExtra[c] = notchOnDisk.Count(p => !notchTree.Contains(p));
                notchDiffs[c] = notchTree.Count(p => !notchOnDisk.Contains(p)) + notchExtra[c];
                if (diff == 0) ps.Matching.Add(c);
                if (diff <= best) { best = diff; ps.Nearest = c; ps.NearestDiff = diff; }
            }
            // 本体が同じ版を、ノッチ曲線で絞る(ノッチだけでは「一致しない」にはしない):
            //   ノッチまで同じ版があればそれに。無ければ、ディスクのノッチがすべてその版にある版(使わない分を消しただけ)に。
            //   どちらも無ければ本体が同じ版のまま。ノッチの差は、残った版のうちいちばん近いものとの差を伝える
            if (ps.Matching.Count > 0)
            {
                if (ps.Matching.Any(c => notchDiffs[c] == 0)) ps.Matching.RemoveAll(c => notchDiffs[c] != 0);
                else if (ps.Matching.Any(c => notchExtra[c] == 0)) ps.Matching.RemoveAll(c => notchExtra[c] != 0);
                int closest = ps.Matching.OrderBy(c => notchDiffs[c]).ThenByDescending(c => c).First();
                ps.NotchDiff = notchDiffs[closest];
                ps.NotchExtra = notchExtra[closest];
            }
            else if (ps.Nearest >= 0) { ps.NotchDiff = notchDiffs[ps.Nearest]; ps.NotchExtra = notchExtra[ps.Nearest]; }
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

                // AutomaticBrakeSystem.dll なのに、運転台の圧力計が古いブレーキ DLL の ats101〜104 を読んでいる
                if (dv.Brakes.Any(b => b.Kind == "SystemType") && dv.OldBrakes.Count == 0)
                {
                    var pe = DcRepairPlan.PanelEdits(dv);
                    if (pe.Count > 0)
                        dv.Notes.Add($"運転台の圧力計が {string.Join("・", pe.Select(e => Regex.Match(e.Description, @"ats10\d").Value).Distinct())} を読んでいます。" +
                                     "AutomaticBrakeSystem.dll はここに圧力を書かないので、針が正しく動きません(mr・er・bp・bc に書き換える。ats101=er、102=mr、103=bp、104=bc)");
                }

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
                ini.SectionLines.TryGetValue(sec.Key, out int headerLine);
                var ob = new DcOldBrakeConfig
                {
                    File = file, Dll = sec.Key.ToLowerInvariant(), Section = sec.Key, Values = sec.Value,
                    HeaderLine = headerLine,
                    LastKeyLine = ini.KeyLines.Where(kv => kv.Key.StartsWith(sec.Key + "\n", StringComparison.OrdinalIgnoreCase))
                                             .Select(kv => kv.Value).DefaultIfEmpty(headerLine).Max(),
                    HasNewSection = ini.Sections.ContainsKey("AutomaticBrakeSystem.dll"),
                    KeyLines = ini.KeyLines.Where(kv => kv.Key.StartsWith(sec.Key + "\n", StringComparison.OrdinalIgnoreCase))
                                          .ToDictionary(kv => kv.Key.Substring(sec.Key.Length + 1), kv => kv.Value, StringComparer.OrdinalIgnoreCase),
                    Unknown = new List<string>[data.Commits.Count],
                };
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
                dv.Brakes.Add(new DcBrakeConfig { File = file, Kind = "SystemType", Value = st, Keys = new HashSet<string>(a.Keys, StringComparer.OrdinalIgnoreCase), Sound = DcSoundFile.Read(file, a) });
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
                    dv.Brakes.Add(new DcBrakeConfig { File = carFile, Kind = "SystemType", Value = cst, Keys = new HashSet<string>(ca.Keys, StringComparer.OrdinalIgnoreCase), Sound = DcSoundFile.Read(carFile, ca) });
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
                // 音の設定(Sound.txt の [AutomaticBrake])の必須の項目
                foreach (var b in v.Brakes.Where(x => x.Kind == "SystemType" && x.Sound != null))
                {
                    if (!brake.SoundRequired.TryGetValue(b.Value, out var sreq)) continue;
                    string label = $"{Path.GetFileName(Path.GetDirectoryName(b.Sound.Path))}\\{Path.GetFileName(b.Sound.Path)} の [{b.Sound.Section}]";
                    string lack = !b.Sound.Exists ? $"{label}(ファイルが無い)"
                                : b.Sound.Lacking(sreq) is var ls && ls.Count > 0 ? $"{label} の {string.Join("・", ls)}" : null;
                    if (lack != null && !r.Lacks.Contains(lack)) r.Lacks.Add(lack);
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
        /// <summary>対象の行(1始まり)。Insert はこの行の後ろに足す。</summary>
        public int Line;
        /// <summary>行の中で置き換える文字列(null なら置き換えない)。正規表現として扱う。</summary>
        public string Find, Replace;
        /// <summary>この行の後ろに足す行(null なら足さない)。</summary>
        public List<string> Insert;
        /// <summary>画面に出す説明。</summary>
        public string Description;

        /// <summary>置き換えた後の行(置き換えられなければnull)。</summary>
        public string ReplaceIn(string line)
        {
            var re = new Regex(Find, RegexOptions.IgnoreCase);
            return re.IsMatch(line) ? re.Replace(line, Replace.Replace("$", "$$"), 1) : null;
        }
    }

    /// <summary>
    /// 方式ごとの古いブレーキ DLL([C26.dll] など)の設定を、[AutomaticBrakeSystem.dll] の SystemType に移す計画。
    /// 移す先の方式は、古い設定の音のフォルダ名などから推定し、画面で選び直せる。
    /// </summary>
    internal sealed class DcConversion
    {
        public DcPackVehicle Vehicle;
        public DcOldBrakeConfig Old;
        /// <summary>推定した移す先の方式(例: DE)と、その根拠。</summary>
        public string Inferred, Evidence;
        /// <summary>選ばれている移す先の方式。</summary>
        public string Target;
        /// <summary>選べる方式(最新版が知っているもの)。</summary>
        public List<string> Choices = new List<string>();
        /// <summary>車両の性能ファイル(PistonArea・ShoeFriction の値を取る)。</summary>
        public IniFile Params;
        /// <summary>
        /// 利用者が選んだ「参考にする設定」(新しい形の [AutomaticBrakeSystem.dll] を書いたファイル。例: 同じ車両の新しい版)。
        /// null ならパック同梱の同じ方式の設定から、足りない必須の項目だけを借りる。
        /// </summary>
        public IniFile Reference;

        /// <summary>参考の設定から移さない項目(音・ファイルの場所はその車両のフォルダの構成によるため。方式は別に書く)。</summary>
        internal static bool IsNotTransplanted(string key)
            => key.Equals("SystemType", StringComparison.OrdinalIgnoreCase)
               || key.StartsWith("CombinedFormation", StringComparison.OrdinalIgnoreCase)
               || key.Equals("SoundFilesRootPath", StringComparison.OrdinalIgnoreCase)
               || key.Equals("PluginParametersFileName", StringComparison.OrdinalIgnoreCase)
               || key.EndsWith("TxtFileName", StringComparison.OrdinalIgnoreCase)
               || key.EndsWith("TxtSectionName", StringComparison.OrdinalIgnoreCase);

        public string Title => $"{Path.GetFileName(Vehicle.Vehicle.FullPath)} の [{Old.Section}]({Path.GetFileName(Old.File)})";
    }

    /// <summary>修復の計画: 自動で直せるものと、手で直す必要があるもの。</summary>
    internal sealed class DcRepairPlan
    {
        public readonly List<DcRepairEdit> Edits = new List<DcRepairEdit>();
        public readonly List<string> Manual = new List<string>();
        public readonly List<string> Cautions = new List<string>();
        public readonly List<DcConversion> Conversions = new List<DcConversion>();
        public bool HasWork => Edits.Count > 0;

        // 移行以外の書き換え・案内(移す先の方式を選び直したときは、移行の分だけ作り直す)
        private readonly List<DcRepairEdit> baseEdits = new List<DcRepairEdit>();
        private readonly List<string> baseManual = new List<string>();

        /// <summary>修復について必ず表示する注意(画面・コマンドライン出力の両方で使う)。</summary>
        public const string Notice =
            "車両データのファイルを書き換えます(改造にあたります)。\r\n" +
            "・修復した車両データを配布・再配布しないでください。\r\n" +
            "・修復した車両の画像・動画を SNS などに公開するときは、元の作者の規約を確認してください。\r\n" +
            "・応急的な修復なので、作者の意図どおりに動くとは限りません。\r\n" +
            "・元のファイルは「元の名前.bak_日時」として残します。";

        /// <summary>古いブレーキ DLL → 移す先の方式(この DLL が担っていた方式)。C3・C36・C55・C16 は編成の書き方に変わったので移さない。</summary>
        private static readonly Dictionary<string, string> OldDllSystem = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["c26.dll"] = "C26", ["cle.dll"] = "C26", ["da.dll"] = "DA", ["dae.dll"] = "DAE", ["de.dll"] = "DE", ["c2j.dll"] = "C2J",
        };

        /// <summary>パックの中の古いブレーキ DLL のパス(Plugin/AirBrake/CLE/C26.dll など)なら、その DLL 名(小文字)。</summary>
        private static string OldBrakeDllOf(string rel)
        {
            var m = Regex.Match(rel, @"^plugin(64)?/airbrake/[^/]+/(?<dll>[^/]+\.dll)$", RegexOptions.IgnoreCase);
            return m.Success && !m.Groups["dll"].Value.Equals("automaticbrakesystem.dll", StringComparison.OrdinalIgnoreCase)
                ? m.Groups["dll"].Value.ToLowerInvariant() : null;
        }

        public static DcRepairPlan Build(List<DcPackVehicle> vehicles)
        {
            var plan = new DcRepairPlan();
            var data = DcPackData.Instance;
            if (data == null) return plan;
            var doneKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var doneRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var doneConv = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var latestBrake = data.BrakeAt(data.Latest.Index);

            foreach (var v in vehicles.Where(x => !x.LatestOk))
            {
                string name = Path.GetFileName(v.Vehicle.FullPath);
                var latest = v.LatestCheck;
                var brakeParams = v.Vehicle.Children.FirstOrDefault(c => c.Kind == FileKind.Parameters && c.Exists);
                var pIni = brakeParams != null ? IniFile.Load(brakeParams.FullPath) : null;

                // 0. 方式ごとの古いブレーキ DLL の設定は、[AutomaticBrakeSystem.dll] に移す
                var converting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var ob in v.OldBrakes)
                {
                    if (data.OldBrakeDlls.TryGetValue(ob.Dll, out var at) && at[data.Latest.Index]) continue; // 最新版にもある
                    if (!OldDllSystem.TryGetValue(ob.Dll, out var system)) continue; // 編成の書き方に変わったもの(案内だけ)
                    if (ob.HasNewSection)
                    {
                        plan.baseManual.Add($"{name}: {Path.GetFileName(ob.File)} には [{ob.Section}] と [AutomaticBrakeSystem.dll] の両方があるため、自動では移しません");
                        continue;
                    }
                    converting.Add(ob.Dll);
                    if (!doneConv.Add(ob.File + "\n" + ob.Section)) continue;
                    var conv = new DcConversion { Vehicle = v, Old = ob, Params = pIni };
                    (conv.Inferred, conv.Evidence) = InferSystem(ob, system);
                    conv.Target = conv.Inferred;
                    conv.Choices.AddRange(latestBrake.Systems.Select(s => s.ToUpperInvariant()).OrderBy(s => s));
                    plan.Conversions.Add(conv);
                }

                // 1. 無くなったファイル: 名前が変わっただけなら書き換える。移す古いブレーキ DLL は移行で書き換える。それ以外は案内だけ
                foreach (var rel in latest.Missing)
                {
                    var oldDll = OldBrakeDllOf(rel);
                    if (oldDll != null && converting.Contains(oldDll)) continue;
                    var rename = data.Renames.FirstOrDefault(x => rel.StartsWith(x.from, StringComparison.OrdinalIgnoreCase));
                    string newRel = rename.from != null ? rename.to.TrimEnd('/') + "/" + rel.Substring(rename.from.Length) : null;
                    if (newRel != null && data.Exists(newRel.TrimEnd('/'), data.Latest.Index))
                    {
                        string oldName = rename.from.TrimEnd('/').Split('/').Last();
                        string newName = rename.to.TrimEnd('/').Split('/').Last();
                        foreach (var r in v.Refs.Where(x => x.Rel.Equals(rel, StringComparison.OrdinalIgnoreCase) && x.SourceLine > 0))
                        {
                            if (!doneRefs.Add(r.SourceFile + "\n" + r.SourceLine)) continue;
                            plan.baseEdits.Add(new DcRepairEdit
                            {
                                File = r.SourceFile, Line = r.SourceLine, Find = Regex.Escape(oldName), Replace = newName,
                                Description = $"{oldName} → {newName}({rename.note})",
                            });
                        }
                        continue;
                    }
                    var move = data.Moves.FirstOrDefault(x => rel.StartsWith(x.from, StringComparison.OrdinalIgnoreCase));
                    plan.baseManual.Add($"{name}: {rel} は最新版にありません" + (move.from != null ? "。" + move.note : "。手で書き換える必要があります"));
                }

                // 2. 足りない設定: PistonArea・ShoeFriction は車両の性能ファイルの [Brake] と同じ値を足す
                foreach (var b in v.Brakes.Where(x => x.Kind == "SystemType"))
                {
                    if (!latestBrake.Systems.Contains(b.Value))
                    {
                        var hint = b.Value.Equals("C3", StringComparison.OrdinalIgnoreCase)
                            ? "SystemType = C3 は 2024-09-30 に廃止。CombinedFormationType = jr_dc80 に書き換える必要があります"
                            : $"SystemType = {b.Value} を最新版は知りません";
                        plan.baseManual.Add($"{name}: {Path.GetFileName(b.File)} の {hint}");
                        continue;
                    }
                    // 音の設定の必須の項目(Sound.txt の [AutomaticBrake])
                    if (b.Sound != null && latestBrake.SoundRequired.TryGetValue(b.Value, out var sreq) && doneKeys.Add(b.Sound.Path + "\n[sound]"))
                    {
                        var (sEdit, sUnresolved) = SoundEdit(v, b.Value, b.Sound, sreq);
                        if (sEdit != null) plan.baseEdits.Add(sEdit);
                        if (sUnresolved != null) plan.baseManual.Add($"{name}: {sUnresolved}");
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
                        string val = (k == "PistonArea" || k == "ShoeFriction") ? Clean(pIni?.Value("Brake", k)) : null;
                        if (val == null)
                        {
                            plan.baseManual.Add($"{name}: {Path.GetFileName(b.File)} の [AutomaticBrakeSystem.dll] に {k} が必要です"
                                + (k == "PistonArea" || k == "ShoeFriction" ? "(車両の性能ファイルの [Brake] にも無いため、値が決まりません)" : "(値は車両に合わせて決める必要があります)"));
                            continue;
                        }
                        if (doneKeys.Add(b.File + "\n" + k)) lines.Add($"{k} = {val}");
                    }
                    if (lines.Count == 0 || insertAfter == 0) continue;
                    lines.Insert(0, $"; 気動車車両パック最新版に合わせて BveRefViewer の応急修復で追加({DateTime.Now:yyyy-MM-dd})。値は性能ファイル {Path.GetFileName(brakeParams.FullPath)} の [Brake] と同じ");
                    plan.baseEdits.Add(new DcRepairEdit
                    {
                        File = b.File, Line = insertAfter, Insert = lines,
                        Description = $"[AutomaticBrakeSystem.dll] に {string.Join("・", lacks.Where(k => lines.Any(l => l.StartsWith(k + " "))))} を追加(性能ファイルの [Brake] と同じ値)",
                    });
                }
                foreach (var b in v.Brakes.Where(x => x.Kind == "CombinedFormationType" && !latestBrake.Formations.Contains(x.Value)))
                    plan.baseManual.Add($"{name}: CombinedFormationType = {b.Value} を最新版は知りません");
                foreach (var l in latest.Lacks.Where(x => x.EndsWith("をこの版は知らない")))
                    if (!plan.baseManual.Any(m => m.Contains(l.Replace(" をこの版は知らない", "")))) plan.baseManual.Add($"{name}: {l.Replace("この版", "最新版")}");
                // 古いブレーキ DLL の項目名が合わない、は移行で直る。移さないもの(C3 など)は案内する
                foreach (var ob in v.OldBrakes.Where(o => !converting.Contains(o.Dll) && !OldDllSystem.ContainsKey(o.Dll)))
                    plan.baseManual.Add($"{name}: [{ob.Section}] は最新版にない方式です。編成の書き方(CombinedFormationType)に書き換える必要があります");
            }

            // 今入っているパックが最新版でなければ、修復後は最新版のパックが必要になる
            foreach (var p in vehicles.SelectMany(v => v.Packs).Distinct())
                if (p.Found && !p.IsLatest(data))
                    plan.Cautions.Add($"今入っているパック {p.Dir} は最新版ではありません({p.Describe(data)})。修復後は、最新版 {data.Latest.Label} のパックに入れ替える必要があります。");
            if (plan.Conversions.Count > 0)
            {
                plan.Cautions.Add("古いブレーキ DLL の設定を移すときは、古い書き方の項目も残します(最新版は知らない項目を読み飛ばします)。" +
                                  "同じ名前の項目でも、版によって意味が変わっている場合があります。");
                plan.Cautions.Add("パック同梱の車両は BveHooker(Plugin\\BveHooker\\BveHooker.dll)も読み込んでいます。ブレーキの効き方が合わないときは、" +
                                  "Instructions.yml に足すことも検討してください(自動では足しません)。");
            }
            plan.Rebuild();
            return plan;
        }

        /// <summary>
        /// 古い設定が担っていた方式を推定する。C26.dll(CLE.dll)は、音のフォルダ名(PluginData\De1a など)から、
        /// 別の方式の代わりに使っていると分かれば、その方式にする。
        /// </summary>
        private static (string system, string evidence) InferSystem(DcOldBrakeConfig ob, string dllSystem)
        {
            if (dllSystem != "C26") return (dllSystem, $"{ob.Section} の設定なので {dllSystem}");
            ob.Values.TryGetValue("SoundFilesRootPath", out var sound);
            string folder = (sound ?? "").Trim().Trim('"').TrimEnd('\\', '/').Split('\\', '/').LastOrDefault() ?? "";
            string f = folder.ToLowerInvariant();
            string sys = Regex.IsMatch(f, @"^der\d*$") ? "DER"
                       : Regex.IsMatch(f, @"^de\d*[a-z]?$") ? "DE"
                       : Regex.IsMatch(f, @"^dae\d*$") ? "DAE"
                       : Regex.IsMatch(f, @"^da\d*$") ? "DA"
                       : Regex.IsMatch(f, @"^(c2j|dare)\d*$") ? "C2J"
                       : null;
            if (sys != null)
                return (sys, $"音のフォルダ「{folder}」から、{sys} の代わりに C26 を使っていると推定");
            return ("C26", folder.Length > 0
                ? $"音のフォルダ「{folder}」からは方式が分からないので、C26 のまま"
                : "手がかりが無いので、C26 のまま");
        }

        /// <summary>移す先の方式を変えたあとなどに、書き換えの一覧を作り直す。</summary>
        public void Rebuild()
        {
            Edits.Clear();
            Manual.Clear();
            Edits.AddRange(baseEdits);
            Manual.AddRange(baseManual);
            var data = DcPackData.Instance;
            var latestBrake = data.BrakeAt(data.Latest.Index);
            var doneRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in Conversions)
            {
                var ob = c.Old;
                if (ob.HeaderLine <= 0) { Manual.Add($"{c.Title}: 見出しの行が分からないため移せません"); continue; }

                // 先に、最新版で必須の項目のうち足りないものの値を決める。PistonArea・ShoeFriction は性能ファイルの [Brake]、
                // ほかはパック同梱の同じ方式の設定(PluginSettings)の値を使う。1つでも決まらなければ、中途半端に書き換えないよう移さない
                var template = FindTemplate(c.Vehicle, c.Target);
                var need = new List<string>();
                bool knownReq = latestBrake.Required.TryGetValue(c.Target, out var req);
                if (knownReq) need.AddRange(req);
                if (template != null)
                {
                    // 弁の必須の項目は、パック同梱の同じ方式の設定に書かれているものだけ(どの方式がどの弁を使うかは分からないため)。
                    // DA のように方式の必須の項目が DLL から分からない方式は、ほかの方式で必須の項目のうち、同梱の設定に書かれているものも足す
                    var anyRequired = new HashSet<string>(latestBrake.Required.Values.SelectMany(x => x), StringComparer.OrdinalIgnoreCase);
                    need.AddRange(template.Sections["AutomaticBrakeSystem.dll"].Keys.Where(k =>
                        latestBrake.ValveRequired.Contains(k) || (!knownReq && anyRequired.Contains(k))));
                }
                var lines = new List<string>();
                var fromParams = new List<string>();
                var fromTemplate = new List<string>();
                var unresolved = new List<string>();

                // 参考にする設定が選ばれていれば、その [AutomaticBrakeSystem.dll] の項目を移す(音・ファイルの場所と方式は除く)。
                // 古い設定に同じ項目があれば参考の値に置き換える。PistonArea・ShoeFriction は車両そのものの値なので、性能ファイルを優先する
                var fromReference = new List<string>();
                var replaced = new List<(string key, string oldVal, string newVal)>();
                Dictionary<string, string> refSec = null;
                if (c.Reference != null && c.Reference.Sections.TryGetValue("AutomaticBrakeSystem.dll", out refSec))
                {
                    string refSystem = c.Reference.Value("AutomaticBrakeSystem.dll", "SystemType");
                    if (refSystem != null && !refSystem.Equals(c.Target, StringComparison.OrdinalIgnoreCase))
                        Manual.Add($"{c.Title}: 参考にした設定の SystemType は {refSystem} です(移す先は {c.Target})。項目の意味が合わないことがあります");
                    foreach (var kv in refSec)
                    {
                        if (DcConversion.IsNotTransplanted(kv.Key)) continue;
                        if ((kv.Key == "PistonArea" || kv.Key == "ShoeFriction") && Clean(c.Params?.Value("Brake", kv.Key)) != null) continue;
                        string val = Clean(kv.Value);
                        if (val == null) continue;
                        if (ob.Values.TryGetValue(kv.Key, out var oldVal))
                        {
                            if (!string.Equals(Clean(oldVal), val, StringComparison.Ordinal)) replaced.Add((kv.Key, Clean(oldVal), val));
                        }
                        else
                        {
                            lines.Add($"{kv.Key} = {val}");
                            fromReference.Add(kv.Key);
                        }
                    }
                }

                foreach (var k in need.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (ob.Values.ContainsKey(k) || fromReference.Contains(k, StringComparer.OrdinalIgnoreCase)) continue;
                    string val = null;
                    if (k == "PistonArea" || k == "ShoeFriction")
                    {
                        val = Clean(c.Params?.Value("Brake", k));
                        if (val != null) fromParams.Add(k);
                    }
                    if (val == null && template != null)
                    {
                        val = Clean(template.Value("AutomaticBrakeSystem.dll", k));
                        if (val != null) fromTemplate.Add(k);
                    }
                    if (val == null) unresolved.Add(k);
                    else lines.Add($"{k} = {val}");
                }

                // 音の設定(Sound.txt の [AutomaticBrake]): 最新版で必須の音の項目が無いと読み込みで止まるので、パック同梱の音を足す
                DcRepairEdit soundEdit = null;
                var sound = DcSoundFile.Read(ob.File, ob.Values);
                if (sound != null && latestBrake.SoundRequired.TryGetValue(c.Target, out var sreq))
                {
                    string sUnresolved;
                    (soundEdit, sUnresolved) = SoundEdit(c.Vehicle, c.Target, sound, sreq);
                    if (sUnresolved != null)
                    {
                        // 音が決まらないまま移すと、最新版は読み込みで止まるので移さない
                        Manual.Add($"{c.Title}: {sUnresolved}。音が決まらないため、自動では移しません");
                        continue;
                    }
                }
                if (unresolved.Count > 0)
                {
                    Manual.Add($"{c.Title}: SystemType = {c.Target} に移すのに必要な {string.Join("・", unresolved)} の値が決まらないため、自動では移しません"
                        + (template == null ? "(パックが見つからないか、パックの PluginSettings に同じ方式の設定が無いため、値を借りられません)" : "")
                        + "。「参考にする設定」で同じ方式の新しい形の設定を選ぶか、パック同梱の同じ方式の設定と見比べて書き直してください");
                    continue;
                }
                if (template == null && refSec == null)
                    Manual.Add($"{c.Title}: 入っているパックに SystemType = {c.Target} の設定(PluginSettings)が無いため、弁の項目は確かめていません");

                // (1) Instructions.yml などの DLL の指定: Plugin\AirBrake\CLE\C26.dll → Plugin\AirBrake\AutomaticBrakeSystem.dll
                foreach (var r in c.Vehicle.Refs.Where(x => x.SourceLine > 0 && OldBrakeDllOf(x.Rel) == ob.Dll))
                {
                    if (!doneRefs.Add(r.SourceFile + "\n" + r.SourceLine)) continue;
                    string folder = r.Rel.Split('/')[2];
                    Edits.Add(new DcRepairEdit
                    {
                        File = r.SourceFile, Line = r.SourceLine,
                        Find = Regex.Escape(folder) + @"[\\/¥]+" + Regex.Escape(Path.GetFileName(r.Rel)), Replace = "AutomaticBrakeSystem.dll",
                        Description = $"{folder}\\{Path.GetFileName(r.Rel)} → AutomaticBrakeSystem.dll(方式ごとの DLL は廃止されたため)",
                    });
                }

                // (2) 見出しを [AutomaticBrakeSystem.dll] にして、方式を書く
                Edits.Add(new DcRepairEdit
                {
                    File = ob.File, Line = ob.HeaderLine,
                    Find = @"\[\s*" + Regex.Escape(ob.Section) + @"\s*\]", Replace = "[AutomaticBrakeSystem.dll]",
                    Insert = new List<string>
                    {
                        $"; BveRefViewer の応急修復で [{ob.Section}] から移した({DateTime.Now:yyyy-MM-dd})。"
                            + (c.Target == c.Inferred ? c.Evidence : $"方式は {c.Target} を選んだ(推定は {c.Inferred}: {c.Evidence})"),
                        $"SystemType = {c.Target}",
                    },
                    Description = $"[{ob.Section}] → [AutomaticBrakeSystem.dll]、SystemType = {c.Target}",
                });

                // (3) 参考の設定と値が違う項目は、参考の値に置き換える(元の値はコメントに残す)
                foreach (var (key, oldVal, newVal) in replaced)
                {
                    if (!ob.KeyLines.TryGetValue(key, out int line)) continue;
                    Edits.Add(new DcRepairEdit
                    {
                        File = ob.File, Line = line,
                        Find = @"^\s*" + Regex.Escape(key) + @"\s*=.*$",
                        Replace = $"{key} = {newVal}  ; 元は {oldVal}(BveRefViewer の応急修復で、参考にした設定の値に置き換えた)",
                        Description = $"{key} を参考の設定の値に置き換え({oldVal} → {newVal})",
                    });
                }

                // (4) 足りない項目を、セクションの最後の項目の後ろに足す
                if (lines.Count > 0)
                {
                    var src = new List<string>();
                    if (fromReference.Count > 0) src.Add($"{string.Join("・", fromReference)} は参考にした {c.Reference.Path}");
                    if (fromParams.Count > 0) src.Add($"{string.Join("・", fromParams)} は性能ファイル {Path.GetFileName(c.Params.Path)} の [Brake]");
                    if (fromTemplate.Count > 0) src.Add($"{string.Join("・", fromTemplate)} はパック同梱の {RelativeToPack(template.Path)}(SystemType = {c.Target})");
                    lines.Insert(0, $"; SystemType = {c.Target} の項目(BveRefViewer の応急修復で追加)。値は " + string.Join("、", src) + " と同じ");
                    Edits.Add(new DcRepairEdit
                    {
                        File = ob.File, Line = ob.LastKeyLine, Insert = lines,
                        Description = fromReference.Count > 0
                            ? $"参考の設定から {fromReference.Count} 項目" + (fromParams.Count + fromTemplate.Count > 0 ? $"、ほかに {string.Join("・", fromParams.Concat(fromTemplate))}" : "") + " を追加"
                            : $"SystemType = {c.Target} に必要な {string.Join("・", fromParams.Concat(fromTemplate))} を追加",
                    });
                }

                // (5) 音の設定に足りない項目を足す
                if (soundEdit != null && doneRefs.Add(soundEdit.File + "\n[sound]")) Edits.Add(soundEdit);

                // (6) 運転台の圧力計: 古いブレーキ DLL は ats101〜104 に圧力を書いていたが、AutomaticBrakeSystem.dll は書かない
                //     (パックも 2024-09 に mr・er・bp・bc に書き換えた)。そのままだと針が別の値で回り続ける
                foreach (var e in PanelEdits(c.Vehicle))
                    if (doneRefs.Add(e.File + "\n" + e.Line)) Edits.Add(e);
            }
            Manual.Sort(StringComparer.Ordinal);
            RecordStamps();
        }

        // 計画を作ったときのファイルの更新日時と大きさ(書き換える前に、変わっていないか確かめる)
        private readonly Dictionary<string, (DateTime time, long length)> stamps =
            new Dictionary<string, (DateTime, long)>(StringComparer.OrdinalIgnoreCase);

        private void RecordStamps()
        {
            foreach (var e in Edits)
            {
                if (stamps.ContainsKey(e.File)) continue;
                try
                {
                    var fi = new FileInfo(e.File);
                    if (fi.Exists) stamps[e.File] = (fi.LastWriteTimeUtc, fi.Length);
                }
                catch (Exception) { }
            }
        }

        /// <summary>入っているパックの PluginSettings から、その方式の設定(例: DA → Dc20.txt)を探す。直下のものを優先する。</summary>
        private static IniFile FindTemplate(DcPackVehicle v, string system)
        {
            foreach (var p in v.Packs.Where(x => x.Found))
            {
                string dir = Path.Combine(p.Dir, "PluginSettings");
                if (!Directory.Exists(dir)) continue;
                IEnumerable<string> files;
                try
                {
                    files = Directory.GetFiles(dir, "*.txt").OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                        .Concat(Directory.GetFiles(dir, "*.txt", SearchOption.AllDirectories)
                                         .Where(f => !string.Equals(Path.GetDirectoryName(f), dir, StringComparison.OrdinalIgnoreCase))
                                         .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                        .ToList();
                }
                catch (Exception) { continue; }
                foreach (var f in files)
                {
                    var ini = IniFile.Load(f);
                    if (ini?.Value("AutomaticBrakeSystem.dll", "SystemType") is string st && st.Equals(system, StringComparison.OrdinalIgnoreCase))
                        return ini;
                }
            }
            return null;
        }

        /// <summary>
        /// 音の設定に足りない必須の項目を足す書き換え。値は、入っているパックの同じ方式の車両の音(パック同梱の
        /// PluginSettings の SoundFilesRootPath と同じ名前のフォルダの Sound.txt)を、車両の Sound.txt からの相対パスで指す。
        /// 足りないものが無ければ (null, null)。決まらない項目があれば、書き換えは作らず理由を返す。
        /// </summary>
        private static (DcRepairEdit edit, string unresolved) SoundEdit(DcPackVehicle v, string system, DcSoundFile snd, string[] required)
        {
            string label = $"{Path.GetFileName(Path.GetDirectoryName(snd.Path))}\\{Path.GetFileName(snd.Path)}";
            if (!snd.Exists) return (null, $"音の設定 {snd.Path} が見つからないため、[{snd.Section}] の {string.Join("・", required)} を確かめられません");
            var lacks = snd.Lacking(required);
            if (lacks.Count == 0) return (null, null);
            string dir = Path.GetDirectoryName(snd.Path);
            var lines = new List<string>();
            var missing = new List<string>();
            string from = null;
            foreach (var k in lacks)
            {
                var (wav, src) = FindPackSound(v, system, k);
                if (wav == null) { missing.Add(k); continue; }
                lines.Add($"{k} = {MakeRelative(dir, wav)}");
                from = from ?? src;
            }
            if (missing.Count > 0)
                return (null, $"音の設定 {label} の [{snd.Section}] に {string.Join("・", missing)} が必要ですが、入っているパックに同じ項目の音が見つかりません");
            lines.Insert(0, $"; 気動車車両パック最新版に合わせて BveRefViewer の応急修復で追加({DateTime.Now:yyyy-MM-dd})。音はパック同梱の {RelativeToPack(from)} と同じ");
            var edit = new DcRepairEdit { File = snd.Path, Description = $"音の設定の [{snd.Section}] に {string.Join("・", lacks)} を追加(パック同梱の音)" };
            if (snd.HeaderLine > 0)
            {
                edit.Line = snd.LastKeyLine;
                edit.Insert = lines;
            }
            else
            {
                // セクションが無ければ、ファイルの最後に足す
                edit.Line = snd.LineCount;
                edit.Insert = new List<string> { "", $"[{snd.Section}]" }.Concat(lines).ToList();
            }
            return (edit, null);
        }

        /// <summary>古いブレーキ DLL が圧力を書いていた ATS パネルの番号 → BVE の圧力の Subject(パックの運転台の書き換えと同じ対応)。</summary>
        private static readonly Dictionary<string, string> OldPressureSubjects = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "ats101", "er" }, { "ats102", "mr" }, { "ats103", "bp" }, { "ats104", "bc" },
        };

        /// <summary>車両の運転台パネルで、圧力計が ats101〜104 を読んでいる行を mr・er・bp・bc に書き換える。</summary>
        internal static List<DcRepairEdit> PanelEdits(DcPackVehicle v)
        {
            var edits = new List<DcRepairEdit>();
            var panels = v.Vehicle.DescendantsAndSelf().Where(n => n.Kind == FileKind.Panel && n.Exists)
                          .Select(n => n.FullPath).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var file in panels)
            {
                string[] lines;
                try { lines = BveText.Read(file, int.MaxValue).Lines; } catch (Exception) { continue; }
                for (int i = 0; i < lines.Length; i++)
                {
                    var m = Regex.Match(lines[i], @"^\s*Subject\s*=\s*(ats10[1-4])\b", RegexOptions.IgnoreCase);
                    if (!m.Success) continue;
                    string to = OldPressureSubjects[m.Groups[1].Value];
                    edits.Add(new DcRepairEdit
                    {
                        File = file, Line = i + 1,
                        Find = @"^\s*Subject\s*=\s*" + m.Groups[1].Value + @"\b.*$",
                        Replace = $"Subject = {to}  ; 元は {m.Groups[1].Value}(BveRefViewer の応急修復で、パックと同じく BVE の圧力に書き換えた)",
                        Description = $"圧力計 {m.Groups[1].Value} → {to}(AutomaticBrakeSystem.dll は ats101〜104 に圧力を書かないため)",
                    });
                }
            }
            return edits;
        }

        /// <summary>パック同梱の車両の音の設定から、その項目の音のファイル(フルパス)を探す。同じ方式の音のフォルダを優先する。</summary>
        private static (string wav, string source) FindPackSound(DcPackVehicle v, string system, string key)
        {
            var template = FindTemplate(v, system);
            string leaf = template?.Value("AutomaticBrakeSystem.dll", "SoundFilesRootPath")?.Trim().Trim('"').TrimEnd('\\', '/').Split('\\', '/').LastOrDefault();
            foreach (var p in v.Packs.Where(x => x.Found))
            {
                string vdir = Path.Combine(p.Dir, "Vehicle");
                if (!Directory.Exists(vdir)) continue;
                List<string> files;
                try { files = Directory.GetFiles(vdir, "Sound.txt", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(); }
                catch (Exception) { continue; }
                var ordered = files.Where(f => leaf != null && string.Equals(Path.GetFileName(Path.GetDirectoryName(f)), leaf, StringComparison.OrdinalIgnoreCase))
                                   .Concat(files.Where(f => leaf == null || !string.Equals(Path.GetFileName(Path.GetDirectoryName(f)), leaf, StringComparison.OrdinalIgnoreCase)));
                foreach (var f in ordered)
                {
                    var ini = IniFile.Load(f);
                    string val = Clean(ini?.Value("AutomaticBrake", key));
                    if (val == null) continue;
                    try
                    {
                        string full = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(f), val.Replace('/', '\\')));
                        if (File.Exists(full)) return (full, f);
                    }
                    catch (Exception) { }
                }
            }
            return (null, null);
        }

        /// <summary>フォルダからファイルへの相対パス(ドライブが違えばフルパス)。</summary>
        internal static string MakeRelative(string fromDir, string toFile)
        {
            if (!string.Equals(Path.GetPathRoot(fromDir), Path.GetPathRoot(toFile), StringComparison.OrdinalIgnoreCase)) return toFile;
            var from = fromDir.TrimEnd('\\').Split('\\');
            var to = toFile.Split('\\');
            int i = 0;
            while (i < from.Length && i < to.Length - 1 && string.Equals(from[i], to[i], StringComparison.OrdinalIgnoreCase)) i++;
            return string.Join("\\", Enumerable.Repeat("..", from.Length - i).Concat(to.Skip(i)));
        }

        private static string RelativeToPack(string path)
        {
            return DcPackAnalysis.SplitPackPath(path, out _, out var rel) ? rel.Replace('/', '\\') : Path.GetFileName(path);
        }

        /// <summary>値の後ろのコメント(「; …」)と前後の空白を外す。空ならnull。</summary>
        internal static string Clean(string v)
        {
            if (v == null) return null;
            int c = v.IndexOfAny(new[] { ';', '#' });
            if (c >= 0) v = v.Substring(0, c);
            v = v.Trim();
            return v.Length == 0 ? null : v;
        }

        /// <summary>計画の説明(書き換える前と後の行を含む)。画面とコマンドラインの出力で使う。</summary>
        public string Describe()
        {
            var sb = new StringBuilder();
            var data = DcPackData.Instance;
            if (Conversions.Count > 0)
            {
                sb.AppendLine($"■ 古いブレーキ DLL の設定の移行({Conversions.Count} 件)");
                foreach (var c in Conversions)
                {
                    sb.AppendLine($"  {c.Title} → SystemType = {c.Target}" + (c.Target != c.Inferred ? $"(推定は {c.Inferred})" : ""));
                    sb.AppendLine($"    推定の根拠: {c.Evidence}");
                }
                sb.AppendLine();
            }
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
                    if (cur == null) continue;
                    if (e.Find != null)
                    {
                        sb.AppendLine("      - " + cur.Trim());
                        string after = e.ReplaceIn(cur);
                        sb.AppendLine(after != null ? "      + " + after.Trim() : "      (書き換える文字列が見つかりません)");
                    }
                    else if (e.Insert != null)
                    {
                        sb.AppendLine("        " + cur.Trim() + "   ← この行の後ろに足す");
                    }
                    if (e.Insert != null)
                        foreach (var l in e.Insert) sb.AppendLine("      + " + l);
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
        /// ファイルごとに、すべての書き換えが合うことを先に確かめ、1つでも合わなければそのファイルは書き換えない。
        /// 計画を作ったあとにファイルが変わっていたときも書き換えない。
        /// </summary>
        public List<string> Apply()
        {
            var log = new List<string>();
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            foreach (var g in Edits.GroupBy(e => e.File, StringComparer.OrdinalIgnoreCase))
            {
                string file = g.Key;
                string tmp = null;
                try
                {
                    if (stamps.TryGetValue(file, out var st))
                    {
                        var fi = new FileInfo(file);
                        if (!fi.Exists || fi.LastWriteTimeUtc != st.time || fi.Length != st.length)
                        {
                            log.Add($"✗ {file}: 確認したあとにファイルが変わったため、書き換えませんでした(読み込み直してから修復してください)");
                            continue;
                        }
                    }
                    var text = BveText.Read(file, int.MaxValue);
                    var lines = text.Lines.ToList();
                    var done = new List<string>();
                    var failed = new List<string>();
                    // 行番号がずれないよう、後ろの行から直す(合わないものがあっても最後まで確かめて、まとめて知らせる)
                    foreach (var e in g.OrderByDescending(x => x.Line))
                    {
                        int idx = e.Line - 1;
                        if (idx < 0 || idx >= lines.Count) { failed.Add($"✗ {file} {e.Line} 行目: 行がありません({e.Description})"); continue; }
                        // 同じ行で置き換えと追加がある場合は、置き換えてから後ろに足す
                        if (e.Find != null)
                        {
                            string after = e.ReplaceIn(lines[idx]);
                            if (after == null) { failed.Add($"✗ {file} {e.Line} 行目: 書き換える文字列が見つかりません({e.Description})"); continue; }
                            lines[idx] = after;
                        }
                        if (e.Insert != null) lines.InsertRange(idx + 1, e.Insert);
                        done.Add($"✓ {file} {e.Line} 行目: {e.Description}");
                    }
                    if (failed.Count > 0)
                    {
                        log.AddRange(failed);
                        log.Add($"  {file} は書き換えていません(合わない書き換えがあるため。ほかの {done.Count} 件も行っていません)");
                        continue;
                    }

                    // 一時ファイルに書いてから置き換える(途中で失敗しても元のファイルが半端に残らないように)
                    var enc = text.Encoding ?? new UTF8Encoding(false);
                    string body = string.Join(text.CrLf ? "\r\n" : "\n", lines);
                    tmp = file + ".tmp_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
                    {
                        if (text.HasBom) { var pre = enc.GetPreamble(); fs.Write(pre, 0, pre.Length); }
                        var bytes = enc.GetBytes(body);
                        fs.Write(bytes, 0, bytes.Length);
                    }
                    string backup = UniqueBackupName(file, stamp);
                    File.Replace(tmp, file, backup, true);
                    tmp = null;
                    log.AddRange(done);
                    log.Add($"  元のファイル: {backup}");
                }
                catch (Exception ex)
                {
                    log.Add($"✗ {file}: 書き換えられませんでした({ex.Message})");
                }
                finally
                {
                    if (tmp != null) { try { File.Delete(tmp); } catch (Exception) { } }
                }
            }
            return log;
        }

        /// <summary>「元の名前.bak_日時」。同じ秒にもう一度修復したときは、後ろに _2・_3… を付ける。</summary>
        private static string UniqueBackupName(string file, string stamp)
        {
            string name = file + ".bak_" + stamp;
            for (int i = 2; File.Exists(name); i++) name = file + ".bak_" + stamp + "_" + i;
            return name;
        }
    }
}
