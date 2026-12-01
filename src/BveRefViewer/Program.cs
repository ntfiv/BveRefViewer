using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace BveRefViewer
{
    internal static class Program
    {
        /// <summary>
        /// 起動時の引数にファイルパスがあれば、それを最初に読み込む
        /// (exeにシナリオ/車両ファイルをドラッグ&ドロップして起動できるように)。
        ///
        /// 「BveRefViewer.exe --dump 入力ファイル 出力ファイル」で、画面を出さずに
        /// 参照ツリーをテキストに書き出す(動作確認・差分比較用)。後ろに --textures を付けると .x のテクスチャも確認する。
        /// </summary>
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length >= 3 && args[0] == "--dump")
                return Dump(args[1], args[2], Array.IndexOf(args, "--textures") >= 0, Array.IndexOf(args, "--unref") >= 0,
                            Array.IndexOf(args, "--stats") >= 0);

            // 「--dcguide 入力 出力.txt [--target 方式] [--ref 参考にする設定]」: 気動車車両パック最新版への直し方を書き出す
            // (ファイルは書き換えない)。
            // --target を付けると、古いブレーキ DLL の設定を移す先の方式をそれにする(画面で選び直すのと同じ)
            if (args.Length >= 3 && args[0] == "--dcguide")
            {
                int ti = Array.IndexOf(args, "--target");
                int ri = Array.IndexOf(args, "--ref");
                return DcGuide(args[1], args[2],
                                ti >= 0 && ti + 1 < args.Length ? args[ti + 1].ToUpperInvariant() : null,
                                ri >= 0 && ri + 1 < args.Length ? args[ri + 1] : null);
            }

            // 「--publish vehicle 車両フォルダ 報告.txt [--out まとめ先] [--scenarios Scenariosフォルダ]」
            // 「--publish route 報告.txt [--out まとめ先] [--with-vehicles [--found-vehicles]] シナリオ…」: 公開用にまとめる内容を書き出す
            // (--found-vehicles は、車両フォルダにあるほかの車両ファイルも含める)
            // (--out を付けるとコピーもする。確認用。画面の「公開用にまとめる」と同じ既定のチェックでまとめる)
            if (args.Length >= 3 && args[0] == "--publish")
                return PublishCli(args);

            // 「--memory 出力.txt シナリオ…」: BVE6 のメモリーの見積もり(種類ごと)を書き出す(見積もりの確認用。実測と比べる)
            if (args.Length >= 3 && args[0] == "--memory")
                return MemoryCli(args[1], args.Skip(2).ToArray());

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 「--shot 入力 出力.png [選択するファイル名の一部 または -] [動作] [--textures]」:
            // 画面を画像に保存して終了(表示確認用)。動作は次のどれか。
            //   parent: 選んだファイルの参照元の行を表示してから撮る
            //   during: 読み込み開始の約1秒後(読み込み中の表示)を撮る
            //   cancel: 約1秒後にキャンセルし、終わってから撮る
            //   summary: 「概要」タブを表示して撮る
            //   tab数字: その番号のタブ(0始まり。0=参照ツリー、2=一覧(車両)、3=一覧(路線))を表示して撮る
            //   reload-cancel: 読み込み完了後に再読み込みし、0.5秒後にキャンセルして撮る(前の表示が残るか)
            //   about: バージョン情報の画面を開いて撮る(後ろのウインドウのタイトルも入れる)
            if (args.Length >= 3 && args[0] == "--shot")
            {
                MainForm.TestMode = true;
                MainForm.TexturesOverride = Array.IndexOf(args, "--textures") >= 0; // 保存された設定に左右されないように
                string select = args.Length >= 4 && args[3] != "-" ? args[3] : null;
                string action = args.Length >= 5 ? args[4] : null;
                var form = new MainForm(args[1]);
                form.Shown += (s, e) =>
                {
                    var started = System.Diagnostics.Stopwatch.StartNew();
                    bool cancelled = false;
                    var t = new Timer { Interval = 200 };
                    t.Tick += (s2, e2) =>
                    {
                        long ms = started.ElapsedMilliseconds;
                        if (action == "cancel" && !cancelled && ms >= 1000) { form.CancelLoadForTest(); cancelled = true; return; }
                        if (action == "reload-cancel" && !cancelled)
                        {
                            if (form.IsLoading || ms < 800) return;
                            form.ReloadForTest();
                            var c = new Timer { Interval = 500 };
                            c.Tick += (s3, e3) => { c.Stop(); form.CancelLoadForTest(); };
                            c.Start();
                            cancelled = true;
                            started.Restart();
                            return;
                        }
                        bool ready = action == "during" ? ms >= 1000 : (!form.IsLoading && ms >= 800);
                        if (!ready && ms < 120000) return;
                        t.Stop();
                        if (select != null) form.SelectByName(select);
                        if (action == "parent") form.GoToParentLine();
                        if (action == "summary") form.ShowSummaryTabForTest();
                        if (action != null && action.StartsWith("tab") && int.TryParse(action.Substring(3), out int tabNo)) form.ShowTabForTest(tabNo);
                        Application.DoEvents();
                        if (action == "dcguide") form.ShowDcFixGuideForTest(args[2]); // 直し方の画面を撮る
                        else if (action == "publish") form.ShowPublishForTest(args[2]); // 公開用にまとめる画面を撮る
                        else if (action == "publish-during") form.ShowPublishForTest(args[2], "during"); // 調べている途中
                        else if (action == "publish-cancel") form.ShowPublishForTest(args[2], "cancel"); // 途中でキャンセル
                        else if (action == "about") form.ShowAboutForTest(args[2]); // バージョン情報の画面を撮る
                        else form.SaveScreenshot(args[2]);
                        form.Close();
                    };
                    t.Start();
                };
                Application.Run(form);
                return 0;
            }
            // 想定外のエラーでもアプリごと落とさず、内容を表示して操作を続けられるようにする
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
                MessageBox.Show("エラーが起きました:\r\n" + e.Exception.Message, AppInfo.Title,
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Application.Run(new MainForm(args.Length > 0 ? args[0] : null));
            return 0;
        }

        /// <summary>unref: 画面の「未参照ファイル」タブと同じ探し方で、未参照ファイルの数も書く(確認・測定用)。</summary>
        private static int Dump(string input, string output, bool textures, bool unref = false, bool stats = false)
        {
            var scanner = new RefScanner { CheckTextures = textures };
            var root = scanner.ScanRoot(input);
            var dc = DcPackAnalysis.Run(root); // 気動車車両パックの照合(車両に警告を付けるので、ツリーを書き出す前に)
            RefNode.CountProblems(root);       // 配下の問題の数(警告を付け終えてから数える)
            var sb = new StringBuilder();
            void Write(RefNode n, int depth)
            {
                sb.Append(new string(' ', depth * 2)).Append(MainForm.NodeText(n));
                if (n.Line > 0) sb.Append("   <").Append(n.Line).Append("行目");
                if (n.Section != null) sb.Append(" [").Append(n.Section).Append(']');
                if (n.Line > 0) sb.Append('>');
                if (n.External) sb.Append("   {外部}");
                if (n.VehicleRoot != null) sb.Append("   {車両フォルダ: ").Append(n.VehicleRoot).Append('}');
                sb.AppendLine();
                foreach (var w in n.Warnings.Skip1()) sb.Append(new string(' ', depth * 2 + 4)).AppendLine("⚠ " + w);
                foreach (var c in n.Children) Write(c, depth + 1);
            }
            Write(root, 0);
            sb.AppendLine();
            sb.Append(DataSummary.Build(root, DataSummary.LoadLibraryDefs(), dc).Report());
            if (unref)
            {
                var u = MainForm.FindUnreferenced(root, default, null);
                sb.AppendLine();
                sb.AppendLine($"■ 未参照ファイル: {u.Items.Count:#,0} 件" + (u.Truncated ? $"(上限 {MainForm.UnrefLimit:#,0} 件で打ち切り)" : ""));
                foreach (var it in u.Items.Take(20)) sb.AppendLine("  " + it.Node.FullPath);
            }
            if (stats)
            {
                sb.AppendLine();
                sb.AppendLine("■ 読み込み: " + IoStats.Describe(scanner.Session));
            }
            File.WriteAllText(output, sb.ToString(), new UTF8Encoding(true));
            return 0;
        }

        private static int MemoryCli(string output, string[] scenarios)
        {
            var inv = OptimizeInventory.Scan(scenarios, System.Threading.CancellationToken.None, true);
            var sb = new StringBuilder();
            foreach (var s in scenarios) sb.AppendLine("シナリオ: " + s);
            sb.AppendLine($"メモリーの見積もり(BVE6): {Fmt.MB(inv.TotalMem)}(BVE 本体・ATS プラグインの分は含まない)");
            foreach (var c in inv.ByCategory()) if (c.Mem != 0 || c.Count != 0) sb.AppendLine($"  {c.Name}: {c.Count:#,0} 個、{Fmt.MB(c.Mem)}");
            int listed = inv.Files.Values.Count(f => f.ListedOnly);
            sb.AppendLine($"  (リストに書いてあるだけで置かないもの {listed:#,0} 個、{Fmt.MB(inv.Files.Values.Where(f => f.ListedOnly).Sum(f => f.EstMem))})");
            var near = inv.Files.Values.Where(f => f.Kind == FileKind.Model && f.NearStart).ToList();
            sb.AppendLine($"  (始まりの近くに置く .x {near.Count:#,0} 個)");
            sb.AppendLine($"  マップの文 {inv.MapStatements:#,0} 個、置いた数 {inv.MapPuts:#,0}");
            File.WriteAllText(output, sb.ToString(), new UTF8Encoding(true));
            return 0;
        }

        private static int PublishCli(string[] args)
        {
            string Opt(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
            var flags = new[] { "--out", "--scenarios", "--optimize-setting", "--no-optimize" };
            // 位置引数(オプションとその値を除いたもの)
            var pos = args.Skip(1).Where((a, i) => !a.StartsWith("--") && !(i > 0 && flags.Contains(args[i]))).ToList();
            string outDir = Opt("--out");
            PublishPlan plan;
            string report;
            if (args[1] == "vehicle")
            {
                string folder = Path.GetFullPath(pos[1]);
                report = pos[2];
                string scen = Opt("--scenarios") ?? Publisher.FindScenariosRoot(folder);
                if (scen == null) { File.WriteAllText(report, "Scenarios フォルダが見つかりません(--scenarios で指定してください)", new UTF8Encoding(true)); return 1; }
                plan = Publisher.BuildVehicle(folder, scen);
            }
            else
            {
                report = pos[1];
                plan = Publisher.BuildRoute(pos.Skip(2).Select(Path.GetFullPath).ToList());
                if (Array.IndexOf(args, "--with-vehicles") >= 0)
                {
                    var vehicles = Publisher.VehiclesOf(plan);
                    // --found-vehicles: 車両フォルダのほかの車両も含める(画面では既定でチェックを外している車両)
                    if (Array.IndexOf(args, "--found-vehicles") >= 0)
                    {
                        Publisher.AddFoundVehicles(plan, vehicles);
                        foreach (var v in vehicles) v.Include = true;
                    }
                    Publisher.AddVehicles(plan, vehicles);
                }
                plan.EndSession();
            }
            var sb = new StringBuilder(Publisher.Describe(plan));
            if (plan.BveExVehicleFolders.Count > 0)
                sb.Insert(0, "BveEX を使う車両: " + string.Join("、", plan.BveExVehicleFolders) + "\r\n\r\n");
            if (Array.IndexOf(args, "--stats") >= 0)
                sb.Insert(0, "読み込み: " + IoStats.Describe() + $"、キャッシュから返した {plan.SessionHits:#,0} 回・読んで作った {plan.SessionMisses:#,0} 回" + Environment.NewLine + Environment.NewLine);
            if (outDir != null)
            {
                int n = Publisher.Copy(plan, outDir);
                // --optimize: まとめたあとに最適化する(--optimize-setting で処理を選ぶ。書き方は OptimizeOptions.ToSetting)
                if (Array.IndexOf(args, "--optimize") >= 0)
                {
                    // --no-optimize フォルダ(Scenarios からの相対パス): その下のファイルを「最適化しない」にする(画面の右クリックと同じ)
                    string noOpt = Opt("--no-optimize");
                    if (noOpt != null)
                        foreach (var item in plan.Items.Values.Where(x => x.Rel.StartsWith(noOpt.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
                            item.NoOptimize = true;
                    var opts = OptimizeOptions.FromSetting(Opt("--optimize-setting"));
                    var result = FileOptimizer.Run(plan, outDir, opts, null, System.Threading.CancellationToken.None);
                    // 画面の「完了しました」と同じ文(適用した最適化と前後の結果)
                    sb.Insert(0, "最適化の設定: " + opts.ToSetting() + "\r\n\r\n" +
                                 PublishDoneForm.BuildText(n, Publisher.OutputScenarios(outDir), opts, result) + "\r\n");
                }
                sb.Insert(0, $"コピーした: {n} 個 → {Publisher.OutputScenarios(outDir)}\r\n\r\n");
            }
            File.WriteAllText(report, sb.ToString(), new UTF8Encoding(true));
            return 0;
        }

        private static int DcGuide(string input, string output, string target, string reference)
        {
            var root = new RefScanner().ScanRoot(input);
            var dc = DcPackAnalysis.Run(root);
            var plan = DcFixGuide.Build(dc);
            if ((target != null || reference != null) && plan.Conversions.Count > 0)
            {
                var refIni = reference != null ? IniFile.Load(Path.GetFullPath(reference)) : null;
                foreach (var c in plan.Conversions)
                {
                    if (target != null) c.Target = target;
                    if (refIni != null) c.Reference = refIni;
                }
                plan.Rebuild();
            }
            var sb = new StringBuilder();
            if (dc.Count == 0) sb.AppendLine("気動車車両パックを使う車両がありません。");
            else if (dc.All(v => v.LatestOk)) sb.AppendLine("すべての車両が最新版で読み込める見込みです。直す必要はありません。");
            else sb.Append(plan.Describe());
            File.WriteAllText(output, sb.ToString(), new UTF8Encoding(true));
            return 0;
        }

        /// <summary>先頭(ツリー表示に既に出ている警告)を除いた残りの警告。</summary>
        private static System.Collections.Generic.IEnumerable<string> Skip1(this System.Collections.Generic.List<string> list)
        {
            for (int i = 1; i < list.Count; i++) yield return list[i];
        }
    }
}
