using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace BveRefViewer
{
    // =====================================================================
    // 公開用にまとめる(作者が車両・路線を配布するときの支援)
    //   車両・路線が読み込むファイルを集め、「Scenarios\…」の形でまとめ先にコピーする。
    //   Scenarios の直下のフォルダが、まとめる車両・路線と違うもの(GeneralAtsPlugin・BveDcTrainPack-master・
    //   Nagoya_Common など)は「外部」として含めず、利用者向けの「名前_が必要です」の空フォルダを付けられる。
    // =====================================================================

    /// <summary>まとめるファイル1つ。</summary>
    internal sealed class PublishItem
    {
        /// <summary>元のファイル(フルパス)。</summary>
        public string Source;
        /// <summary>Scenarios からの相対パス(まとめ先でもこの場所に置く)。</summary>
        public string Rel;
        /// <summary>車両・路線から読み込まれている。</summary>
        public bool Referenced;
        /// <summary>利用者が自分で追加した。</summary>
        public bool Manual;
        /// <summary>まとめるか。</summary>
        public bool Checked;
        /// <summary>補足(「式から推定」など)。</summary>
        public string Note;
        public long Size;
        /// <summary>プラグインのフォルダの中身として含めた(参照をたどって見つけたものではない)。</summary>
        public bool PluginFolder;
        /// <summary>利用者が「最適化しない」にした(最適化で変えない・消さない)。</summary>
        public bool NoOptimize;
    }

    /// <summary>含めない外部のフォルダ(Scenarios の直下のフォルダ1つ)。</summary>
    internal sealed class PublishExternal
    {
        /// <summary>Scenarios の直下のフォルダ名(例: GeneralAtsPlugin)。</summary>
        public string Name;
        /// <summary>参照しているファイルの数。</summary>
        public int Files;
        /// <summary>「名前_が必要です」の空フォルダを付けるか。</summary>
        public bool AddPlaceholder = true;
        public string PlaceholderName => Name + "_が必要です";
    }

    /// <summary>路線のシナリオが使う車両と、その車両フォルダのほかの車両(「車両も含めますか?」で選ぶもの)。</summary>
    internal sealed class PublishVehicleChoice
    {
        /// <summary>車両ファイル。</summary>
        public string VehicleFile;
        /// <summary>車両フォルダ(この中の読み込まれていないファイルも一覧に加える)。</summary>
        public string Folder;
        /// <summary>Scenarios からの相対パス。</summary>
        public string Rel;
        public bool Include = true;
        /// <summary>シナリオでは使っておらず、同じ車両フォルダで見つけたもの(既定は含めない)。</summary>
        public bool Found;
    }

    /// <summary>まとめる内容。</summary>
    internal sealed class PublishPlan
    {
        /// <summary>元の Scenarios フォルダ(まとめ先ではこの中身を「Scenarios」フォルダに置く)。</summary>
        public string ScenariosRoot;
        /// <summary>Scenarios からの相対パス(大文字小文字を区別しない) → まとめるファイル。</summary>
        public readonly Dictionary<string, PublishItem> Items = new Dictionary<string, PublishItem>(StringComparer.OrdinalIgnoreCase);
        public readonly List<PublishExternal> Externals = new List<PublishExternal>();
        /// <summary>まとめるときに作る空のフォルダ(Scenarios からの相対パス。車両フォルダの上の階層など)。</summary>
        public readonly HashSet<string> Folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// BveEX(AtsEX)を使う車両の車両フォルダ(Scenarios からの相対パス)。BveEX のプラグインは参照がややこしいので、
        /// 画面で、使っているファイルにチェックを入れ忘れないよう知らせる(Publisher.BveExNotice)。
        /// </summary>
        public readonly SortedSet<string> BveExVehicleFolders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>中身をすべて含めたプラグインのフォルダ(同じフォルダを何度も列挙しない)。</summary>
        internal readonly HashSet<string> PluginFoldersDone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>見つからないファイル・Scenarios の外のファイルなど、作者に知らせること。</summary>
        public readonly List<string> Warnings = new List<string>();
        /// <summary>
        /// テクスチャを確認できない .x(圧縮形式など。Scenarios からの相対パス)。
        /// 調べようがないので、知らせは1つずつではなく1行にまとめる(AllWarnings)。
        /// </summary>
        public readonly SortedSet<string> UncheckedModels = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 知らせること。Warnings の後ろに、マップの式から推定したファイルの名前(1行目に数、続けて1個ずつ)と、
        /// テクスチャを確認できない .x のまとめ1行を足したもの。
        /// 「  」(空白2つ)で始まる行は、前の行の続き(推定したファイルの名前)。
        /// </summary>
        public List<string> AllWarnings()
        {
            var list = new List<string>(Warnings);
            var guessed = Items.Values.Where(i => i.Note != null && i.Note.StartsWith(Publisher.GuessedNotePrefix))
                                      .OrderBy(i => i.Rel, StringComparer.OrdinalIgnoreCase).ToList();
            if (guessed.Count > 0)
            {
                list.Add($"マップの式から推定したファイル {guessed.Count} 個(使われないものが混ざることがあります):");
                foreach (var g in guessed)
                {
                    string expr = g.Note.StartsWith(Publisher.GuessedNotePrefix) ? g.Note.Substring(Publisher.GuessedNotePrefix.Length).Trim() : g.Note;
                    list.Add($"  {g.Rel}(式: {expr})");
                }
            }
            if (UncheckedModels.Count == 1)
                list.Add($"テクスチャを確認できない .x(圧縮形式など): {UncheckedModels.Min}(同じフォルダの画像が要るか確かめてください)");
            else if (UncheckedModels.Count > 1)
                list.Add($"テクスチャを確認できない .x(圧縮形式など)が {UncheckedModels.Count} 個あります(例: {UncheckedModels.Min})。同じフォルダの画像が要るか確かめてください");
            return list;
        }

        /// <summary>調べたシナリオ・車両のツリー(画面の「車両も含めますか?」と確認用)。</summary>
        public readonly List<RefNode> Roots = new List<RefNode>();
        /// <summary>
        /// この内容を調べる間だけ使うキャッシュ(同じファイルを車両・シナリオごとに読み直さない)。
        /// 調べ終わったら EndSession で捨てる(路線は、車両を加えるかを聞いてから捨てる)。
        /// </summary>
        internal ScanSession Session = new ScanSession();

        /// <summary>調べ終わったのでキャッシュを捨てる。</summary>
        public void EndSession()
        {
            if (Session == null) return;
            SessionHits += Session.Hits;
            SessionMisses += Session.Misses;
            Session.Clear();
            Session = null;
        }

        /// <summary>キャッシュから返した回数・読んで作った回数(測定用。捨てたセッションの分も足してある)。</summary>
        public int SessionHits, SessionMisses;

        public IEnumerable<PublishItem> CheckedItems => Items.Values.Where(i => i.Checked);
    }

    /// <summary>まとめる内容を集める・コピーする。</summary>
    internal static class Publisher
    {
        /// <summary>まとめ先に作るフォルダの名前。</summary>
        public const string ScenariosFolderName = "Scenarios";

        /// <summary>パスの上にある「Scenarios」という名前のフォルダ(無ければnull)。</summary>
        public static string FindScenariosRoot(string path)
        {
            for (var d = new DirectoryInfo(Path.GetFullPath(path)); d != null; d = d.Parent)
                if (d.Name.Equals(ScenariosFolderName, StringComparison.OrdinalIgnoreCase)) return d.FullName;
            return null;
        }

        /// <summary>車両をまとめて置くフォルダによくある名前(Scenarios\作者\Train\車両 の Train にあたるもの)。</summary>
        private static readonly string[] TrainFolderNames = { "Train", "Trains", "Vehicle", "Vehicles", "車両" };

        /// <summary>
        /// 「Scenarios」が見つからないときに、Scenarios にあたるフォルダを推定する。
        /// 車両フォルダは Scenarios\作者\Train(s)\車両 か Scenarios\作者\車両 にあることが多いので、作者のフォルダの 1 つ上とする。
        /// 車両フォルダのすぐ上が Train・Trains などなら、その上を作者のフォルダとみなす。推定できなければnull。
        /// </summary>
        public static string GuessScenariosRoot(string vehicleFolder)
        {
            var parent = new DirectoryInfo(Path.GetFullPath(vehicleFolder).TrimEnd('\\')).Parent;
            if (parent == null) return null;
            var author = TrainFolderNames.Any(n => n.Equals(parent.Name, StringComparison.OrdinalIgnoreCase)) ? parent.Parent : parent;
            return author?.Parent?.FullName;
        }

        /// <summary>dir が root の中(同じフォルダを含む)か。</summary>
        public static bool IsUnder(string path, string root)
        {
            string p = Path.GetFullPath(path).TrimEnd('\\') + "\\";
            string r = Path.GetFullPath(root).TrimEnd('\\') + "\\";
            return p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>root からの相対パス(root の外ならnull)。</summary>
        public static string RelativeTo(string path, string root)
        {
            if (!IsUnder(path, root)) return null;
            string full = Path.GetFullPath(path).TrimEnd('\\');
            string r = Path.GetFullPath(root).TrimEnd('\\');
            return full.Length == r.Length ? "" : full.Substring(r.Length + 1);
        }

        /// <summary>相対パスの最初のフォルダ(Scenarios の直下のフォルダ)。Scenarios 直下のファイルなら ""。</summary>
        public static string TopFolder(string rel)
        {
            int i = rel.IndexOf('\\');
            return i < 0 ? "" : rel.Substring(0, i);
        }

        /// <summary>フォルダの下(サブフォルダも)にある車両ファイル(ヘッダーが「BveTs Vehicle」のもの)。</summary>
        public static List<string> FindVehicleFiles(string folder, CancellationToken token = default)
        {
            var result = new List<string>();
            foreach (var f in EnumerateFiles(folder, token))
            {
                if (!f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var h = BveText.ReadHeaderOnly(f, 4096);
                    if (h != null && h.IsBveTs && "Vehicle".Equals(h.HeaderType, StringComparison.OrdinalIgnoreCase)) result.Add(f);
                }
                catch (Exception) { }
            }
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        /// <summary>シナリオファイル(ヘッダーが「BveTs Scenario」)か。</summary>
        public static bool IsScenarioFile(string path)
        {
            try
            {
                var h = BveText.ReadHeaderOnly(path, 4096);
                return h != null && h.IsBveTs && "Scenario".Equals(h.HeaderType, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        /// <summary>フォルダの下のファイル(サブフォルダは名前順にたどる)。1つずつ列挙する。</summary>
        internal static IEnumerable<string> EnumerateFiles(string dir, CancellationToken token = default)
            => FileWalker.EnumerateFiles(dir, token, ascendingSubfolders: true);

        private static RefScanner NewScanner(PublishPlan plan, CancellationToken token, IProgress<ScanProgress> progress)
        {
            // 測定用: 環境変数 BVEREFVIEWER_NO_SHARED_SESSION=1 なら、調査ごとに別のセッション(使い回さない。以前と同じ読み方)
            var session = NoSharedSession ? new ScanSession() : (plan.Session ??= new ScanSession());
            return new RefScanner { CheckTextures = true, Token = token, Progress = progress, Session = session }; // 公開するときはテクスチャも必要
        }

        private static readonly bool NoSharedSession = Environment.GetEnvironmentVariable("BVEREFVIEWER_NO_SHARED_SESSION") == "1";

        private static void Phase(IProgress<ScanProgress> progress, string text) => progress?.Report(new ScanProgress { Phase = text });

        // ------------------------------------------------------------------
        // 車両を公開する
        // ------------------------------------------------------------------

        /// <summary>
        /// 車両フォルダの下の車両ファイルをすべて調べ、まとめる内容を作る。
        /// scenariosRoot は車両フォルダの上にある Scenarios(FindScenariosRoot で見つからなければ利用者に聞いたもの)。
        /// </summary>
        public static PublishPlan BuildVehicle(string vehicleFolder, string scenariosRoot, CancellationToken token = default,
                                               IProgress<ScanProgress> progress = null)
        {
            var plan = new PublishPlan { ScenariosRoot = Path.GetFullPath(scenariosRoot).TrimEnd('\\') };
            string folderRel = RelativeTo(vehicleFolder, plan.ScenariosRoot);
            if (folderRel == null) throw new ArgumentException("車両フォルダが Scenarios フォルダの中にありません。");
            Phase(progress, "車両ファイルを探しています");
            var files = FindVehicleFiles(vehicleFolder, token);
            if (files.Count == 0) plan.Warnings.Add($"{vehicleFolder} の下に車両ファイル(BveTs Vehicle)がありません。");
            foreach (var f in files)
            {
                var root = NewScanner(plan, token, progress).ScanRoot(f);
                plan.Roots.Add(root);
                AddVehicle(plan, root, vehicleFolder);
            }
            Phase(progress, "読み込まれていないファイルを調べています");
            AddUnreferenced(plan, vehicleFolder, true, token);
            AddUnreferenced(plan, plan.ScenariosRoot, false, token); // Scenarios 直下の Readme など
            plan.EndSession();
            AddFolderChain(plan, folderRel);
            return plan;
        }

        /// <summary>車両のツリーのファイルを加える。車両フォルダと同じ Scenarios 直下のフォルダにあるものを含め、それ以外は外部とする。</summary>
        private static void AddVehicle(PublishPlan plan, RefNode vehicle, string vehicleFolder)
        {
            // 「\」を足してから最初のフォルダを取る(車両フォルダが Scenarios の直下のとき、そのフォルダ自身を自分のものにする)
            string folder = vehicleFolder ?? vehicle.VehicleRoot ?? Path.GetDirectoryName(vehicle.FullPath);
            string own = TopFolder((RelativeTo(folder, plan.ScenariosRoot) ?? "") + "\\");
            AddTree(plan, vehicle, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { own }, null);
            string rel = RelativeTo(folder, plan.ScenariosRoot);
            if (rel != null && UsesBveEx(vehicle)) plan.BveExVehicleFolders.Add(rel);
        }

        /// <summary>BveEX(AtsEX)を使う車両があるときに知らせる文。</summary>
        public const string BveExNotice =
            "BveEXが使用されています。使用しているプラグインによっては参照ビューアでは関連ファイルをすべて拾い切れないので、使用しているファイルにチェックを入れ忘れないようにしてください";

        /// <summary>BveEX(AtsEX)を使うか(プラグインの一覧か、AtsEx.Caller / BveEx.Caller がある)。</summary>
        internal static bool UsesBveEx(RefNode root) => root.DescendantsAndSelf().Any(d =>
            d.Kind == FileKind.AtsExPluginList || d.Kind == FileKind.AtsExPlugin || (d.Kind == FileKind.AtsPlugin && RefScanner.IsAtsExCaller(d.FullPath)));

        // ------------------------------------------------------------------
        // プラグインのフォルダ
        // ------------------------------------------------------------------

        /// <summary>プラグインのフォルダの中身を数えるときの上限(これを超えたら、そのフォルダの直下だけにする)。</summary>
        private const int MaxPluginFolderFiles = 3000;

        /// <summary>
        /// DLL のフォルダを、下のフォルダまで含めてプラグインのものとみなすか。
        /// 車両フォルダ・車両ファイルのフォルダ・路線のフォルダ・シナリオのフォルダそのもの(またはその上)に DLL があるときは、
        /// 下には車両・路線のファイルが並ぶので、DLL と同じフォルダの直下だけにする。
        /// </summary>
        internal static bool PluginFolderRecursive(RefNode dll)
        {
            string folder = Path.GetDirectoryName(dll.FullPath);
            for (var p = dll.Parent; p != null; p = p.Parent)
            {
                if (p.Kind != FileKind.Vehicle && p.Kind != FileKind.Scenario && p.Kind != FileKind.Route) continue;
                var dirs = new List<string> { Path.GetDirectoryName(p.FullPath) };
                if (p.VehicleRoot != null) dirs.Add(p.VehicleRoot);
                if (p.RouteRoot != null) dirs.Add(p.RouteRoot);
                foreach (var d in dirs)
                    if (IsUnder(d, folder)) return false; // d が folder と同じか、その下
            }
            return true;
        }

        /// <summary>
        /// プラグインのフォルダ(DLL のフォルダ)と、下のフォルダまで含めるか。DLL の種類は filter で選ぶ。
        /// 最適化では、ここにあるファイルを変えない(プラグインが画像などを名前で読むことがあるため。画像の名前を
        /// DLL の中に持っているプラグインがある)。
        /// </summary>
        internal static List<(string folder, bool recursive)> PluginFolders(IEnumerable<RefNode> roots, Func<RefNode, bool> filter)
        {
            var list = new List<(string, bool)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in roots)
                foreach (var n in r.DescendantsAndSelf())
                {
                    if (!n.Exists || !filter(n)) continue;
                    string folder = Path.GetDirectoryName(n.FullPath);
                    bool rec = PluginFolderRecursive(n);
                    if (seen.Add(folder + "|" + rec)) list.Add((folder, rec));
                }
            return list;
        }

        /// <summary>中身をすべて含めるプラグインの DLL か: BveEX・AtsEX のプラグインと、.NET の ATSプラグイン・ライブラリ。</summary>
        internal static bool IsSelfContainedPlugin(RefNode n)
        {
            if (n.Kind == FileKind.AtsExPlugin) return true;
            if (n.Kind != FileKind.AtsPlugin && n.Kind != FileKind.Library) return false;
            if (n.Arch != null && n.Arch.Contains(".NET")) return true;
            try { return PeInfo.Read(n.FullPath).IsManaged; } catch (Exception) { return false; }
        }

        /// <summary>
        /// プラグインのフォルダの中身を、読み込まれるファイルとして加える(Log フォルダと *.log は除く)。
        /// BveEX・.NET のプラグインは、依存する DLL・JSON などで指定する DLL・名前で読む画像を同じフォルダに置くことが多く、
        /// 参照をたどるだけでは拾いきれないため(他の作者の路線の車両のプラグイン・マッププラグインで確認)。
        /// </summary>
        private static void AddPluginFolder(PublishPlan plan, RefNode dll, HashSet<string> own)
        {
            string folder = Path.GetDirectoryName(dll.FullPath);
            bool recursive = PluginFolderRecursive(dll);
            if (!plan.PluginFoldersDone.Add(folder + "|" + recursive)) return;
            List<FileInfo> files = null;
            if (recursive)
            {
                files = FileWalker.EnumerateFileInfos(folder, default, ascendingSubfolders: true).Take(MaxPluginFolderFiles + 1).ToList();
                if (files.Count > MaxPluginFolderFiles) files = null; // 大きすぎる(共有のフォルダなど)
            }
            if (files == null) files = FileWalker.SafeInfo(() => new DirectoryInfo(folder).EnumerateFiles()).ToList();
            foreach (var fi in files)
            {
                string sub = fi.FullName.Length > folder.Length ? fi.FullName.Substring(folder.Length) : "";
                if (fi.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase)) continue;
                if (sub.IndexOf("\\Log\\", StringComparison.OrdinalIgnoreCase) >= 0 || sub.IndexOf("\\Logs\\", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                string rel = RelativeTo(fi.FullName, plan.ScenariosRoot);
                if (rel == null || !own.Contains(TopFolder(rel))) continue;
                if (!plan.Items.TryGetValue(rel, out var item))
                {
                    long size;
                    try { size = fi.Length; } catch (Exception) { size = 0; }
                    plan.Items[rel] = item = new PublishItem { Source = fi.FullName, Rel = rel, Size = size };
                }
                if (!item.Referenced) item.PluginFolder = true;
                item.Referenced = true;
                item.Checked = true;
            }
        }

        // ------------------------------------------------------------------
        // 路線を公開する
        // ------------------------------------------------------------------

        /// <summary>
        /// シナリオ(複数可)を調べる。Scenarios はシナリオのあるフォルダ(シナリオは Scenarios の直下に置く決まり)。
        /// 車両は含めない(含める車両を選んでから AddVehicles で加える)。
        /// </summary>
        public static PublishPlan BuildRoute(IList<string> scenarioFiles, CancellationToken token = default,
                                             IProgress<ScanProgress> progress = null)
        {
            if (scenarioFiles.Count == 0) throw new ArgumentException("シナリオを選んでください。");
            var dirs = scenarioFiles.Select(f => Path.GetDirectoryName(Path.GetFullPath(f)).TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (dirs.Count > 1) throw new ArgumentException("シナリオは同じフォルダ(Scenarios)のものを選んでください。");
            var plan = new PublishPlan { ScenariosRoot = dirs[0] };
            var own = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "" }; // シナリオそのもの(Scenarios 直下)
            foreach (var f in scenarioFiles)
            {
                var root = NewScanner(plan, token, progress).ScanRoot(f);
                plan.Roots.Add(root);
                // 路線のフォルダ(Scenarios 直下の路線のパッケージのフォルダ)を自分のものとする
                foreach (var r in root.DescendantsAndSelf().Where(n => n.RouteRoot != null))
                {
                    string rel = RelativeTo(r.RouteRoot, plan.ScenariosRoot);
                    if (rel != null) own.Add(TopFolder(rel + "\\"));
                }
            }
            foreach (var root in plan.Roots)
                AddTree(plan, root, own, skipVehicles: true);
            Phase(progress, "読み込まれていないファイルを調べています");
            foreach (var top in own.Where(t => t.Length > 0))
                AddUnreferenced(plan, Path.Combine(plan.ScenariosRoot, top), true, token);
            AddUnreferenced(plan, plan.ScenariosRoot, false, token);
            return plan;
        }

        /// <summary>路線のシナリオが使う車両(同じ車両は1つ)。</summary>
        public static List<PublishVehicleChoice> VehiclesOf(PublishPlan plan)
        {
            var list = new List<PublishVehicleChoice>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in plan.Roots)
                foreach (var v in root.DescendantsAndSelf().Where(n => RefScanner.IsLoadedVehicle(n) && n.Parent?.Kind == FileKind.Scenario))
                {
                    if (!seen.Add(v.FullPath)) continue;
                    list.Add(new PublishVehicleChoice
                    {
                        VehicleFile = v.FullPath, Folder = v.VehicleRoot ?? Path.GetDirectoryName(v.FullPath),
                        Rel = RelativeTo(v.FullPath, plan.ScenariosRoot) ?? v.FullPath,
                    });
                }
            return list;
        }

        /// <summary>
        /// シナリオで使う車両の車両フォルダにある、ほかの車両ファイル(1M・2M のような別の編成など)を探して、
        /// チェックを外した状態で vehicles の後ろに加える(含めるかは利用者が選ぶ)。加えた数を返す。
        /// 車両フォルダが Scenarios そのもの・Scenarios の外のときは探さない(関係ない車両まで拾うため)。
        /// </summary>
        public static int AddFoundVehicles(PublishPlan plan, List<PublishVehicleChoice> vehicles, CancellationToken token = default,
                                           IProgress<ScanProgress> progress = null)
        {
            var seen = new HashSet<string>(vehicles.Select(v => v.VehicleFile), StringComparer.OrdinalIgnoreCase);
            var searched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var found = new List<PublishVehicleChoice>();
            foreach (var v in vehicles.ToList())
            {
                string folder = Path.GetFullPath(v.Folder).TrimEnd('\\');
                if (string.IsNullOrEmpty(RelativeTo(folder, plan.ScenariosRoot)) || !searched.Add(folder)) continue;
                Phase(progress, "車両フォルダのほかの車両を探しています");
                foreach (var f in FindVehicleFiles(folder, token))
                {
                    if (!seen.Add(f)) continue;
                    found.Add(new PublishVehicleChoice
                    {
                        VehicleFile = f, Folder = v.Folder, Rel = RelativeTo(f, plan.ScenariosRoot) ?? f, Include = false, Found = true,
                    });
                }
            }
            vehicles.AddRange(found.OrderBy(x => x.Rel, StringComparer.OrdinalIgnoreCase));
            return found.Count;
        }

        /// <summary>選んだ車両を、車両を公開するときと同じ手順で加える。</summary>
        public static void AddVehicles(PublishPlan plan, IEnumerable<PublishVehicleChoice> vehicles, CancellationToken token = default,
                                       IProgress<ScanProgress> progress = null)
        {
            foreach (var c in vehicles.Where(x => x.Include))
            {
                string folder = c.Folder;
                if (!IsUnder(folder, plan.ScenariosRoot))
                {
                    plan.Warnings.Add($"車両 {c.VehicleFile} は Scenarios の外にあるため含められません。");
                    continue;
                }
                // シナリオのツリーの中の車両の部分は、途中で「(上で展開済み)」になっていることがあるので、車両だけを調べ直す
                var root = NewScanner(plan, token, progress).ScanRoot(c.VehicleFile);
                AddVehicle(plan, root, folder);
                AddUnreferenced(plan, folder, true, token);
                AddFolderChain(plan, RelativeTo(folder, plan.ScenariosRoot));
            }
            plan.EndSession();
        }

        // ------------------------------------------------------------------
        // 共通
        // ------------------------------------------------------------------

        /// <summary>
        /// ツリーのファイルを加える。Scenarios 直下のフォルダが own に無いものは外部(数だけ数える)。
        /// skipVehicles なら、シナリオから読まれる車両の部分は飛ばす(車両は選んでから加える)。
        /// </summary>
        private static void AddTree(PublishPlan plan, RefNode node, HashSet<string> own, bool? skipVehicles)
        {
            if (skipVehicles == true && node.Kind == FileKind.Vehicle && node.Parent?.Kind == FileKind.Scenario) return;
            if (node.Kind != FileKind.Folder && node.FullPath != null && node.FullPath.IndexOfAny(Path.GetInvalidPathChars()) < 0)
            {
                // .x のテクスチャが見つからないものは知らせない(大抵は、どの面にも使っていないマテリアルの画像)
                if (!node.Exists && node.Parent?.Kind == FileKind.Model) { }
                else if (!node.Exists)
                {
                    string src = node.Parent != null ? $"(参照元: {Short(plan, node.Parent.FullPath)} {node.Line} 行目)" : "";
                    AddWarning(plan, $"見つからないファイル: {Short(plan, node.FullPath)}{src}");
                }
                else
                {
                    string rel = RelativeTo(node.FullPath, plan.ScenariosRoot);
                    if (rel == null)
                        AddWarning(plan, $"Scenarios の外のファイル(含められません): {node.FullPath}");
                    else if (!own.Contains(TopFolder(rel)))
                    {
                        string top = TopFolder(rel);
                        var ext = plan.Externals.FirstOrDefault(e => e.Name.Equals(top, StringComparison.OrdinalIgnoreCase));
                        if (ext == null) plan.Externals.Add(ext = new PublishExternal { Name = top });
                        ext.Files++;
                    }
                    else
                    {
                        if (!plan.Items.TryGetValue(rel, out var item))
                            plan.Items[rel] = item = new PublishItem { Source = node.FullPath, Rel = rel, Size = SizeOf(node.FullPath) };
                        item.Referenced = true;
                        item.Checked = true;
                        // 推定したファイルの印は「式から推定: 式」(マップ自身の「式から推定したファイル N 件」は対象外)
                        if (node.Note != null && node.Note.StartsWith(GuessedNotePrefix)) item.Note = node.Note;
                        if (node.Kind == FileKind.Model && node.Note != null && node.Note.Contains("テクスチャは未確認"))
                            plan.UncheckedModels.Add(rel); // 知らせは1行にまとめる(PublishPlan.AllWarnings)
                        if (IsSelfContainedPlugin(node)) AddPluginFolder(plan, node, own);
                    }
                }
            }
            foreach (var c in node.Children) AddTree(plan, c, own, skipVehicles);
        }

        /// <summary>マップの式から推定したファイルに RefScanner が付ける補足の始まり。</summary>
        internal const string GuessedNotePrefix = "式から推定:";

        /// <summary>知らせるときのパス: Scenarios の中なら Scenarios からの相対パス(短くして読みやすく)。</summary>
        private static string Short(PublishPlan plan, string path) => RelativeTo(path, plan.ScenariosRoot) ?? path;

        private static void AddWarning(PublishPlan plan, string w)
        {
            if (!plan.Warnings.Contains(w)) plan.Warnings.Add(w);
        }

        /// <summary>フォルダの中の、読み込まれていないファイル(Readme など)を、チェックを外した状態で加える。</summary>
        private static void AddUnreferenced(PublishPlan plan, string folder, bool recursive, CancellationToken token)
        {
            if (!Directory.Exists(folder)) return;
            // 大きさは列挙したときに一緒に分かるので、ファイルごとに問い合わせ直さない
            IEnumerable<FileInfo> files = recursive
                ? FileWalker.EnumerateFileInfos(folder, token, ascendingSubfolders: true)
                : FileWalker.SafeInfo(() => new DirectoryInfo(folder).EnumerateFiles()); // そのフォルダの直下だけ
            int n = 0;
            foreach (var fi in files)
            {
                if ((++n & 255) == 0) token.ThrowIfCancellationRequested();
                string f = fi.FullName;
                string rel = RelativeTo(f, plan.ScenariosRoot);
                if (rel == null || plan.Items.ContainsKey(rel)) continue;
                long size;
                try { size = fi.Length; } catch (Exception) { size = 0; }
                plan.Items[rel] = new PublishItem { Source = f, Rel = rel, Size = size };
            }
        }

        /// <summary>Scenarios から車両フォルダまでの間のフォルダを、空でも作るフォルダとして加える。</summary>
        private static void AddFolderChain(PublishPlan plan, string rel)
        {
            if (string.IsNullOrEmpty(rel)) return;
            var parts = rel.Split('\\');
            for (int i = 1; i <= parts.Length; i++) plan.Folders.Add(string.Join("\\", parts.Take(i)));
        }

        /// <summary>利用者が選んだファイルを、まとめ先の destRel(Scenarios からの相対パスのフォルダ。"" は Scenarios 直下)に加える。</summary>
        public static PublishItem AddManualFile(PublishPlan plan, string file, string destRel)
        {
            string rel = string.IsNullOrEmpty(destRel) ? Path.GetFileName(file) : destRel.TrimEnd('\\') + "\\" + Path.GetFileName(file);
            var item = new PublishItem { Source = Path.GetFullPath(file), Rel = rel, Manual = true, Checked = true, Size = SizeOf(file) };
            plan.Items[rel] = item;
            return item;
        }

        /// <summary>利用者が選んだフォルダを、中身ごと destRel の下に加える。加えた数を返す。</summary>
        public static int AddManualFolder(PublishPlan plan, string folder, string destRel)
        {
            string name = new DirectoryInfo(folder).Name;
            string baseRel = string.IsNullOrEmpty(destRel) ? name : destRel.TrimEnd('\\') + "\\" + name;
            int n = 0;
            plan.Folders.Add(baseRel);
            foreach (var f in EnumerateFiles(folder))
            {
                string sub = RelativeTo(f, folder);
                string rel = baseRel + "\\" + sub;
                plan.Items[rel] = new PublishItem { Source = f, Rel = rel, Manual = true, Checked = true, Size = SizeOf(f) };
                n++;
            }
            return n;
        }

        private static long SizeOf(string f)
        {
            try { return new FileInfo(f).Length; } catch (Exception) { return 0; }
        }

        // ------------------------------------------------------------------
        // コピー
        // ------------------------------------------------------------------

        /// <summary>まとめ先の Scenarios フォルダ。</summary>
        public static string OutputScenarios(string outputDir) => Path.Combine(outputDir, ScenariosFolderName);

        /// <summary>まとめ先が使えるか(使えなければ理由)。元の Scenarios の中は不可。</summary>
        public static string CheckOutput(PublishPlan plan, string outputDir)
        {
            if (string.IsNullOrWhiteSpace(outputDir)) return "まとめる先のフォルダを指定してください。";
            string full = Path.GetFullPath(outputDir);
            if (IsUnder(full, plan.ScenariosRoot) || IsUnder(plan.ScenariosRoot, full))
                return "まとめる先に、元の Scenarios フォルダの中(またはそれを含むフォルダ)は使えません。";
            return null;
        }

        /// <summary>まとめ先の Scenarios フォルダに、もうファイルがあるか。</summary>
        public static bool OutputHasFiles(string outputDir)
        {
            string s = OutputScenarios(outputDir);
            return Directory.Exists(s) && Directory.EnumerateFileSystemEntries(s).Any();
        }

        /// <summary>
        /// チェックしたファイルを まとめ先\Scenarios\相対パス にコピーし、空のフォルダ(上の階層・「_が必要です」)を作る。
        /// 同じ名前のファイルは上書きする。戻り値はコピーした数。
        /// </summary>
        public static int Copy(PublishPlan plan, string outputDir, IProgress<int> progress = null, CancellationToken token = default)
        {
            string err = CheckOutput(plan, outputDir);
            if (err != null) throw new InvalidOperationException(err);
            string outRoot = OutputScenarios(outputDir);
            Directory.CreateDirectory(outRoot);
            foreach (var d in plan.Folders) Directory.CreateDirectory(Path.Combine(outRoot, d));
            foreach (var e in plan.Externals.Where(x => x.AddPlaceholder)) Directory.CreateDirectory(Path.Combine(outRoot, e.PlaceholderName));
            int n = 0;
            var items = plan.CheckedItems.OrderBy(i => i.Rel, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var item in items)
            {
                token.ThrowIfCancellationRequested();
                string dest = Path.Combine(outRoot, item.Rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(item.Source, dest, true);
                n++;
                if (progress != null && (n % 10 == 0 || n == items.Count)) progress.Report(n);
            }
            return n;
        }

        /// <summary>まとめる内容の一覧(確認用・コマンドラインの出力)。</summary>
        public static string Describe(PublishPlan plan)
        {
            var sb = new StringBuilder();
            var chk = plan.CheckedItems.ToList();
            sb.AppendLine($"元の Scenarios: {plan.ScenariosRoot}");
            sb.AppendLine($"まとめるファイル: {chk.Count} 個({chk.Sum(i => i.Size) / 1024.0 / 1024.0:F1} MB)、読み込まれていないファイル(含めない) {plan.Items.Values.Count(i => !i.Checked)} 個");
            sb.AppendLine();
            sb.AppendLine("■ 外部(含めない)");
            if (plan.Externals.Count == 0) sb.AppendLine("  ありません");
            foreach (var e in plan.Externals.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                sb.AppendLine($"  {e.Name}(参照 {e.Files} 件)" + (e.AddPlaceholder ? $" → 空のフォルダ「{e.PlaceholderName}」を付ける" : ""));
            sb.AppendLine();
            sb.AppendLine("■ 知らせること");
            var warnings = plan.AllWarnings();
            if (warnings.Count == 0) sb.AppendLine("  ありません");
            foreach (var w in warnings) sb.AppendLine(w.StartsWith("  ") ? "    " + w : "  ・" + w);
            sb.AppendLine();
            sb.AppendLine("■ ファイル([x] まとめる / [ ] 含めない)");
            foreach (var i in plan.Items.Values.OrderBy(x => x.Rel, StringComparer.OrdinalIgnoreCase))
                sb.AppendLine($"  [{(i.Checked ? "x" : " ")}] {i.Rel}" + (i.Manual ? "  (追加)" : !i.Referenced ? "  (読み込まれていない)" : "")
                              + (i.PluginFolder ? "  (プラグインのフォルダ)" : "") + (i.Note != null ? "  " + i.Note : ""));
            return sb.ToString();
        }
    }
}
