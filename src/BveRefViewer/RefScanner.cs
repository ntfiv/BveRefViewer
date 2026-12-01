using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace BveRefViewer
{
    /// <summary>
    /// シナリオ/車両ファイルから、参照されているファイルを再帰的にたどってツリーを作る。
    ///
    /// BVEの車両関係ファイルはどれも「キー = 相対パス」か「1行1パス」の形なので、
    /// 種類ごとの専用パーサーは持たず、次のルールで汎用的に解析する。
    ///  - 「;」「#」「//」以降はコメント。「[...]」はセクション。
    ///  - 値を「|」「,」で区切り、ファイルのように見えるもの(拡張子付き)をパスとみなす。
    ///    車両ファイルやサウンドファイルなど、値が必ずパスになるキーは拡張子が無くてもパスとみなす。
    ///  - 相対パスは参照元ファイルのフォルダ基準(BVEの仕様)。プラグイン設定から参照される
    ///    ファイルは、見つからなければプラグインDLLのフォルダ基準でも探す。
    ///  - ATSプラグインのDLLには、同じフォルダにある設定ファイル(ini等)を「推定」として子に付ける。
    ///    DetailManagerのdetailmodules.txtもここで拾われ、その中のDLLがさらに展開される。
    /// </summary>
    internal sealed class RefScanner
    {
        /// <summary>中身を解析するテキストの拡張子。</summary>
        private static readonly HashSet<string> TextExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".cfg", ".ini", ".csv", ".xml", ".json", ".toml", ".yaml", ".yml", ".conf" };

        /// <summary>プラグインDLLの隣にあるとき設定ファイルとみなす拡張子。</summary>
        private static readonly HashSet<string> PluginConfigExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".cfg", ".ini", ".csv", ".xml", ".json", ".toml", ".yaml", ".yml", ".conf" };

        /// <summary>見つからなかったときに「見つかりません」と警告する拡張子(誤検出を減らすため既知のものだけ)。</summary>
        private static readonly HashSet<string> KnownFileExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".cfg", ".ini", ".csv", ".xml", ".json", ".toml", ".dll",
            ".wav", ".ogg", ".mp3", ".flac", ".wma", ".m4a",
            ".png", ".bmp", ".jpg", ".jpeg", ".gif", ".tga", ".dds", ".tif", ".tiff",
            ".x", ".csv", ".obj", ".fbx",
        };

        // 説明書のたぐいは例として架空のパスが書かれていることが多いので、推定の対象から外す
        private static readonly Regex DocFileRegex = new Regex(
            @"read[ _\-]?me|りーどみー|リードミー|お読み|読んで|必読|license|licence|ライセンス|notice|copying|copyright|著作権|" +
            @"credits?|authors?|third[ _\-]?party|changelog|changes|history|release[ _\-]?notes?|更新履歴|履歴|" +
            @"manual|マニュアル|説明|はじめに|使い方|使用方法|取扱|取り扱い|解説|規約|利用条件|注意",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // DLL名の末尾のビット数表記(KTY_HOSO64、keisei_x64、frontlamp_x86 など)
        private static readonly Regex ArchSuffixRegex = new Regex(
            @"[_\-\.]?(x64|x86|x32|win64|win32|amd64|64bit|32bit|64|32)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ArchOnlyRegex = new Regex(
            @"^(x64|x86|x32|win64|win32|amd64|64bit|32bit|64|32)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // 「Gauge0 = SPD」のように拡張子なしでファイル名だけ書かれた値
        private static readonly Regex BareNameRegex = new Regex(@"^[A-Za-z0-9_\-]{1,64}$", RegexOptions.Compiled);

        // "a.txt"、"Sound\Motor0.wav" のように拡張子(英字を含む1〜5文字)で終わるもの
        private static readonly Regex ExtRegex = new Regex(@"\.[A-Za-z][A-Za-z0-9]{0,4}$", RegexOptions.Compiled);

        private const int MaxDepth = 24;
        private const long MaxScanBytes = 4 * 1024 * 1024;
        /// <summary>マップファイルは大きいことがあるので、上限を別にする。</summary>
        private const long MaxMapBytes = 64 * 1024 * 1024;

        /// <summary>trueなら、ストラクチャー(.x)の中のテクスチャ画像まで確認する(既定はしない。遅くなるため)。</summary>
        public bool CheckTextures;

        /// <summary>
        /// ファイルのヘッダー種類(小文字)のキャッシュ。路線では同じ他列車ファイルを千回以上参照することがあり、
        /// そのたびにファイルを開くと遅いので、1ファイル1回だけ読む。
        /// </summary>
        /// <summary>
        /// 1回の調べる操作の間だけ使うキャッシュ(ファイルから分かることだけを持つ)。複数の車両・シナリオを続けて調べるときは、
        /// 同じセッションを渡すと、同じファイルを読み直さない。渡さなければ、この調査だけのセッションを作る。
        /// </summary>
        public ScanSession Session;
        private ScanSession S => Session ??= new ScanSession();

        /// <summary>null も覚えておくための入れ物(ヘッダーの無いファイルも1回だけ調べる)。</summary>
        private sealed class Box<T> { public T Value; }

        private string HeaderType(string fullPath)
            => S.Get("htype", fullPath, () => new Box<string> { Value = BveText.ReadHeaderOnly(fullPath)?.HeaderType?.ToLowerInvariant() }).Value;

        private FileKind Kind(string fullPath, string parentKey, FileKind parentKind)
            => DetectKind(fullPath, parentKey, parentKind, HeaderType);

        private PeInfo Pe(string path) => S.Get("pe", path, () => PeInfo.Read(path));

        /// <summary>中身を展開済みのファイル(重複展開・循環参照を防ぐ)。</summary>
        private readonly Dictionary<string, RefNode> expanded = new Dictionary<string, RefNode>(StringComparer.OrdinalIgnoreCase);

        /// <summary>どこかのファイルに明示的に書かれていた(推定ではない)参照先。</summary>
        private readonly HashSet<string> explicitRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 展開済みならtrue(このノードは子を展開しない)。最初に展開したノードが参照を持っていた
        /// ときだけ「上で展開済み」と表示する(中身に参照の無いcsv等で表示がうるさくならないように)。
        /// </summary>
        private bool AlreadyExpanded(RefNode node)
        {
            if (expanded.TryGetValue(node.FullPath, out var first))
            {
                if (first.Children.Count > 0) node.Duplicate = true;
                return true;
            }
            expanded.Add(node.FullPath, node);
            return false;
        }

        public RefNode ScanRoot(string path)
        {
            string full = Path.GetFullPath(path);
            var root = new RefNode
            {
                FullPath = full,
                RawValue = Path.GetFileName(full),
                Exists = File.Exists(full),
            };
            root.Kind = Kind(full, null, FileKind.Unknown);
            if (root.Kind == FileKind.Unknown || root.Kind == FileKind.Text)
            {
                // ヘッダーで判別できないときは、とりあえず車両ファイル同様に中身をたどる
                root.Kind = FileKind.Text;
            }
            if (!root.Exists) root.Warnings.Add("ファイルが見つかりません");
            Expand(root, 0);
            MarkExternal(root, null);
            return root;
        }

        // ------------------------------------------------------------------
        // 車両フォルダの外のファイル
        // ------------------------------------------------------------------

        /// <summary>
        /// 車両ごとに「車両フォルダ」を決め、その外にある参照先に External を付ける
        /// (BveDcTrainPack-master や GeneralAtsPlugin のような共有データ)。
        /// </summary>
        private static void MarkExternal(RefNode node, string packageRoot)
        {
            bool topRoute = node.Kind == FileKind.Route && node.Parent?.Kind != FileKind.Route;
            if (IsLoadedVehicle(node))
            {
                node.VehicleRoot = GuessVehicleRoot(node);
                packageRoot = node.VehicleRoot;
            }
            else if (topRoute && node.Exists)
            {
                // 路線も同じように「路線フォルダ」を決め、その外(Nagoya_Common など)を外部とする
                node.RouteRoot = GuessRouteRoot(node);
                packageRoot = node.RouteRoot;
            }
            else if (packageRoot != null &&
                     node.FullPath.IndexOfAny(Path.GetInvalidPathChars()) < 0) // パスとして不正な参照は場所を判定しない
            {
                node.External = !IsUnder(node.FullPath, packageRoot);
            }
            foreach (var c in node.Children) MarkExternal(c, packageRoot);

            // 車両と、最上位の路線(マッププラグイン)について、AtsEXを使っているかを記録する
            if (IsLoadedVehicle(node) || topRoute)
                node.UsesAtsEx = node.DescendantsAndSelf().Any(d =>
                    d.Kind == FileKind.AtsExPluginList || (d.Kind == FileKind.AtsPlugin && IsAtsExCaller(d.FullPath)));
        }

        /// <summary>
        /// 実際に読み込まれる車両ファイルか。プラグインの設定でフォルダが指定されていて、その中身の一覧に
        /// 車両ファイルが並んでいるだけのもの(中身は読まない)は除く。
        /// </summary>
        internal static bool IsLoadedVehicle(RefNode n)
            => n.Kind == FileKind.Vehicle && n.Exists && n.Parent?.Kind != FileKind.Folder;

        /// <summary>
        /// 車両フォルダを推定する。基本は車両ファイルのあるフォルダだが、車両ファイルが
        /// Vehicle_txt のようなサブフォルダにあって参照の大半が「..\Notch」などを指している場合は、
        /// 1つ上のフォルダを車両フォルダとする(そこに直接の参照の半数以上が収まる場合だけ)。
        /// 2階層以上は上がらない(共有データを多く参照する車両で、隣の車両まで含む大きな
        /// フォルダを車両フォルダと誤認し、「未参照ファイル」が他の車両のファイルだらけになるのを防ぐ)。
        /// </summary>
        internal static string GuessVehicleRoot(RefNode vehicle)
        {
            string start = Path.GetDirectoryName(vehicle.FullPath);
            var refs = vehicle.Children.Where(c => c.Exists).Select(c => c.FullPath).ToList();
            if (refs.Count == 0) return start;
            if (refs.Count(r => IsUnder(r, start)) * 2 >= refs.Count) return start;
            string up = Path.GetDirectoryName(start);
            if (up != null && Path.GetDirectoryName(up) != null && // ドライブ直下までは上がらない
                refs.Count(r => IsUnder(r, up)) * 2 >= refs.Count)
                return up;
            return start;
        }

        /// <summary>
        /// 路線フォルダを推定する。シナリオから読まれた路線なら、シナリオのフォルダの直下にある
        /// 「路線のパッケージのフォルダ」(例: Scenarios\YamatojiLine、Uchibo\Uchibo20)。
        /// マップファイルを直接開いたときなどは、車両と同じ考え方(半数以上の参照が収まる所)で決める。
        /// </summary>
        internal static string GuessRouteRoot(RefNode route)
        {
            if (route.Parent?.Kind == FileKind.Scenario)
            {
                string scenarioDir = Path.GetDirectoryName(route.Parent.FullPath);
                if (IsUnder(route.FullPath, scenarioDir))
                {
                    string rel = route.FullPath.Substring(scenarioDir.TrimEnd('\\').Length + 1);
                    int sep = rel.IndexOf('\\');
                    return sep > 0 ? Path.Combine(scenarioDir, rel.Substring(0, sep)) : scenarioDir;
                }
            }
            return GuessVehicleRoot(route);
        }

        internal static bool IsUnder(string path, string dir)
        {
            if (path == null || dir == null) return false;
            string d = dir.TrimEnd('\\') + "\\";
            return path.StartsWith(d, StringComparison.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------------
        // 種類の判定
        // ------------------------------------------------------------------

        /// <summary>
        /// 種類を決める。参照元のキーで決まるものはキーを優先し、次にヘッダー、最後に拡張子。
        /// </summary>
        internal static FileKind DetectKind(string fullPath, string parentKey, FileKind parentKind,
                                            Dictionary<string, string> headerCache = null)
        {
            Func<string, string> get = null;
            if (headerCache != null)
                get = f =>
                {
                    if (!headerCache.TryGetValue(f, out var t)) headerCache[f] = t = BveText.ReadHeaderOnly(f)?.HeaderType?.ToLowerInvariant();
                    return t;
                };
            return DetectKind(fullPath, parentKey, parentKind, get);
        }

        /// <summary>種類を決める。getHeaderType はヘッダーの種類(小文字)を返す(null なら毎回ファイルを読む)。</summary>
        internal static FileKind DetectKind(string fullPath, string parentKey, FileKind parentKind, Func<string, string> getHeaderType)
        {
            string ext = Path.GetExtension(fullPath);
            string key = parentKey?.Trim().ToLowerInvariant();

            // 路線(マップ)から読まれるファイルは、どの文で読まれたかで種類が決まる
            if (parentKind == FileKind.Route && key != null)
            {
                switch (key)
                {
                    case "include": return FileKind.Route;
                    case "structure.load": return FileKind.StructureList;
                    case "signal.load": return FileKind.SignalList;
                    case "sound.load": return FileKind.SoundList;
                    case "sound3d.load": return FileKind.Sound3DList;
                    case "station.load": return FileKind.StationList;
                }
                if (key.EndsWith("::mappluginusing>")) return FileKind.AtsExPluginList;
                if (key.StartsWith("train")) return FileKind.OtherTrain;
            }

            if (parentKind == FileKind.Vehicle && key != null)
            {
                switch (key)
                {
                    case "performancecurve": return FileKind.PerformanceCurve;
                    case "parameters": return FileKind.Parameters;
                    case "panel": return FileKind.Panel;
                    case "sound": return FileKind.Sound;
                    case "motornoise": return FileKind.MotorNoise;
                    case "ats":
                    case "ats32":
                    case "ats64": return FileKind.AtsPlugin;
                }
            }
            if (parentKind == FileKind.Scenario && key != null)
            {
                if (key == "route") return FileKind.Route;
                if (key == "vehicle") return FileKind.Vehicle;
            }
            if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
            {
                if (parentKind == FileKind.AtsExPluginList) return FileKind.AtsExPlugin;
                // プラグイン一覧・プラグイン設定から参照されるDLLは子プラグインとみなす
                if (parentKind == FileKind.PluginList || parentKind == FileKind.PluginConfig || parentKind == FileKind.AtsPlugin)
                    return FileKind.AtsPlugin;
                return FileKind.Library;
            }

            if (TextExts.Contains(ext) && File.Exists(fullPath))
            {
                if (Path.GetFileName(fullPath).Equals("detailmodules.txt", StringComparison.OrdinalIgnoreCase))
                    return FileKind.PluginList;
                // プラグインの設定から先は、BVEの形式に似たヘッダーがあってもプラグイン独自の形式とみなす
                if (parentKind == FileKind.AtsPlugin || parentKind == FileKind.PluginConfig || parentKind == FileKind.PluginList)
                    return FileKind.PluginConfig;

                string type = getHeaderType != null ? getHeaderType(fullPath) : BveText.ReadHeaderOnly(fullPath)?.HeaderType?.ToLowerInvariant();
                if (type != null)
                {
                    if (type == "scenario") return FileKind.Scenario;
                    if (type == "vehicle") return FileKind.Vehicle;
                    if (type == "map") return FileKind.Route;
                    if (type.Contains("parameters")) return FileKind.Parameters;
                    // 「Vehicle Performance Table」「Motor Noise Table」は表。曲線・モーター音ファイル本体より先に判定する
                    if (type.Contains("performance table")) return FileKind.PerformanceTable;
                    if (type.Contains("motor noise table")) return FileKind.MotorNoiseTable;
                    if (type.Contains("performance")) return FileKind.PerformanceCurve;
                    if (type.Contains("panel")) return FileKind.Panel;
                    if (type.Contains("motor")) return FileKind.MotorNoise;
                    if (type.Contains("sound")) return FileKind.Sound;
                }
                // ヘッダーの無い表でも、性能曲線・モーター音ファイルから参照されていれば表とみなす
                if (parentKind == FileKind.PerformanceCurve) return FileKind.PerformanceTable;
                if (parentKind == FileKind.MotorNoise) return FileKind.MotorNoiseTable;
                return ext.Equals(".csv", StringComparison.OrdinalIgnoreCase) ? FileKind.Csv : FileKind.Text;
            }

            switch (ext.ToLowerInvariant())
            {
                case ".png": case ".bmp": case ".jpg": case ".jpeg": case ".gif":
                case ".tga": case ".dds": case ".tif": case ".tiff":
                    return FileKind.Image;
                case ".wav": case ".ogg": case ".mp3": case ".flac": case ".wma": case ".m4a":
                    return FileKind.Audio;
                case ".x": case ".obj": case ".fbx":
                    return FileKind.Model;
                case ".csv": return FileKind.Csv;
                case ".txt": case ".cfg": case ".ini": return FileKind.Text;
            }
            return FileKind.Other;
        }

        /// <summary>このキーの値は、拡張子が無くても必ずファイルパスとして扱う。</summary>
        private static bool IsPathKey(FileKind kind, string key)
        {
            string k = key?.Trim().ToLowerInvariant();
            switch (kind)
            {
                case FileKind.Scenario:
                    return k == "route" || k == "vehicle" || k == "image";
                case FileKind.Vehicle:
                    return k != null;
                case FileKind.Sound:
                    return k != null;
                case FileKind.PerformanceCurve:
                    return k != null;
                case FileKind.MotorNoise:
                    return k == "volume" || k == "frequency";
                case FileKind.Panel:
                    return k != null && k.EndsWith("image");
                case FileKind.PluginList:
                    return true;
                default:
                    return false;
            }
        }

        // ------------------------------------------------------------------
        // 展開
        // ------------------------------------------------------------------

        /// <summary>
        /// ノードの中身をたどる。1つのファイルで予期しないエラーが起きても、
        /// 全体の読み込みを止めずにそのノードの警告として残す。
        /// </summary>
        private void Expand(RefNode node, int depth)
        {
            Token.ThrowIfCancellationRequested();
            nodeCount++;
            ReportProgress(node.FullPath);
            try
            {
                ExpandCore(node, depth);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                // キャンセルだけは呼び出し元まで伝える(それ以外は警告として残して続ける)
                node.Warnings.Add("解析中にエラーが起きました: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // 進み具合とキャンセル
        // ------------------------------------------------------------------

        /// <summary>読み込みを途中でやめるためのトークン(画面のキャンセルボタン)。</summary>
        public CancellationToken Token;

        /// <summary>進み具合の通知先(画面のステータスバー)。nullなら通知しない。</summary>
        public IProgress<ScanProgress> Progress;

        private int nodeCount;
        private readonly Stopwatch reportWatch = Stopwatch.StartNew();
        private long lastReportMs = -1000;

        /// <summary>進み具合を知らせる。画面の更新が追いつかなくならないよう、0.1秒に1回まで。</summary>
        private void ReportProgress(string current)
        {
            if (Progress == null) return;
            long now = reportWatch.ElapsedMilliseconds;
            if (now - lastReportMs < 100) return;
            lastReportMs = now;
            Progress.Report(new ScanProgress { Files = expanded.Count, References = nodeCount, Current = current });
        }

        private void ExpandCore(RefNode node, int depth)
        {
            if (!node.Exists || depth > MaxDepth) return;

            if (node.Kind == FileKind.AtsPlugin || node.Kind == FileKind.Library || node.Kind == FileKind.AtsExPlugin)
            {
                ExpandDll(node, depth);
                return;
            }
            string ext = Path.GetExtension(node.FullPath);
            if (node.Kind == FileKind.Model)
            {
                // ストラクチャーのテクスチャは、オプションがオンのときだけ確認する
                if (CheckTextures && ext.Equals(".x", StringComparison.OrdinalIgnoreCase)) ExpandXTextures(node, depth);
                return;
            }
            if (!TextExts.Contains(ext)) return;

            if (AlreadyExpanded(node))
            {
                ReadHeaderInfo(node);
                return;
            }
            long limit = node.Kind == FileKind.Route ? MaxMapBytes : MaxScanBytes;
            if (new FileInfo(node.FullPath).Length > limit)
            {
                node.NotExpanded = true;
                node.Warnings.Add("ファイルが大きすぎるため中身を解析していません");
                return;
            }

            // どこから読まれても中身の読み方が同じファイルは、書かれた参照をセッションに覚え、次からはファイルを読まずに使う
            if (IsCacheable(node))
            {
                // 初めて読むときは、読みながら子を付ける(fresh)。覚えてあれば、ファイルを読まずに覚えた参照から子を付ける
                bool fresh = false;
                var parsed = S.Get("refs:" + node.Kind, node.FullPath, () => { fresh = true; return ParseToRecord(node, depth); });
                if (parsed != null && !fresh) ApplyParsed(node, parsed, depth);
                return; // parsed が null なら読めなかった(警告は付けてある)
            }

            BveTextLines text;
            try { text = BveText.OpenLines(node.FullPath, Token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                node.Warnings.Add("読み込めません: " + ex.Message);
                return;
            }
            // 覚えないファイルの中で記録しないように(入れ子で読まれたとき、親の記録に混ざらないように)
            var outer = recording;
            recording = null;
            try
            {
                using (text) ParseText(node, text, depth);
            }
            finally
            {
                recording = outer;
            }
        }

        /// <summary>
        /// 書かれた参照を覚えてよいファイルか: 読み方がファイルの種類だけで決まるもの(車両・設定・シナリオなどとリスト)。
        /// マップ(変数が前のファイルから続く)と、親によって読み方が変わる PluginOrganizer・PluginConverter の設定、
        /// AtsEX の一覧は、毎回読む。
        /// </summary>
        private static bool IsCacheable(RefNode node)
        {
            switch (node.Kind)
            {
                case FileKind.Route:
                case FileKind.AtsExPluginList:
                    return false;
                case FileKind.StructureList:
                case FileKind.SignalList:
                case FileKind.SoundList:
                case FileKind.Sound3DList:
                case FileKind.StationList:
                    return true;
            }
            return !(node.Parent != null && (PluginOrganizerConfigName(node.Parent.FullPath) != null ||
                                             PluginConverterConfigName(node.Parent.FullPath) != null));
        }

        /// <summary>
        /// ParseToRecord が読んでいる間に、書かれた参照を記録する先(読んでいないときは null)。
        /// 参照先のファイルを続けて読む(入れ子になる)ので、読み始めに付け替え、読み終わりに戻す。
        /// </summary>
        private ParsedText recording;

        /// <summary>
        /// ファイルを読んで、ツリーに参照を付けながら、書かれた参照を記録する。読めなければ null
        /// (警告を付ける)。返したものは、ほかの調査で同じファイルを読むときに ApplyParsed で使う。
        /// </summary>
        private ParsedText ParseToRecord(RefNode node, int depth)
        {
            BveTextLines text;
            try { text = BveText.OpenLines(node.FullPath, Token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                node.Warnings.Add("読み込めません: " + ex.Message);
                return null;
            }
            var rec = new ParsedText
            {
                EncodingName = text.EncodingName, HeaderType = text.HeaderType,
                HeaderVersion = text.HeaderVersion, EncodingWarning = text.EncodingWarning,
            };
            var prev = recording;
            recording = rec;
            try
            {
                using (text) ParseText(node, text, depth);
            }
            finally
            {
                recording = prev;
            }
            return rec;
        }

        /// <summary>覚えておいた参照から、このノードの子を作る(ファイルは読まない)。パスの解決と展開はこの調査で行う。</summary>
        private void ApplyParsed(RefNode node, ParsedText parsed, int depth)
        {
            node.EncodingName = parsed.EncodingName;
            node.HeaderType = parsed.HeaderType;
            node.HeaderVersion = parsed.HeaderVersion;
            if (parsed.EncodingWarning != null) node.Warnings.Add(parsed.EncodingWarning);
            string baseDir = Path.GetDirectoryName(node.FullPath);
            string pluginDir = null;
            var plugin = node.NearestPluginAncestor();
            if (plugin != null) pluginDir = Path.GetDirectoryName(plugin.FullPath);
            int n = 0;
            foreach (var e in parsed.Emissions)
            {
                if ((++n & 1023) == 0) Token.ThrowIfCancellationRequested();
                if (e.Folder) AddFolderReference(node, e.Raw, e.Key, e.Section, e.Line, baseDir, pluginDir, depth);
                else
                {
                    var child = AddReference(node, e.Raw, e.Key, e.Section, e.Line, baseDir, pluginDir, e.PathKey, depth);
                    WarnSemicolonKey(node, child, e.Key, e.PathKey);
                    if (Path.GetExtension(node.FullPath).Equals(".xml", StringComparison.OrdinalIgnoreCase)
                        && node.Kind != FileKind.AtsExPluginList) DropIfMissing(node, child); // ParseXmlReferences と同じ
                }
            }
            if (node.Kind == FileKind.Vehicle) AttachVehiclePluginUsing(node, depth);
        }

        /// <summary>書かれた参照を記録する(読んでいる最中だけ)。</summary>
        private void Record(bool folder, string raw, string key, string section, int line, bool pathKey)
            => recording?.Emissions.Add(new ParsedText.Emission { Folder = folder, Raw = raw, Key = key, Section = section, Line = line, PathKey = pathKey });

        /// <summary>開いたテキストを、種類ごとの読み方で解析する。</summary>
        private void ParseText(RefNode node, BveTextLines text, int depth)
        {
            node.EncodingName = text.EncodingName;
            node.HeaderType = text.HeaderType;
            node.HeaderVersion = text.HeaderVersion;
            if (text.EncodingWarning != null) node.Warnings.Add(text.EncodingWarning);

            switch (node.Kind)
            {
                case FileKind.AtsExPluginList:
                    ParseAtsExPluginUsing(node, text, depth);
                    return;
                case FileKind.Route:
                    ParseMap(node, text, depth);
                    return;
                case FileKind.StructureList:
                case FileKind.SignalList:
                case FileKind.SoundList:
                case FileKind.Sound3DList:
                case FileKind.StationList:
                    ParseList(node, text, depth);
                    return;
            }
            ParseReferences(node, text, depth);

            // AtsEXの車両プラグイン一覧は、車両ファイルと同じフォルダに置かれる
            if (node.Kind == FileKind.Vehicle) AttachVehiclePluginUsing(node, depth);
        }

        private void ReadHeaderInfo(RefNode node)
        {
            // 文字コードの判定に使うので、先頭512バイトより多めに読む(行は覚えない)
            var h = S.Get("hinfo", node.FullPath, () =>
            {
                var t = BveText.ReadHeaderOnly(node.FullPath, 64 * 1024);
                return new Box<BveTextFile> { Value = t == null ? null : new BveTextFile { EncodingName = t.EncodingName, HeaderType = t.HeaderType, HeaderVersion = t.HeaderVersion } };
            }).Value;
            if (h == null) return;
            node.EncodingName = h.EncodingName;
            node.HeaderType = h.HeaderType;
            node.HeaderVersion = h.HeaderVersion;
        }

        private void ParseReferences(RefNode node, BveTextLines text, int depth)
        {
            string baseDir = Path.GetDirectoryName(node.FullPath);
            // プラグイン設定から参照されるファイルは、プラグインDLLのフォルダ基準でも探す
            string pluginDir = null;
            var plugin = node.NearestPluginAncestor();
            if (plugin != null) pluginDir = Path.GetDirectoryName(plugin.FullPath);

            if (node.Parent != null && PluginOrganizerConfigName(node.Parent.FullPath) != null)
            {
                ParseOrganizerInstructions(node, text, baseDir, pluginDir, depth);
                return;
            }
            if (node.Parent != null && PluginConverterConfigName(node.Parent.FullPath) != null)
            {
                ParsePluginConverterXml(node, text, depth);
                return;
            }

            string ext = Path.GetExtension(node.FullPath);
            if (ext.Equals(".xml", StringComparison.OrdinalIgnoreCase))
            {
                ParseXmlReferences(node, text, baseDir, pluginDir, depth);
                return;
            }
            bool yaml =ext.Equals(".yml", StringComparison.OrdinalIgnoreCase) || ext.Equals(".yaml", StringComparison.OrdinalIgnoreCase);

            string section = null;
            int i = -1;
            foreach (string curLine in text.Lines)
            {
                i++;
                if ((i & 4095) == 0) Token.ThrowIfCancellationRequested();
                if (i == 0 && text.FirstLineIsHeader) continue;
                string line = (yaml ? StripYamlComment(curLine) : StripComment(curLine)).Trim();
                if (line.Length == 0) continue;

                string key = null;
                string value = line;
                if (yaml)
                {
                    // YAML: 「- 」(リストの要素)を外し、「キー: 値」に分ける。
                    // 「C:\～」のドライブ指定と区別するため、区切りは後ろに空白か行末が続く「:」だけ。
                    if (line == "---" || line == "...") continue;
                    value = line.TrimStart('-', ' ', '\t');
                    int colon = FindYamlColon(value);
                    if (colon >= 0)
                    {
                        key = value.Substring(0, colon).Trim().Trim('"', '\'');
                        value = value.Substring(colon + 1).Trim();
                        if (value.Length == 0)
                        {
                            // 値の無いキー(「Plugins:」など)は、以降の行のまとまりとしてセクション扱い
                            section = key;
                            continue;
                        }
                    }
                }
                else
                {
                    if (line[0] == '[')
                    {
                        int close = line.IndexOf(']');
                        section = close > 0 ? line.Substring(1, close - 1).Trim() : line.Substring(1).Trim();
                        continue;
                    }
                    int eq = line.IndexOf('=');
                    if (eq >= 0)
                    {
                        key = line.Substring(0, eq).Trim();
                        value = line.Substring(eq + 1).Trim();
                    }
                }

                if (node.Kind == FileKind.Scenario && !IsPathKey(FileKind.Scenario, key))
                    continue; // タイトル・作者などは参照ではない

                bool pathKey = IsPathKey(node.Kind, key);
                foreach (string token in SplitTokens(value, node.Kind == FileKind.Scenario))
                {
                    if (!pathKey && !LooksLikePath(token))
                    {
                        // プラグイン設定の「..\IC」のようなフォルダ指定
                        if (node.Kind == FileKind.PluginConfig && LooksLikeFolder(token))
                        {
                            Record(true, token, key, section, i + 1, false);
                            AddFolderReference(node, token, key, section, i + 1, baseDir, pluginDir, depth);
                        }
                        // RealAnalogGaugeの「Gauge0 = SPD」のように拡張子なしで書かれたファイル名
                        // (同じフォルダに「SPD.ini」「SPD.csv」などが実在するときだけ参照とみなす)
                        else if (node.Kind == FileKind.PluginConfig && BareNameRegex.IsMatch(token) && !token.All(char.IsDigit))
                            foreach (var ext2 in PluginConfigExts.OrderBy(x => x))
                                if (File.Exists(Path.Combine(baseDir, token + ext2)))
                                {
                                    Record(false, token + ext2, key, section, i + 1, false);
                                    AddReference(node, token + ext2, key, section, i + 1, baseDir, pluginDir, false, depth);
                                }
                        continue;
                    }
                    Record(false, token, key, section, i + 1, pathKey);
                    AddReference(node, token, key, section, i + 1, baseDir, pluginDir, pathKey, depth);
                }
            }
        }

        // XML の属性「名前="値"」と、要素の中身「<名前>値</名前>」
        private static readonly Regex XmlAttrRegex = new Regex(@"(?<name>[A-Za-z_][\w:.\-]*)\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)')", RegexOptions.Compiled);
        private static readonly Regex XmlTextRegex = new Regex(@"<(?<name>[A-Za-z_][\w:.\-]*)[^<>]*>(?<v>[^<>]+)</\k<name>\s*>", RegexOptions.Compiled);

        /// <summary>
        /// プラグインの設定などの XML を読む。属性の値と要素の中身のうち、ファイル名らしいもの(拡張子付き)を参照とする。
        /// 例: BveEX の VehicleStructure.Config.xml の &lt;Structure Model="815oi\N0_McR.x" … /&gt;(車体の .x)。
        /// 「;」「#」はコメントにしない(XML の中では文字参照「&amp;amp;」などに出てくるため)。&lt;!-- --&gt; は読み飛ばす。
        /// </summary>
        private void ParseXmlReferences(RefNode node, BveTextLines text, string baseDir, string pluginDir, int depth)
        {
            bool inComment = false;
            int i = -1;
            foreach (string curLine in text.Lines)
            {
                i++;
                if ((i & 4095) == 0) Token.ThrowIfCancellationRequested();
                // コメントを外す(行をまたぐものも)
                var sb = new System.Text.StringBuilder();
                int p = 0;
                while (p < curLine.Length)
                {
                    if (inComment)
                    {
                        int end = curLine.IndexOf("-->", p, StringComparison.Ordinal);
                        if (end < 0) { p = curLine.Length; break; }
                        inComment = false; p = end + 3;
                    }
                    else
                    {
                        int st = curLine.IndexOf("<!--", p, StringComparison.Ordinal);
                        if (st < 0) { sb.Append(curLine, p, curLine.Length - p); break; }
                        sb.Append(curLine, p, st - p);
                        inComment = true; p = st + 4;
                    }
                }
                string line = sb.ToString();
                if (line.IndexOf('=') < 0 && line.IndexOf("</", StringComparison.Ordinal) < 0) continue;
                var values = new List<(string name, string v)>();
                foreach (Match m in XmlAttrRegex.Matches(line)) values.Add((m.Groups["name"].Value, m.Groups["v"].Value));
                foreach (Match m in XmlTextRegex.Matches(line)) values.Add((m.Groups["name"].Value, m.Groups["v"].Value));
                foreach (var (name, v) in values)
                {
                    if (name.StartsWith("xmlns", StringComparison.OrdinalIgnoreCase) || name.Equals("version", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("encoding", StringComparison.OrdinalIgnoreCase)) continue;
                    string value = System.Net.WebUtility.HtmlDecode(v);
                    foreach (string token in SplitTokens(value, false))
                    {
                        if (!LooksLikePath(token)) continue;
                        Record(false, token, name, null, i + 1, false);
                        DropIfMissing(node, AddReference(node, token, name, null, i + 1, baseDir, pluginDir, false, depth));
                    }
                }
            }
        }

        /// <summary>
        /// XML から拾った名前で、ファイルが見つからないものは参照に入れない。プラグインの XML の値はファイルの場所とは限らない
        /// (プラグインの設定には、運転台の部品を画像の名前で見分けるための値もある)。
        /// </summary>
        private static void DropIfMissing(RefNode parent, RefNode child)
        {
            if (child != null && !child.Exists) parent.Children.Remove(child);
        }

        /// <summary>
        /// いちばん近い車両の、車両ファイルのフォルダ・車両フォルダ(VehicleRoot。調べ終わるまでは決まっていない)・
        /// 車両ファイルの 1 つ上のフォルダ(車両ファイルが車両フォルダの中のサブフォルダにある車両)。車両の下でなければ空。
        /// </summary>
        private static IEnumerable<string> VehicleDirs(RefNode node)
        {
            for (var p = node; p != null; p = p.Parent)
            {
                if (p.Kind != FileKind.Vehicle) continue;
                string d = Path.GetDirectoryName(p.FullPath);
                var dirs = new List<string> { d };
                if (p.VehicleRoot != null) dirs.Add(p.VehicleRoot);
                string up = Path.GetDirectoryName(d);
                if (up != null) dirs.Add(up);
                return dirs.Distinct(StringComparer.OrdinalIgnoreCase);
            }
            return Enumerable.Empty<string>();
        }

        /// <summary>参照を1つ子に付けて展開する。付けた子を返す(付けなかったらnull)。</summary>
        private RefNode AddReference(RefNode parent, string raw, string key, string section, int line,
                                  string baseDir, string pluginDir, bool pathKey, int depth)
        {
            string resolved = Resolve(raw, baseDir);
            if (resolved == null)
            {
                // パス専用キーの値が不正なら、黙って捨てずにエラーとして載せる
                if (pathKey)
                {
                    var bad = parent.AddChild(new RefNode
                    {
                        FullPath = raw, RawValue = raw, Key = key, Section = section, Line = line,
                        Kind = FileKind.Unknown, Exists = false,
                    });
                    bad.Warnings.Add("パスとして使えない文字が含まれています");
                    return bad;
                }
                return null;
            }
            bool exists = File.Exists(resolved);
            if (!exists && pluginDir != null && !string.Equals(pluginDir, baseDir, StringComparison.OrdinalIgnoreCase))
            {
                string alt = Resolve(raw, pluginDir);
                if (alt != null && File.Exists(alt)) { resolved = alt; exists = true; }
            }
            // プラグインの設定に書かれたパスは、車両のフォルダからのこともある
            // (プラグインの Config.xml に書かれた画像は車両のフォルダから)
            if (!exists && parent.Kind == FileKind.PluginConfig)
            {
                foreach (var vdir in VehicleDirs(parent))
                {
                    string alt = Resolve(raw, vdir);
                    if (alt != null && File.Exists(alt)) { resolved = alt; exists = true; break; }
                }
            }
            if (!exists)
            {
                if (Directory.Exists(resolved)) return null; // フォルダの指定は対象外
                // パス専用キー以外は、既知の拡張子のときだけ「見つからない」として載せる
                if (!pathKey && !KnownFileExts.Contains(Path.GetExtension(resolved))) return null;
            }

            var child = new RefNode
            {
                FullPath = resolved,
                RawValue = raw,
                Key = key,
                Section = section,
                Line = line,
                Exists = exists,
            };
            child.Kind = Kind(resolved, key, parent.Kind);
            if (!exists) child.Warnings.Add("ファイルが見つかりません");
            if (exists) explicitRefs.Add(resolved);

            if (child.Kind == FileKind.AtsPlugin)
            {
                string k = key?.Trim().ToLowerInvariant();
                if (parent.Kind == FileKind.Vehicle)
                    child.ExpectedArch = k == "ats64" ? "x64" : "x86"; // Ats(BVE5)とAts32は32bit
                else
                    child.ExpectedArch = parent.NearestPluginAncestor()?.ExpectedArch ?? parent.ExpectedArch;
            }

            parent.AddChild(child);
            Expand(child, depth + 1);
            return child;
        }

        /// <summary>
        /// PluginOrganizerのInstructions.yml / Instructions64.yml を読む。命令の書き方は2通りある。
        ///   v1.0:  - run Staf.dll
        ///   v1.1:  - cmd:
        ///            - run
        ///            - Staf.dll
        /// 「run」の引数は子プラグインのDLL、「copy」の1つ目の引数はコピー元(フォルダかファイル)として扱う。
        /// 「copy」のコピー先は実行時に作られることがあるので、存在確認はしない。
        /// </summary>
        private void ParseOrganizerInstructions(RefNode node, BveTextLines text, string baseDir, string pluginDir, int depth)
        {
            var commands = new List<List<(string arg, int line)>>();
            var sections = new List<string>();
            List<(string arg, int line)> current = null;
            int currentIndent = -1;
            string section = null;

            int i = -1;
            foreach (string curLine in text.Lines)
            {
                i++;

                if ((i & 4095) == 0) Token.ThrowIfCancellationRequested();
                string raw = StripYamlComment(curLine);
                string t = raw.Trim();
                if (t.Length == 0) continue;
                int indent = raw.Length - raw.TrimStart().Length;

                if (t.StartsWith("- ") || t == "-")
                {
                    string item = t.Substring(1).Trim();
                    // 「- cmd:」の下に並ぶ引数
                    if (current != null && indent > currentIndent)
                    {
                        current.Add((Unquote(item), i + 1));
                        continue;
                    }
                    current = null;
                    if (item == "cmd:")
                    {
                        current = new List<(string, int)>();
                        currentIndent = indent;
                        commands.Add(current);
                        sections.Add(section);
                        continue;
                    }
                    if (FindYamlColon(item) >= 0) continue; // 「- prio: 0」などの設定値

                    // v1.0形式: 「- run パス」
                    int sp = item.IndexOfAny(new[] { ' ', '\t' });
                    var cmd = new List<(string, int)>();
                    if (sp > 0)
                    {
                        cmd.Add((item.Substring(0, sp), i + 1));
                        string rest = item.Substring(sp + 1).Trim();
                        // copyは「コピー元 コピー先」の2つ。パスに空白が無い前提で分ける
                        if (item.StartsWith("copy", StringComparison.OrdinalIgnoreCase))
                            foreach (var a in rest.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                                cmd.Add((Unquote(a), i + 1));
                        else
                            cmd.Add((Unquote(rest), i + 1));
                    }
                    else
                    {
                        cmd.Add((item, i + 1));
                    }
                    commands.Add(cmd);
                    sections.Add(section);
                    continue;
                }

                current = null;
                // 「init:」「exec:」など値の無いキーを、ツリーでまとめるセクション名にする
                int colon = FindYamlColon(t);
                if (colon >= 0 && colon == t.Length - 1) section = t.Substring(0, colon).Trim();
            }

            for (int c = 0; c < commands.Count; c++)
            {
                var cmd = commands[c];
                if (cmd.Count < 2) continue;
                string verb = cmd[0].arg.ToLowerInvariant();
                string sec = sections[c];
                if (verb == "run")
                {
                    AddReference(node, cmd[1].arg, "run", sec, cmd[1].line, baseDir, pluginDir, true, depth);
                }
                else if (verb == "copy")
                {
                    var (src, line) = cmd[1];
                    string dir = Resolve(src, baseDir);
                    if (dir != null && Directory.Exists(dir))
                        AddFolderReference(node, src, "copy", sec, line, baseDir, pluginDir, depth);
                    else
                        AddReference(node, src, "copy", sec, line, baseDir, pluginDir, true, depth);
                }
                else
                {
                    foreach (var (arg, line) in cmd.Skip(1))
                        if (LooksLikePath(arg))
                            AddReference(node, arg, cmd[0].arg, sec, line, baseDir, pluginDir, false, depth);
                }
            }
        }

        private static string Unquote(string s)
        {
            s = s.Trim();
            if (s.Length >= 2 && (s[0] == '"' || s[0] == '\'') && s[s.Length - 1] == s[0]) s = s.Substring(1, s.Length - 2);
            return s;
        }

        /// <summary>フォルダの指定: 実在するときだけ、中のファイルを子として付ける。</summary>
        private void AddFolderReference(RefNode parent, string raw, string key, string section, int line,
                                        string baseDir, string pluginDir, int depth)
        {
            string dir = Resolve(raw, baseDir);
            if (dir == null || !Directory.Exists(dir))
            {
                dir = pluginDir != null ? Resolve(raw, pluginDir) : null;
                if (dir == null || !Directory.Exists(dir)) return;
            }
            var folder = parent.AddChild(new RefNode
            {
                FullPath = dir, RawValue = raw, Key = key, Section = section, Line = line,
                Kind = FileKind.Folder, Exists = true,
            });
            // フォルダの中身は一覧として並べるだけで、中身の解析(参照たどり)はしない。
            // KTY_libのNOTICE.txtのような説明書きは一覧にも出さない
            foreach (var f in FileWalker.Safe(() => Directory.EnumerateFiles(dir)).Where(x => !DocFileRegex.IsMatch(Path.GetFileName(x)))
                                   .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Take(500))
            {
                var kind = Kind(f, null, FileKind.Unknown);
                folder.AddChild(new RefNode
                {
                    FullPath = f, RawValue = Path.GetFileName(f), Exists = true,
                    // フォルダ内のDLLは補助ライブラリのこともあるので、ATSプラグインとしての検査はしない
                    Kind = kind == FileKind.AtsPlugin ? FileKind.Library : kind,
                    Arch = kind == FileKind.AtsPlugin || kind == FileKind.Library ? Pe(f).Arch : null,
                });
                explicitRefs.Add(f);
            }
        }

        /// <summary>BVE の形式(BveTs のヘッダー)のファイルか(セッションに覚える)。</summary>
        private bool IsBveTsFile(string f)
            => S.Get("bvets", f, () => new Box<bool> { Value = BveText.ReadHeaderOnly(f)?.IsBveTs == true }).Value;

        /// <summary>DLL: PE情報を調べ、ATSプラグインなら同じフォルダの設定ファイルも子に付ける。</summary>
        private void ExpandDll(RefNode node, int depth)
        {
            var pe = Pe(node.FullPath);
            if (pe.Error != null)
            {
                node.Warnings.Add("DLLを解析できません: " + pe.Error);
                return;
            }
            node.Arch = pe.Arch;
            if (node.Kind == FileKind.AtsPlugin)
            {
                if (node.ExpectedArch != null && pe.Arch != node.ExpectedArch)
                    node.Warnings.Add($"{node.ExpectedArch}用の指定ですが、DLLは {pe.Arch} です");
                var missing = PeInfo.AtsFunctions.Where(f => !pe.Exports.Contains(f)).ToList();
                if (missing.Count == PeInfo.AtsFunctions.Length)
                    node.Warnings.Add("ATSプラグインの関数がエクスポートされていません(DllExportの処理に失敗している可能性)");
                // Load・Disposeが無い配布プラグイン(ATS-N.dll等)も実際に動いているので、
                // 警告するのはBVEが必ず呼ぶGetPluginVersion・Elapseが無いときだけにする
                // (個々の関数の有無はプレビュー欄に✓/✗で出る)
                else
                {
                    var required = missing.Where(f => f == "Elapse" || f == "GetPluginVersion").ToList();
                    if (required.Count > 0)
                    {
                        var others = missing.Except(required).ToList();
                        node.Warnings.Add("必須の関数がエクスポートされていません: " + string.Join(", ", required)
                                          + (others.Count > 0 ? "(ほかに無いもの: " + string.Join(", ", others) + ")" : ""));
                    }
                }
            }
            else if (node.Kind != FileKind.AtsExPlugin)
            {
                return; // ただのライブラリは設定ファイルを探さない
            }
            // AtsEXプラグインは.NETのDLLなので、ATSプラグインの関数の検査はしない(設定ファイルは下で探す)

            if (AlreadyExpanded(node)) return;

            // AtsEXの入口(AtsEx.Caller.x86.dll等)は、読むファイルが決まっているのでそれだけを付ける
            if (node.Kind == FileKind.AtsPlugin && IsAtsExCaller(node.FullPath))
            {
                AttachAtsExCaller(node, depth);
                return;
            }

            // PluginOrganizer・PluginConverterは読み込む設定ファイルが決まっているので、それだけを付ける
            // (同じフォルダの他のファイルは推定しない)
            //   PluginOrganizer.dll → Instructions.yml、PluginOrganizer64.dll → Instructions64.yml
            //   PluginConverter.dll → PluginConverter.xml、PluginConverter_A0.dll → PluginConverter_A0.xml
            bool organizer = PluginOrganizerConfigName(node.FullPath) != null;
            string fixedConfig = organizer ? OrganizerInstructionFile(node.FullPath) : PluginConverterConfigName(node.FullPath);
            if (fixedConfig != null)
            {
                string cfg = Path.Combine(Path.GetDirectoryName(node.FullPath), fixedConfig);
                var child = new RefNode
                {
                    FullPath = cfg,
                    RawValue = fixedConfig,
                    Exists = File.Exists(cfg),
                    Kind = FileKind.PluginConfig,
                    ExpectedArch = node.ExpectedArch,
                    Note = organizer ? "PluginOrganizerの設定" : "PluginConverterの設定",
                };
                if (!child.Exists) child.Warnings.Add("ファイルが見つかりません");
                else explicitRefs.Add(cfg);
                node.AddChild(child);
                Expand(child, depth + 1);
                if (organizer) AttachPluginParameters(node);
                return;
            }

            string dir = Path.GetDirectoryName(node.FullPath);
            // 同じフォルダのファイルのうち、設定ファイルの候補(設定ファイルの拡張子か detailmodules.txt)だけを覚える
            // (DLL のフォルダに大量のファイルがあっても、全部の名前を配列にしない)
            var files = FileWalker.Safe(() => Directory.EnumerateFiles(dir))
                .Where(f => PluginConfigExts.Contains(Path.GetExtension(f))
                         || Path.GetFileName(f).Equals("detailmodules.txt", StringComparison.OrdinalIgnoreCase))
                .ToList();

            // DetailManager(とMultiplexer)はdetailmodules.txtを読む
            string dllBase = Path.GetFileNameWithoutExtension(node.FullPath);
            bool readsDetailModules =
                dllBase.IndexOf("DetailManager", StringComparison.OrdinalIgnoreCase) >= 0 ||
                dllBase.IndexOf("Multiplexer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                node.Parent?.Kind == FileKind.Vehicle;

            // 設定ファイルは名前がDLLと対応するものだけ(AAA*.dll → AAA.ini など)。
            // ini等を先に処理し、そこから参照されたcsv等は推定ノードとして二重に出さない
            var configs = SelectConfigFiles(dllBase, files.Where(f => PluginConfigExts.Contains(Path.GetExtension(f))));
            var siblings = files
                .Where(f => readsDetailModules && Path.GetFileName(f).Equals("detailmodules.txt", StringComparison.OrdinalIgnoreCase))
                .Concat(configs)
                // *.ini は名前が DLL と対応していなくても、たいていはそのフォルダのプラグインの設定ファイル
                .Concat(files.Where(IsFolderSettingsIni))
                // BveEX・AtsEX のプラグインは「Config.xml」のように DLL と名前の違う XML を読むことがある。
                // 同じフォルダの *.xml を設定ファイルとする(プラグインの一覧そのものは除く)
                .Concat(node.Kind == FileKind.AtsExPlugin
                    ? files.Where(f => Path.GetExtension(f).Equals(".xml", StringComparison.OrdinalIgnoreCase)
                                       && Path.GetFileName(f).IndexOf("PluginUsing", StringComparison.OrdinalIgnoreCase) < 0)
                    : Enumerable.Empty<string>())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(f => !DocFileRegex.IsMatch(Path.GetFileName(f)))
                // 車両フォルダ直下にDLLを置いた場合、隣の車両ファイル等(BveTs形式)はプラグインの設定ではない
                .Where(f => !IsBveTsFile(f))
                .OrderBy(f => Path.GetFileName(f).Equals("detailmodules.txt", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(f => Path.GetExtension(f).Equals(".csv", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (string f in siblings)
            {
                // ini等から明示的に参照されているファイルは、そちらで表示されるので推定には出さない
                if (explicitRefs.Contains(f)) continue;

                var child = new RefNode
                {
                    FullPath = f,
                    RawValue = Path.GetFileName(f),
                    Exists = true,
                    Inferred = true,
                    ExpectedArch = node.ExpectedArch,
                };
                child.Kind = Kind(f, null, FileKind.AtsPlugin);
                node.AddChild(child);
                Expand(child, depth + 1);
            }
        }

        // ------------------------------------------------------------------
        // 文字列処理
        // ------------------------------------------------------------------

        private static string StripComment(string line)
        {
            int cut = line.Length;
            int a = line.IndexOf(';'); if (a >= 0 && a < cut) cut = a;
            int b = line.IndexOf('#'); if (b >= 0 && b < cut) cut = b;
            int c = line.IndexOf("//", StringComparison.Ordinal);
            // "http://" のようなURL中の「//」はコメントではない
            if (c >= 0 && c < cut && !(c > 0 && line[c - 1] == ':')) cut = c;
            return line.Substring(0, cut);
        }

        private static IEnumerable<string> SplitTokens(string value, bool scenario)
        {
            foreach (string part in value.Split('|', ','))
            {
                string t = part.Trim().Trim('"', '\'').Trim();
                if (scenario)
                {
                    // シナリオの「ファイル名 * 重み」の重みを外す
                    int star = t.LastIndexOf('*');
                    if (star > 0) t = t.Substring(0, star).Trim();
                }
                if (t.Length > 0) yield return t;
            }
        }

        private static bool LooksLikePath(string token)
        {
            if (token.Length < 3 || token.Length > 260) return false;
            if (token.Contains("://")) return false;
            if (!ExtRegex.IsMatch(token)) return false;
            // "1.5e" のような数値は除外
            return !double.TryParse(token, out _);
        }

        /// <summary>
        /// 「*.ini」か(Windows がフォルダの表示用に作る desktop.ini は除く)。
        /// DLL と同じフォルダにあれば、名前が DLL と対応していなくても、そのフォルダのプラグインの設定ファイルとみなす
        /// (ats.ini・config.ini・PluginConfig.ini など、名前の付け方はプラグインごとにさまざまなため)。
        /// </summary>
        internal static bool IsFolderSettingsIni(string path)
        {
            string name = Path.GetFileName(path);
            return name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// DLLと名前が対応する設定ファイルを選ぶ。
        ///  - 同じ名前:           KTY_HOSO.dll      → KTY_HOSO.ini
        ///  - ビット数表記を除いた名前: KTY_HOSO64.dll    → KTY_HOSO.ini
        ///  - DLL名の先頭部分:     ConstSpdCtrl.dll  → ConstSpd.ini(AAA*.dll → AAA.ini。3文字以上)
        ///  - 「DLL名_～」:        KTY_HOSO.dll      → KTY_HOSO_Effects.ini
        /// DLL名そのままの設定ファイルがあるときは、それより短い名前のもの(別のビット数用など)は付けない
        /// (keisei_x64.dll には keisei_x64.txt だけを付け、keisei.txt は付けない)。
        /// 「DLL名_x64」のような別のビット数用の設定ファイルも付けない。
        /// </summary>
        internal static List<string> SelectConfigFiles(string dllBase, IEnumerable<string> candidates)
        {
            string core = ArchSuffixRegex.Replace(dllBase, "");
            if (core.Length == 0) core = dllBase;

            var exact = new List<string>();
            var shorter = new List<string>();
            var companions = new List<string>();
            foreach (var f in candidates)
            {
                string cb = Path.GetFileNameWithoutExtension(f);
                if (cb.Equals(dllBase, StringComparison.OrdinalIgnoreCase))
                    exact.Add(f);
                else if (cb.Equals(core, StringComparison.OrdinalIgnoreCase) ||
                         (cb.Length >= 3 && dllBase.StartsWith(cb, StringComparison.OrdinalIgnoreCase)))
                    shorter.Add(f);
                else if (cb.Length > core.Length + 1 &&
                         cb.StartsWith(core, StringComparison.OrdinalIgnoreCase) &&
                         (cb[core.Length] == '_' || cb[core.Length] == '-' || cb[core.Length] == '.') &&
                         !ArchOnlyRegex.IsMatch(cb.Substring(core.Length + 1)))
                    companions.Add(f);
            }
            var result = new List<string>(exact);
            if (exact.Count == 0) result.AddRange(shorter);
            result.AddRange(companions);
            return result;
        }

        // ------------------------------------------------------------------
        // 路線(マップ)
        // ------------------------------------------------------------------

        // マップから他のファイルを読むのは次の文だけ。マップ構文を全部解析するのは重いので、この文だけを拾う。
        //   include 式;  Structure.Load(式);  Signal.Load(式);  Sound.Load(式);  Sound3D.Load(式);  Station.Load(式);
        //   Train.Add(キー, 式, …);  Train[キー].Load(式, …);
        // 文は「;」(引用符の外)で区切る(1つの文が複数行に分かれていてもよい)。
        // 式は「'文字列'」「$変数」とそれを「+」でつないだもの。乱数(rand)などで実行時に決まる部分は「*」とみなし、
        // 当てはまる実在のファイルを参照として拾う(他列車のファイル名を乱数で選ぶ路線が多いため)。
        private static readonly Regex MapIncludeStmtRegex = new Regex(@"^include\b(?<e>.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex MapLoadStmtRegex = new Regex(
            @"^(?<obj>structure|signal|sound3d|sound|station)\s*\.\s*load\s*\(", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex MapTrainAddStmtRegex = new Regex(@"^train\s*\.\s*add\s*\(", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex MapTrainLoadStmtRegex = new Regex(
            @"^train\s*\[(?<key>[^\]]*)\]\s*\.\s*load\s*\(", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        // BveEX(2.0 以降)のマッププラグインの一覧「BveEx.MapPlugin.Load('MapPluginUsing.xml');」(他の作者の路線で確認)
        private static readonly Regex MapPluginLoadStmtRegex = new Regex(
            @"^(?<ns>bveex|atsex)\s*\.\s*mapplugin\s*\.\s*load\s*\(", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        // 変数への代入「$名前 = 式」(「==」は比較なので除く)。名前は数字で始まってもよい(「$3913A」のように列車番号を使う路線がある)
        private static readonly Regex MapVarAssignStmtRegex = new Regex(
            @"^\$(?<name>[A-Za-z0-9_]+)\s*=(?!=)(?<expr>.*)$", RegexOptions.Singleline | RegexOptions.Compiled);
        // AtsEX(BveEX)の特別なinclude「<AtsEx::MapPluginUsing>パス」
        private static readonly Regex MapSpecialIncludeRegex = new Regex(
            @"^\s*<(?<ns>[A-Za-z]+)::(?<cmd>[A-Za-z]+)>(?<rest>.*)$", RegexOptions.Compiled);
        private static readonly Regex MapVarRefRegex = new Regex(@"^\$[A-Za-z0-9_]+$", RegexOptions.Compiled);

        /// <summary>式から推定したパスで、ワイルドカードに当てはまるファイルを拾う最大数(1つの式あたり)。</summary>
        private const int MaxPatternMatches = 200;

        /// <summary>
        /// マップの変数の値(「$a = 'Train\x.txt';」など)。値の一部が実行時に決まるものは、その部分を「*」にして持つ。
        /// include で読まれる順に代入されていくので、路線全体で1つの辞書を使う(BVEの変数も路線全体で共通)。
        /// 文字列の部分が1つも無い式が代入された変数は消す。
        /// </summary>
        private readonly Dictionary<string, MapValue> mapVars = new Dictionary<string, MapValue>(StringComparer.OrdinalIgnoreCase);

        /// <summary>マップの式の値。Pattern なら Text の「*」は実行時に決まる部分。</summary>
        internal struct MapValue
        {
            public string Text;
            public bool Pattern;
        }

        private static readonly Dictionary<string, string> MapLoadKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["structure"] = "Structure.Load", ["signal"] = "Signal.Load", ["sound"] = "Sound.Load",
            ["sound3d"] = "Sound3D.Load", ["station"] = "Station.Load",
        };

        /// <summary>
        /// マップファイルを読む。include・Structure.Load 等・Train.Add・Train[].Load の文だけを拾う。
        /// パスは、include されたファイルの中でも**最上位のマップファイル(シナリオの Route)のフォルダ基準**
        /// (実データで確認: 内房線の Maps\3793F\AddTrain_0.txt に書かれた 'AddTrain_Formation\～' は
        /// Maps\AddTrain_Formation にある。大和路線も同様)。
        /// </summary>
        private void ParseMap(RefNode node, BveTextLines text, int depth)
        {
            var top = node;
            while (top.Parent != null && top.Parent.Kind == FileKind.Route) top = top.Parent;
            string baseDir = Path.GetDirectoryName(top.FullPath);
            int unresolved = 0, guessed = 0, count = 0, truncatedExprs = 0;

            void Add(string expr, string key, int lineNo)
            {
                var v = EvalMapExpr(expr, mapVars);
                if (v == null) { unresolved++; return; }
                string path = v.Value.Text;
                if (key == "include")
                {
                    // AtsEXのマッププラグイン用の特別なinclude
                    //   '[[AtsEx::NOMPI]] メッセージ'            → AtsEXが無いときに出す表示。ファイルではない
                    //   '<AtsEx::MapPluginUsing>..\Plugins.xml'  → マッププラグインの一覧
                    if (path.StartsWith("[[")) return;
                    var tag = MapSpecialIncludeRegex.Match(path);
                    if (tag.Success)
                    {
                        if (!v.Value.Pattern && tag.Groups["cmd"].Value.Equals("MapPluginUsing", StringComparison.OrdinalIgnoreCase))
                            AddReference(node, tag.Groups["rest"].Value.Trim(), "<" + tag.Groups["ns"].Value + "::MapPluginUsing>",
                                         null, lineNo, baseDir, null, true, depth);
                        return; // それ以外の特別なincludeは対象外
                    }
                }
                if (!v.Value.Pattern)
                {
                    AddReference(node, path, key, null, lineNo, baseDir, null, true, depth);
                    return;
                }
                // 実行時に決まる部分を含む式: 当てはまる実在のファイルを拾う
                var matches = MatchPattern(baseDir, path, MaxPatternMatches, out bool cut);
                if (matches.Count == 0) { unresolved++; return; }
                if (cut) truncatedExprs++;
                foreach (var rel in matches)
                {
                    var child = AddReference(node, rel, key, null, lineNo, baseDir, null, true, depth);
                    if (child != null) child.Note = "式から推定: " + OneLine(expr);
                    guessed++;
                }
            }

            foreach (var (stmt, lineNo) in MapStatements(text.Lines, text.FirstLineIsHeader))
            {
                if ((++count & 1023) == 0) Token.ThrowIfCancellationRequested();
                Match m;
                if ((m = MapVarAssignStmtRegex.Match(stmt)).Success)
                {
                    var v = EvalMapExpr(m.Groups["expr"].Value, mapVars);
                    if (v != null) mapVars[m.Groups["name"].Value] = v.Value;
                    else mapVars.Remove(m.Groups["name"].Value);
                    continue;
                }
                if ((m = MapIncludeStmtRegex.Match(stmt)).Success)
                {
                    Add(m.Groups["e"].Value, "include", lineNo);
                    continue;
                }
                if ((m = MapLoadStmtRegex.Match(stmt)).Success)
                {
                    var args = SplitMapArgs(stmt.Substring(m.Length));
                    if (args.Count >= 1) Add(args[0], MapLoadKeys[m.Groups["obj"].Value], lineNo);
                    continue;
                }
                if ((m = MapPluginLoadStmtRegex.Match(stmt)).Success)
                {
                    // キーを「<BveEx::MapPluginUsing>」にすると、種類の判定(DetectKind)でマッププラグインの一覧になる
                    var args = SplitMapArgs(stmt.Substring(m.Length));
                    if (args.Count >= 1) Add(args[0], "<BveEx::MapPluginUsing>", lineNo);
                    continue;
                }
                if ((m = MapTrainAddStmtRegex.Match(stmt)).Success)
                {
                    var args = SplitMapArgs(stmt.Substring(m.Length));
                    if (args.Count >= 2) Add(args[1], "Train.Add(" + args[0].Trim() + ")", lineNo);
                    continue;
                }
                if ((m = MapTrainLoadStmtRegex.Match(stmt)).Success)
                {
                    var args = SplitMapArgs(stmt.Substring(m.Length));
                    if (args.Count >= 1) Add(args[0], "Train[" + m.Groups["key"].Value.Trim() + "].Load", lineNo);
                }
            }
            var notes = new List<string>();
            if (guessed > 0) notes.Add($"式から推定したファイル {guessed} 件");
            if (unresolved > 0) notes.Add($"値が決まらない参照 {unresolved} 件は未確認");
            if (truncatedExprs > 0) notes.Add($"当てはまるファイルが多い式 {truncatedExprs} 件は {MaxPatternMatches} 個で打ち切り");
            if (notes.Count > 0) node.Note = string.Join("、", notes);
        }

        private static string OneLine(string s) => Regex.Replace(s.Trim(), @"\s+", " ");

        /// <summary>
        /// マップを文に分ける(引用符の外の「;」で区切る。「#」「//」から行末まではコメント)。
        /// ファイルを読む文には必ず引用符か変数があるので、どちらも無い文(距離程だけの文など)は返さない。
        /// 返す文は前後の空白を除いたもの、行番号は文の始まりの行(1始まり)。
        /// </summary>
        internal static IEnumerable<(string stmt, int line)> MapStatements(IEnumerable<string> lines, bool firstLineIsHeader)
        {
            var sb = new System.Text.StringBuilder();
            bool inQuote = false, interesting = false;
            int startLine = 0;
            int i = -1;
            foreach (string curLine in lines)
            {
                i++;
                if (i == 0 && firstLineIsHeader) continue;
                string line = curLine;
                for (int c = 0; c < line.Length; c++)
                {
                    char ch = line[c];
                    if (!inQuote)
                    {
                        if (ch == '#' || (ch == '/' && c + 1 < line.Length && line[c + 1] == '/')) break; // 行末までコメント
                        if (ch == ';')
                        {
                            if (interesting) yield return (sb.ToString().Trim(), startLine);
                            sb.Clear(); interesting = false; startLine = 0;
                            continue;
                        }
                    }
                    if (ch == '\'') { inQuote = !inQuote; interesting = true; }
                    else if (ch == '$') interesting = true;
                    if (startLine == 0 && !char.IsWhiteSpace(ch)) startLine = i + 1;
                    sb.Append(ch);
                }
                // 引用符が行をまたぐことは無いので、行末で閉じる(閉じ忘れで以降が全部文字列になるのを防ぐ)
                inQuote = false;
                if (sb.Length > 0) sb.Append(' ');
            }
            if (interesting) yield return (sb.ToString().Trim(), startLine);
        }

        /// <summary>「(」の後ろから、対応する「)」までの引数を、トップレベルの「,」で分ける。</summary>
        internal static List<string> SplitMapArgs(string s)
        {
            var args = new List<string>();
            var cur = new System.Text.StringBuilder();
            int nest = 0;
            bool inQuote = false;
            foreach (char ch in s)
            {
                if (ch == '\'') inQuote = !inQuote;
                if (!inQuote)
                {
                    if (ch == '(' || ch == '[') nest++;
                    else if (ch == ')' || ch == ']')
                    {
                        if (nest == 0) { args.Add(cur.ToString()); return args; }
                        nest--;
                    }
                    else if (ch == ',' && nest == 0) { args.Add(cur.ToString()); cur.Clear(); continue; }
                }
                cur.Append(ch);
            }
            if (cur.ToString().Trim().Length > 0) args.Add(cur.ToString());
            return args;
        }

        /// <summary>
        /// マップの式(「'a' + $b + rand(3) + '.txt'」など)の値。「+」でつないだ項のうち、文字列と値の分かる変数・数は
        /// そのままつなぎ、それ以外(関数・値の決まらない変数)は「*」にする。文字列の部分が1つも無ければnull。
        /// </summary>
        internal static MapValue? EvalMapExpr(string expr, IDictionary<string, MapValue> vars)
        {
            var terms = new List<string>();
            var cur = new System.Text.StringBuilder();
            int nest = 0;
            bool inQuote = false;
            foreach (char ch in expr)
            {
                if (ch == '\'') inQuote = !inQuote;
                if (!inQuote)
                {
                    if (ch == '(' || ch == '[') nest++;
                    else if (ch == ')' || ch == ']') nest--;
                    else if (ch == '+' && nest == 0) { terms.Add(cur.ToString().Trim()); cur.Clear(); continue; }
                }
                cur.Append(ch);
            }
            terms.Add(cur.ToString().Trim());

            var sb = new System.Text.StringBuilder();
            bool pattern = false, anyText = false;
            foreach (var t in terms)
            {
                if (t.Length >= 2 && t[0] == '\'' && t[t.Length - 1] == '\'' && t.IndexOf('\'', 1) == t.Length - 1)
                {
                    sb.Append(t, 1, t.Length - 2);
                    if (t.Length > 2) anyText = true;
                }
                else if (MapVarRefRegex.IsMatch(t) && vars.TryGetValue(t.Substring(1), out var v))
                {
                    sb.Append(v.Text);
                    pattern |= v.Pattern;
                    if (v.Text.Replace("*", "").Length > 0) anyText = true;
                }
                else if (t.Length > 0 && t.All(char.IsDigit))
                {
                    sb.Append(t);
                }
                else if (t.Length > 0)
                {
                    // 関数(rand・ceil など)や値の分からない変数: 実行時に決まる
                    if (sb.Length == 0 || sb[sb.Length - 1] != '*') sb.Append('*');
                    pattern = true;
                }
            }
            if (!anyText) return null;
            return new MapValue { Text = sb.ToString(), Pattern = pattern };
        }

        /// <summary>
        /// 「*」を含むパス(基準のフォルダからの相対パスか絶対パス)に当てはまる実在のファイルを、基準のフォルダからの
        /// 相対パス(絶対パスで書かれていればフルパス)で返す。「*」はフォルダ名の中にあってもよい。
        /// 並びは名前順(フォルダごとに、当てはまったものだけを並べ替える。フォルダの中身全部は並べ替えない)。
        /// max 個を超えて当てはまるときは max 個で打ち切り、truncated を true にする。
        /// </summary>
        internal static List<string> MatchPattern(string baseDir, string pattern, int max) => MatchPattern(baseDir, pattern, max, out _);

        internal static List<string> MatchPattern(string baseDir, string pattern, int max, out bool truncated)
        {
            truncated = false;
            var result = new List<string>();
            string p = pattern.Replace('/', '\\').Replace('¥', '\\');
            if (p.Replace("*", "").IndexOfAny(Path.GetInvalidPathChars()) >= 0) return result;
            bool rooted = p.Length >= 3 && p[1] == ':' && p[2] == '\\' || p.StartsWith("\\\\");
            string start = rooted ? Path.GetPathRoot(p) : baseDir;
            var segs = (rooted ? p.Substring(start.Length) : p).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length == 0) return result;

            // 打ち切ったかが分かるように、1つ多く探す
            int limit = max + 1;
            void Walk(string dir, int i)
            {
                if (result.Count >= limit) return;
                string seg = segs[i];
                bool last = i == segs.Length - 1;
                if (seg.IndexOf('*') < 0)
                {
                    string next = Path.Combine(dir, seg);
                    if (last) { if (File.Exists(next)) result.Add(next); }
                    else if (seg == ".." || seg == "." || Directory.Exists(next)) Walk(next, i + 1);
                    return;
                }
                var re = new Regex("^" + Regex.Escape(seg).Replace(@"\*", ".*") + "$", RegexOptions.IgnoreCase);
                // 当てはまるものだけを集めてから名前順にする(フォルダの中身全部は覚えない・並べ替えない)
                var matched = FileWalker.Safe(() => last ? Directory.EnumerateFiles(dir) : Directory.EnumerateDirectories(dir))
                    .Where(e => re.IsMatch(Path.GetFileName(e))).ToList();
                matched.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (var e in matched)
                {
                    if (last) { result.Add(e); if (result.Count >= limit) return; }
                    else Walk(e, i + 1);
                }
            }
            try { Walk(start, 0); } catch (Exception) { }
            if (result.Count > max)
            {
                truncated = true;
                result.RemoveAt(result.Count - 1);
            }
            if (rooted) return result.Select(Path.GetFullPath).ToList();
            // 基準のフォルダからの相対パスに戻す(「..\」で始まるものもそのまま書ける形にする)
            return result.Select(f => MakeRelativePath(baseDir, Path.GetFullPath(f))).ToList();
        }

        /// <summary>フォルダからファイルへの相対パス(ドライブが違えばフルパス)。</summary>
        internal static string MakeRelativePath(string fromDir, string toFile)
        {
            if (!string.Equals(Path.GetPathRoot(fromDir), Path.GetPathRoot(toFile), StringComparison.OrdinalIgnoreCase)) return toFile;
            var from = Path.GetFullPath(fromDir).TrimEnd('\\').Split('\\');
            var to = toFile.Split('\\');
            int k = 0;
            while (k < from.Length && k < to.Length - 1 && string.Equals(from[k], to[k], StringComparison.OrdinalIgnoreCase)) k++;
            return string.Join("\\", Enumerable.Repeat("..", from.Length - k).Concat(to.Skip(k)));
        }

        /// <summary>
        /// 路線から読まれる表ファイル(ストラクチャー・信号・サウンド・3Dサウンド・停車場のリスト)を読む。
        /// 1列目がキー。ストラクチャー・サウンド・3Dサウンドのリストは2列目が必ずファイルのパス
        /// (無ければ「見つかりません」)。信号・停車場のリストはキーで他を参照するのが主なので、
        /// 拡張子の付いた値だけをパスとみなす。
        /// </summary>
        private void ParseList(RefNode node, BveTextLines text, int depth)
        {
            string baseDir = Path.GetDirectoryName(node.FullPath);
            bool secondIsPath = node.Kind == FileKind.StructureList || node.Kind == FileKind.SoundList || node.Kind == FileKind.Sound3DList;
            int i = -1;
            foreach (string curLine in text.Lines)
            {
                i++;
                if ((i & 4095) == 0) Token.ThrowIfCancellationRequested();
                if (i == 0 && text.FirstLineIsHeader) continue;
                // ストラクチャー・サウンド・3Dサウンドのリストでは「;」はコメントにならない。BVE6 は
                // 「;SpeedlimPole,..\GeneralStr\default\SpeedlimPole.x」を「;SpeedlimPole」というキーの行として読み込む
                // (日豊線の structures.csv で確認。この .x が無いと「指定されたファイルが見つかりません」で読み込みが止まる)
                string line = (secondIsPath ? StripListComment(curLine) : StripComment(curLine)).Trim();
                if (line.Length == 0) continue;
                string[] cols = line.Split(',');
                string key = cols[0].Trim();
                if (key.Length == 0) continue; // 「,,」だけの行や、説明だけの行
                for (int c = 1; c < cols.Length; c++)
                {
                    string token = cols[c].Trim().Trim('"').Trim();
                    if (token.Length == 0) continue;
                    bool pathCol = secondIsPath && c == 1;
                    if (!pathCol && !LooksLikePath(token)) continue;
                    Record(false, token, key, null, i + 1, pathCol);
                    WarnSemicolonKey(node, AddReference(node, token, key, null, i + 1, baseDir, null, pathCol, depth), key, pathCol);
                }
            }
        }

        /// <summary>リストの「;」で始まるキーの行(コメントのつもりでも BVE は読み込む)に知らせを付ける。</summary>
        private static void WarnSemicolonKey(RefNode list, RefNode child, string key, bool pathCol)
        {
            if (child == null || !pathCol || key == null || !key.StartsWith(";")) return;
            if (list.Kind != FileKind.StructureList && list.Kind != FileKind.SoundList && list.Kind != FileKind.Sound3DList) return;
            child.Warnings.Add("行頭の「;」はコメントになりません。BVE はこの行を「" + key + "」というキーとして読み込みます(使わないなら「#」か「//」でコメントにしてください)");
        }

        /// <summary>
        /// ストラクチャー・サウンド・3Dサウンドのリストのコメント(「#」「//」から行末まで)。「;」はコメントにしない(BVE がそう読むため)。
        /// 「;//説明」のように「;」の後ろに「//」があれば、そこから切る。
        /// </summary>
        internal static string StripListComment(string line)
        {
            int cut = line.Length;
            int b = line.IndexOf('#'); if (b >= 0 && b < cut) cut = b;
            int c = line.IndexOf("//", StringComparison.Ordinal);
            if (c >= 0 && c < cut && !(c > 0 && line[c - 1] == ':')) cut = c;
            return line.Substring(0, cut);
        }

        // ------------------------------------------------------------------
        // ストラクチャー(.x)のテクスチャ
        // ------------------------------------------------------------------

        private static readonly Regex XTextureRegex = new Regex(
            @"TextureFilename\s*\{\s*""(?<path>[^""]*)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>.x ファイルのテクスチャ一覧を読んだ結果。</summary>
        internal sealed class XTextureInfo
        {
            /// <summary>バイナリ形式・圧縮形式など、中身を読めない形式。</summary>
            public bool NotText;
            public string Format;
            public string Error;
            public readonly List<(string path, int line)> Textures = new List<(string, int)>();
        }

        /// <summary>
        /// .x ファイルの TextureFilename { "～"; } を読む(テキスト形式とバイナリ形式。圧縮形式は読めない)。同じテクスチャは1回だけ。
        /// プレビュー欄でも使う。
        /// そのマテリアルがどの面で使われているか(MeshMaterialList)は見ていない。使っていないマテリアルの
        /// 画像も拾うが、仕様とする(調べるには .x の構造を詳しく読む必要があり、重くなるため)。
        /// </summary>
        internal static XTextureInfo ReadXTextures(string path, CancellationToken token = default)
        {
            var info = new XTextureInfo();
            try
            {
                byte[] head = new byte[16];
                using (var fs = File.OpenRead(path)) fs.Read(head, 0, head.Length);
                string magic = System.Text.Encoding.ASCII.GetString(head);
                if (!magic.StartsWith("xof ")) { info.NotText = true; info.Format = "Xファイルではない"; return info; }
                info.Format = magic.Substring(8, 4).Trim();
                if (info.Format.Equals("bin", StringComparison.OrdinalIgnoreCase))
                {
                    // バイナリ形式も、圧縮していなければトークンを順に読んでテクスチャの名前を拾える
                    if (ReadBinaryXTextures(File.ReadAllBytes(path), info)) return info;
                    info.NotText = true; return info;
                }
                if (!info.Format.Equals("txt", StringComparison.OrdinalIgnoreCase)) { info.NotText = true; return info; }

                // 「TextureFilename {」「"a.png";」「}」と複数行に分けて書かれることが多い。ファイル全体を1つの文字列にはせず、
                // 1行ずつ読みながら、まだ書きかけの「TextureFilename」の所からだけを次の行とつないで探す(大きさの上限なしで最後まで読む)
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string carry = null;   // 書きかけの「TextureFilename …」(行をまたいで続く分)
                int carryLine = 0, lineNo = 0;
                using (var text = BveText.OpenLines(path, token))
                {
                    // 小さなファイルは、全体に正規表現をかけるほうが速い(メモリの上にあるので、大きさは問題にならない)
                    string whole = text.WholeTextOrNull();
                    if (whole != null)
                    {
                        int ln = 1, scanned = 0;
                        foreach (Match m in XTextureRegex.Matches(whole))
                        {
                            for (; scanned < m.Index; scanned++) if (whole[scanned] == '\n') ln++; // 見つかった位置までの改行を数えて行番号にする
                            string p = m.Groups["path"].Value.Replace("\\\\", "\\").Trim(); // Xファイルの文字列では「\\」が「\」を表す
                            if (p.Length > 0 && seen.Add(p)) info.Textures.Add((p, ln));
                        }
                        return info;
                    }
                    foreach (string line in text.Lines)
                    {
                        lineNo++;
                        string buf;
                        int baseLine;
                        if (carry != null) { buf = carry + "\n" + line; baseLine = carryLine; }
                        else if (line.IndexOf(XTextureToken, StringComparison.OrdinalIgnoreCase) >= 0) { buf = line; baseLine = lineNo; }
                        else continue;

                        int consumed = 0;
                        foreach (Match m in XTextureRegex.Matches(buf))
                        {
                            // Xファイルの文字列では「\\」が「\」を表す
                            string p = m.Groups["path"].Value.Replace("\\\\", "\\").Trim();
                            if (p.Length > 0 && seen.Add(p)) info.Textures.Add((p, baseLine + CountLf(buf, m.Index)));
                            consumed = m.Index + m.Length;
                        }
                        carry = null;
                        // 残りに、まだ続きを待っている「TextureFilename」があれば持ち越す(続きようが無いものは捨てる)
                        for (int k = buf.IndexOf(XTextureToken, consumed, StringComparison.OrdinalIgnoreCase); k >= 0;
                             k = buf.IndexOf(XTextureToken, k + 1, StringComparison.OrdinalIgnoreCase))
                        {
                            if (buf.Length - k > MaxXTextureCarry) continue;
                            if (!XTexturePartialRegex.IsMatch(buf.Substring(k + XTextureToken.Length))) continue;
                            carry = buf.Substring(k);
                            carryLine = baseLine + CountLf(buf, k);
                            break;
                        }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                info.Error = ex.Message;
            }
            return info;
        }

        /// <summary>
        /// バイナリ形式(xof 0303bin)の .x のトークンを順に読み、「TextureFilename」の後ろの文字列をテクスチャとして拾う。
        /// トークン: 1 名前(長さ+文字)、2 文字列(長さ+文字)、3 整数、5 GUID、6 整数の並び、7 小数の並び、それ以外は 2 バイトの記号。
        /// 読めないトークンが出たら false(中身を確かめられない形式として扱う)。文字列は Shift_JIS とみなす。
        /// </summary>
        internal static bool ReadBinaryXTextures(byte[] b, XTextureInfo info)
        {
            if (b.Length < 16) return false;
            int floatSize = System.Text.Encoding.ASCII.GetString(b, 12, 4) == "0064" ? 8 : 4;
            var sjis = System.Text.Encoding.GetEncoding(932);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool afterTextureName = false;
            int pos = 16;
            while (pos + 2 <= b.Length)
            {
                int tok = BitConverter.ToUInt16(b, pos);
                if (tok == 1 || tok == 2)
                {
                    if (pos + 6 > b.Length) return false;
                    int n = BitConverter.ToInt32(b, pos + 2);
                    if (n < 0 || pos + 6 + n > b.Length) return false;
                    string s = sjis.GetString(b, pos + 6, n).TrimEnd('\0');
                    if (tok == 1) afterTextureName = s.Equals(XTextureToken, StringComparison.OrdinalIgnoreCase);
                    else if (afterTextureName)
                    {
                        string p = s.Replace("\\\\", "\\").Trim();
                        if (p.Length > 0 && seen.Add(p)) info.Textures.Add((p, 0));
                        afterTextureName = false;
                    }
                    pos += 6 + n;
                }
                else if (tok == 3) pos += 6;
                else if (tok == 5) pos += 18;
                else if (tok == 6 || tok == 7)
                {
                    if (pos + 6 > b.Length) return false;
                    long n = BitConverter.ToUInt32(b, pos + 2);
                    long next = pos + 6 + n * (tok == 6 ? 4 : floatSize);
                    if (next > b.Length) return false;
                    pos = (int)next;
                }
                else if (tok >= 0x0A && tok <= 0x37) pos += 2; // 括弧・区切り・テンプレートの予約語
                else return false;
            }
            return true;
        }

        private const string XTextureToken = "TextureFilename";
        /// <summary>行をまたいで持ち越す「TextureFilename …」の長さの上限(本物は数十文字。これを超えるものは続きようが無いとみなす)。</summary>
        private const int MaxXTextureCarry = 64 * 1024;
        /// <summary>「TextureFilename」の後ろが、XTextureRegex の書きかけ(まだ続けば当てはまる)か。</summary>
        private static readonly Regex XTexturePartialRegex = new Regex(@"^\s*(\{\s*(""[^""]*)?)?$", RegexOptions.Compiled);

        private static int CountLf(string s, int end)
        {
            int n = 0;
            for (int i = 0; i < end; i++) if (s[i] == '\n') n++;
            return n;
        }

        private void ExpandXTextures(RefNode node, int depth)
        {
            if (AlreadyExpanded(node)) return;
            var info = S.Get("xtex", node.FullPath, () => ReadXTextures(node.FullPath, Token));
            if (info.Error != null) { node.Warnings.Add("Xファイルを読めません: " + info.Error); return; }
            if (info.NotText) { node.Note = $"{info.Format} 形式のためテクスチャは未確認"; return; }
            string dir = Path.GetDirectoryName(node.FullPath);
            foreach (var (p, line) in info.Textures)
                AddReference(node, p, "Texture", null, line, dir, null, true, depth);
        }

        // ------------------------------------------------------------------
        // AtsEX
        // ------------------------------------------------------------------

        /// <summary>AtsEXの入口のDLL(AtsEx.Caller.x86.dll など。改名後のBveEXも含む)かどうか。</summary>
        internal static bool IsAtsExCaller(string dllPath)
        {
            string name = Path.GetFileName(dllPath);
            return name.StartsWith("AtsEx.Caller", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("BveEx.Caller", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// AtsEx.Caller.x86.dll に、それが読むファイルを付ける。
        ///  - AtsEx.Caller.txt(または AtsEx.Caller.x86.txt): AtsEX本体のフォルダの場所(1行目、DLLのフォルダ基準)
        ///  - AtsEx.Caller.x86.VehiclePluginUsing.xml: AtsEXプラグインの一覧
        /// </summary>
        private void AttachAtsExCaller(RefNode caller, int depth)
        {
            string dir = Path.GetDirectoryName(caller.FullPath);
            string dllBase = Path.GetFileNameWithoutExtension(caller.FullPath);
            string core = ArchSuffixRegex.Replace(dllBase, "");

            // AtsEX本体の場所を書いたテキスト
            string txt = new[] { dllBase + ".txt", core + ".txt" }
                .Select(n => Path.Combine(dir, n)).FirstOrDefault(File.Exists);
            var txtNode = caller.AddChild(new RefNode
            {
                FullPath = txt ?? Path.Combine(dir, core + ".txt"),
                RawValue = Path.GetFileName(txt ?? core + ".txt"),
                Exists = txt != null,
                Kind = FileKind.PluginConfig,
                Note = "AtsEX本体の場所",
            });
            if (txt == null)
            {
                txtNode.Warnings.Add("ファイルが見つかりません");
            }
            else if (!AlreadyExpanded(txtNode))
            {
                explicitRefs.Add(txt);
                try
                {
                    var t = BveText.Read(txt);
                    txtNode.EncodingName = t.EncodingName;
                    for (int i = 0; i < t.Lines.Length; i++)
                    {
                        string line = t.Lines[i].Trim().Trim('"');
                        if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                        string folder = Resolve(line, dir);
                        if (folder != null && Directory.Exists(folder))
                        {
                            AddFolderReference(txtNode, line, null, null, i + 1, dir, null, depth + 1);
                            txtNode.Children.Last().Note = "AtsEX本体";
                        }
                        else
                        {
                            var missing = txtNode.AddChild(new RefNode
                            {
                                FullPath = folder ?? line, RawValue = line, Line = i + 1,
                                Kind = FileKind.Folder, Exists = false, Note = "AtsEX本体",
                            });
                            missing.Warnings.Add("AtsEX本体のフォルダが見つかりません");
                        }
                        break; // 使うのは最初の1行だけ
                    }
                }
                catch (Exception ex)
                {
                    txtNode.Warnings.Add("読み込めません: " + ex.Message);
                }
            }

            // AtsEXプラグインの一覧
            string xml = Path.Combine(dir, dllBase + ".VehiclePluginUsing.xml");
            if (File.Exists(xml))
            {
                var xmlNode = caller.AddChild(new RefNode
                {
                    FullPath = xml, RawValue = Path.GetFileName(xml), Exists = true,
                    Kind = FileKind.AtsExPluginList,
                });
                explicitRefs.Add(xml);
                Expand(xmlNode, depth + 1);
            }
        }

        /// <summary>
        /// 車両ファイルと同じフォルダにあるAtsEXの車両プラグイン一覧
        /// (VehiclePluginUsing.xml、または「車両ファイル名.VehiclePluginUsing.xml」)を付ける。
        /// </summary>
        private void AttachVehiclePluginUsing(RefNode vehicle, int depth)
        {
            string dir = Path.GetDirectoryName(vehicle.FullPath);
            string vehicleBase = Path.GetFileNameWithoutExtension(vehicle.FullPath);
            foreach (string name in new[] { vehicleBase + ".VehiclePluginUsing.xml", "VehiclePluginUsing.xml" })
            {
                string xml = Path.Combine(dir, name);
                if (!File.Exists(xml)) continue;
                var xmlNode = vehicle.AddChild(new RefNode
                {
                    FullPath = xml, RawValue = name, Exists = true,
                    Kind = FileKind.AtsExPluginList,
                    Note = "車両ファイルと同じフォルダ",
                });
                explicitRefs.Add(xml);
                Expand(xmlNode, depth + 1);
            }
        }

        private static readonly Regex AtsExPathRegex = new Regex(
            @"<\s*(?<elem>[A-Za-z_][\w\.]*)[^>]*?\bPath\s*=\s*""(?<path>[^""]+)""", RegexOptions.Compiled);

        /// <summary>
        /// VehiclePluginUsing.xml を読む。例:
        ///   &lt;Assembly Path="AtsExPlugins\CityOneman.dll" /&gt;
        /// パスはxmlのフォルダ基準。&lt;!-- --&gt; のコメントは読み飛ばす。
        /// </summary>
        private void ParseAtsExPluginUsing(RefNode node, BveTextLines text, int depth)
        {
            string baseDir = Path.GetDirectoryName(node.FullPath);
            bool inComment = false;
            int i = -1;
            foreach (string curLine in text.Lines)
            {
                i++;
                if ((i & 4095) == 0) Token.ThrowIfCancellationRequested();
                string line = StripXmlComment(curLine, ref inComment);
                foreach (Match m in AtsExPathRegex.Matches(line))
                    AddReference(node, m.Groups["path"].Value, m.Groups["elem"].Value, null, i + 1,
                                 baseDir, null, true, depth);
            }
        }

        /// <summary>
        /// XMLの行から &lt;!-- --&gt; のコメント部分を取り除く。複数行にまたがるコメントは inComment で引き継ぐ。
        /// </summary>
        private static string StripXmlComment(string line, ref bool inComment)
        {
            var sb = new System.Text.StringBuilder();
            int pos = 0;
            while (pos < line.Length)
            {
                if (inComment)
                {
                    int end = line.IndexOf("-->", pos, StringComparison.Ordinal);
                    if (end < 0) break;
                    inComment = false; pos = end + 3;
                }
                else
                {
                    int start = line.IndexOf("<!--", pos, StringComparison.Ordinal);
                    if (start < 0) { sb.Append(line, pos, line.Length - pos); break; }
                    sb.Append(line, pos, start - pos);
                    inComment = true; pos = start + 4;
                }
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------
        // PluginConverter
        // ------------------------------------------------------------------

        /// <summary>PluginConverterのDLL(PluginConverter.dll、PluginConverter2.dll、PluginConverter_A0.dll など)なら、それが読むXMLの名前を返す。</summary>
        private static string PluginConverterConfigName(string dllPath)
        {
            string name = Path.GetFileNameWithoutExtension(dllPath);
            return Path.GetExtension(dllPath).Equals(".dll", StringComparison.OrdinalIgnoreCase)
                   && name.StartsWith("PluginConverter", StringComparison.OrdinalIgnoreCase)
                ? name + ".xml" : null;
        }

        private static readonly Regex PluginConverterPathRegex = new Regex(
            @"<\s*Path\s*>\s*(?<path>[^<]*?)\s*<\s*/\s*Path\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// PluginConverter.xml を読む。&lt;DLL&gt;&lt;Path&gt;Panel\PanelDx.dll&lt;/Path&gt;&lt;/DLL&gt; に書かれたDLLを
        /// ATSプラグインとしてたどる(パスはXMLのフォルダ基準)。&lt;!-- --&gt; のコメントは読み飛ばす。
        /// </summary>
        private void ParsePluginConverterXml(RefNode node, BveTextLines text, int depth)
        {
            string baseDir = Path.GetDirectoryName(node.FullPath);
            bool inComment = false;
            int i = -1;
            foreach (string curLine in text.Lines)
            {
                i++;
                if ((i & 4095) == 0) Token.ThrowIfCancellationRequested();
                string line = StripXmlComment(curLine, ref inComment);
                foreach (Match m in PluginConverterPathRegex.Matches(line))
                {
                    string p = m.Groups["path"].Value;
                    if (p.Length > 0) AddReference(node, p, "DLL", null, i + 1, baseDir, null, true, depth);
                }
            }
        }

        /// <summary>
        /// PluginOrganizer が読む命令のファイル名。同じフォルダの PluginParameters.txt の
        /// [PluginOrganizer.dll] InstructionFileName に書いてあればそれ、無ければ既定の名前。
        /// </summary>
        private static string OrganizerInstructionFile(string dllPath)
        {
            string name = PluginOrganizerConfigName(dllPath);
            var p = IniFile.Load(Path.Combine(Path.GetDirectoryName(dllPath), PluginParametersName));
            string v = p?.Value(Path.GetFileName(dllPath), "InstructionFileName");
            return !string.IsNullOrWhiteSpace(v) && v.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 ? v : name;
        }

        /// <summary>PluginOrganizer と、それが読み込む気動車車両パック(BveDcTrainPack)などのプラグインが読む設定。</summary>
        internal const string PluginParametersName = "PluginParameters.txt";

        /// <summary>
        /// PluginOrganizer の DLL と同じフォルダの PluginParameters.txt を付ける(あれば)。
        /// プラグインごとの独自の書き方(音のフォルダからの相対パスなど)が多いので、中身の参照はたどらない。
        /// </summary>
        private void AttachPluginParameters(RefNode organizer)
        {
            string path = Path.Combine(Path.GetDirectoryName(organizer.FullPath), PluginParametersName);
            if (!File.Exists(path)) return;
            var node = organizer.AddChild(new RefNode
            {
                FullPath = path, RawValue = PluginParametersName, Exists = true,
                Kind = FileKind.PluginConfig, NotExpanded = true,
                Note = "プラグインの設定。中の参照はたどらない",
            });
            ReadHeaderInfo(node);
            explicitRefs.Add(path);
        }

        /// <summary>PluginOrganizerのDLLなら、それが読む設定ファイル名を返す(それ以外はnull)。</summary>
        private static string PluginOrganizerConfigName(string dllPath)
        {
            string name = Path.GetFileNameWithoutExtension(dllPath);
            if (name.Equals("PluginOrganizer", StringComparison.OrdinalIgnoreCase)) return "Instructions.yml";
            if (name.Equals("PluginOrganizer64", StringComparison.OrdinalIgnoreCase)) return "Instructions64.yml";
            return null;
        }

        /// <summary>YAMLのコメント(行頭か空白の後の「#」以降)を外す。引用符の中の「#」は残す。</summary>
        private static string StripYamlComment(string line)
        {
            char quote = '\0';
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                if (c == '"' || c == '\'') { quote = c; continue; }
                if (c == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1]))) return line.Substring(0, i);
            }
            return line;
        }

        /// <summary>「キー: 値」の区切りの「:」の位置(後ろに空白か行末が続くもの)。無ければ-1。</summary>
        private static int FindYamlColon(string s)
        {
            char quote = '\0';
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                if ((c == '"' || c == '\'') && i == 0) { quote = c; continue; }
                if (c == ':' && (i + 1 == s.Length || s[i + 1] == ' ' || s[i + 1] == '\t')) return i;
            }
            return -1;
        }

        private static bool LooksLikeFolder(string token)
        {
            if (token.Length > 260 || token.Contains("://")) return false;
            return token == "." || token == ".." || token.Contains("\\") || token.Contains("/");
        }

        private static string Resolve(string raw, string baseDir)
        {
            try
            {
                if (raw.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
                string p = raw.Replace('/', '\\');
                return Path.GetFullPath(Path.IsPathRooted(p) ? p : Path.Combine(baseDir, p));
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}

namespace BveRefViewer
{
    /// <summary>読み込みの進み具合(画面のステータスバーに出す)。</summary>
    internal sealed class ScanProgress
    {
        /// <summary>中身を読んだファイルの数。</summary>
        public int Files;
        /// <summary>見つけた参照の数。</summary>
        public int References;
        /// <summary>いま読んでいるファイル。</summary>
        public string Current;
        /// <summary>「未参照ファイルを調べています」など、参照たどり以外の段階の説明。</summary>
        public string Phase;
    }
}
