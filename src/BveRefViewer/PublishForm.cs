using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BveRefViewer
{
    /// <summary>
    /// 公開用にまとめる画面。車両(車両フォルダ)か路線(シナリオ、車両も含められる)を選んで調べ、
    /// 読み込まれるファイルをチェック付きのフォルダツリーで確かめてから、まとめ先の Scenarios フォルダにコピーする。
    /// </summary>
    internal sealed class PublishForm : Form
    {
        /// <summary>画面の名前(ツールバーのボタンも同じ)。</summary>
        internal const string Title = "路線(シナリオ)/車両を公開用にまとめる";

        private readonly RadioButton rbVehicle = new RadioButton { Text = "車両をまとめる", AutoSize = true, Checked = true, Margin = new Padding(3, 5, 12, 3) };
        private readonly RadioButton rbRoute = new RadioButton { Text = "路線(シナリオ)をまとめる(車両も含められます)", AutoSize = true, Margin = new Padding(3, 5, 3, 3) };
        private readonly TextBox txtOut = new TextBox { Dock = DockStyle.Fill };
        private readonly Button btnOut = new Button { Text = "参照...", AutoSize = true };
        private readonly TextBox txtTarget = new TextBox { Dock = DockStyle.Fill, ReadOnly = true };
        private readonly Button btnTarget = new Button { Text = "車両フォルダを選ぶ...", AutoSize = true };
        private readonly Button btnScan = new Button { Text = "調べ直す", AutoSize = true, Enabled = false };
        private readonly Label lblStatus = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 6, 3, 3) };

        private readonly PublishTree tree = new PublishTree { Dock = DockStyle.Fill, CheckBoxes = true, HideSelection = false };
        private readonly CheckedListBox lstExternal = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
        // 除外されたファイル(フォルダにあるが読み込まれていないもの)。後からチェックを付けたものは青で「まとめる」と出す
        private readonly ListBox lstExcluded = new ListBox
        {
            Dock = DockStyle.Fill, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, HorizontalScrollbar = true,
        };
        private readonly GroupBox excludedBox = new GroupBox { Dock = DockStyle.Fill, Padding = new Padding(6) };
        private readonly TextBox txtWarnings = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            BackColor = SystemColors.Window,
        };
        private readonly Button btnAddFile = new Button { Text = "ファイルを追加...", AutoSize = true, Enabled = false };
        private readonly Button btnAddFolder = new Button { Text = "フォルダを追加...", AutoSize = true, Enabled = false };
        private readonly Label lblSum = new Label { AutoSize = true, Margin = new Padding(12, 3, 12, 3) };
        private readonly Button btnPublish = new Button
        {
            Text = "まとめる", AutoSize = true, Enabled = false, Font = new Font("Yu Gothic UI", 10.5F, FontStyle.Bold),
            MinimumSize = new Size(130, 36), Margin = new Padding(12, 3, 3, 3),
        };
        private readonly Button btnClose = new Button { Text = "閉じる", AutoSize = true, DialogResult = DialogResult.Cancel };
        // チェックを入れると、する処理を選ぶ画面(OptimizeForm)を開く。まとめたあとに、まとめ先のファイルを最適化する
        private readonly CheckBox chkOptimize = new CheckBox { Text = "ファイルを最適化する", AutoSize = true, Checked = false, Margin = new Padding(12, 3, 3, 3) };
        private OptimizeOptions optimizeOptions = OptimizeOptions.FromSetting(MainForm.ReadSetting("Optimize"));
        private bool settingOptimize;
        private readonly ToolTip toolTip = new ToolTip();
        // 調べている・まとめているあいだだけ出す
        private readonly ProgressBar progressBar = new ProgressBar
        {
            Width = 220, Height = 18, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30, Visible = false, Margin = new Padding(12, 3, 3, 3),
        };
        private readonly Button btnCancel = new Button { Text = "キャンセル", AutoSize = true, Visible = false };
        private Stopwatch busyWatch;

        private PublishPlan plan;
        private string vehicleFolder;
        private List<string> scenarioFiles = new List<string>();
        private CancellationTokenSource cts;
        private bool updatingChecks;

        /// <summary>調べている・コピーしている途中か(確認用の画面撮影で待つのに使う)。</summary>
        internal bool Busy { get; private set; }

        /// <summary>確認用(--shot): キャンセルを押したのと同じ動作。</summary>
        internal void CancelForTest() => btnCancel.PerformClick();

        private static readonly Color UnreferencedColor = Color.FromArgb(128, 128, 128);
        private static readonly Color ManualColor = Color.FromArgb(0, 90, 190);

        /// <summary>initialFile: いま開いているファイル(車両ならその車両フォルダ、シナリオならそのシナリオを最初の対象にする)。</summary>
        public PublishForm(string initialFile = null)
        {
            Text = Title;
            Size = new Size(1100, 760);
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Yu Gothic UI", 9F);
            MinimizeBox = false;
            ShowInTaskbar = false;
            CancelButton = btnClose;

            // 上: 種類・まとめる先・対象
            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Padding = new Padding(8, 8, 8, 4) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            Label L(string t) => new Label { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 6, 3) };
            var modes = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            modes.Controls.AddRange(new Control[] { rbVehicle, rbRoute });
            top.Controls.Add(L("まとめる種類:"), 0, 0);
            top.Controls.Add(modes, 1, 0);
            top.SetColumnSpan(modes, 3);
            top.Controls.Add(L("まとめる先:"), 0, 1);
            top.Controls.Add(txtOut, 1, 1);
            top.Controls.Add(btnOut, 2, 1);
            top.SetColumnSpan(btnOut, 2);
            top.Controls.Add(L("対象:"), 0, 2);
            top.Controls.Add(txtTarget, 1, 2);
            top.Controls.Add(btnTarget, 2, 2);
            top.Controls.Add(btnScan, 3, 2);
            top.Controls.Add(lblStatus, 1, 3);
            top.SetColumnSpan(lblStatus, 3);
            lblStatus.Text = "まとめる先と対象を選んでください。まとめ先には「Scenarios」フォルダを作り、その中に元と同じ形で置きます。";

            // 中: ツリー(左)と、外部・除外されたファイル・知らせること(右)
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
            var treeBox = new GroupBox
            {
                Text = "まとめるファイル(灰色は読み込まれていないもの。フォルダ名をダブルクリックで中をすべてチェック)",
                Dock = DockStyle.Fill, Padding = new Padding(6),
            };
            treeBox.Controls.Add(tree);
            split.Panel1.Controls.Add(treeBox);
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1 };
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 35));
            var extBox = new GroupBox { Text = "外部(含めません。チェックすると「名前_が必要です」の空フォルダを付けます)", Dock = DockStyle.Fill, Padding = new Padding(6) };
            extBox.Controls.Add(lstExternal);
            excludedBox.Controls.Add(lstExcluded);
            var warnBox = new GroupBox { Text = "確認してほしいこと", Dock = DockStyle.Fill, Padding = new Padding(6) };
            warnBox.Controls.Add(txtWarnings);
            right.Controls.Add(extBox, 0, 0);
            right.Controls.Add(excludedBox, 0, 1);
            right.Controls.Add(warnBox, 0, 2);
            split.Panel2.Controls.Add(right);
            ShowExcludedTitle(0);

            // 下: 追加・まとめる(縦は真ん中にそろえる。「まとめる」は大きめ)
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6), WrapContents = false };
            bottom.Controls.AddRange(new Control[] { btnAddFile, btnAddFolder, lblSum, progressBar, btnCancel, btnPublish, btnClose, chkOptimize });
            foreach (Control c in bottom.Controls) c.Anchor = AnchorStyles.Left;
            toolTip.SetToolTip(lstExcluded, "フォルダにあるが、車両・路線から読み込まれていないファイル。\r\nツリーでチェックを付けたものは青で「まとめる」と出ます。");

            Controls.Add(split);
            Controls.Add(top);
            Controls.Add(bottom);
            Load += (s, e) => split.SplitterDistance = (int)(split.Width * 0.6);

            rbVehicle.CheckedChanged += (s, e) => ModeChanged();
            btnOut.Click += (s, e) => ChooseOutput();
            btnTarget.Click += (s, e) => ChooseTarget();
            btnScan.Click += async (s, e) => await ScanAsync();
            btnAddFile.Click += (s, e) => AddFiles();
            btnAddFolder.Click += (s, e) => AddFolder();
            btnPublish.Click += async (s, e) => await PublishAsync();
            chkOptimize.CheckedChanged += (s, e) =>
            {
                if (settingOptimize || !chkOptimize.Checked) return;
                // チェックを入れたら、する処理を選ぶ。キャンセルか、何も選ばなければチェックを外す
                using (var f = new OptimizeForm(optimizeOptions))
                {
                    bool ok = f.ShowDialog(this) == DialogResult.OK && f.Options != null && f.Options.Any;
                    if (ok)
                    {
                        optimizeOptions = f.Options;
                        MainForm.WriteSetting("Optimize", optimizeOptions.ToSetting());
                    }
                    else
                    {
                        settingOptimize = true;
                        chkOptimize.Checked = false;
                        settingOptimize = false;
                    }
                }
            };
            btnCancel.Click += (s, e) =>
            {
                cts?.Cancel();
                btnCancel.Enabled = false;
                lblStatus.Text = "キャンセルしています…";
            };
            tree.AfterCheck += Tree_AfterCheck;
            // 右クリック: 「最適化しない」(ファイル、またはフォルダの下のすべて)
            var treeMenu = new ContextMenuStrip();
            var miNoOptimize = new ToolStripMenuItem("最適化しない");
            treeMenu.Items.Add(miNoOptimize);
            tree.ContextMenuStrip = treeMenu;
            tree.NodeMouseClick += (s, e) => { if (e.Button == MouseButtons.Right) tree.SelectedNode = e.Node; };
            treeMenu.Opening += (s, e) =>
            {
                var items = plan == null || Busy ? new List<PublishItem>() : ItemsOf(tree.SelectedNode, out var folder);
                if (plan == null || Busy || tree.SelectedNode == null || (items.Count == 0 && !(tree.SelectedNode.Tag is string))) { e.Cancel = true; return; }
                miNoOptimize.Checked = items.Count > 0 && items.All(i => i.NoOptimize);
            };
            miNoOptimize.Click += (s, e) => ToggleNoOptimize(tree.SelectedNode);
            tree.BeforeExpand += (s, e) => PopulateChildren(e.Node);
            tree.FolderDoubleClick += CheckAllInFolder;
            lstExcluded.ItemHeight = Math.Max(lstExcluded.ItemHeight, TextRenderer.MeasureText("あ", Font).Height + 2);
            lstExcluded.DrawItem += LstExcluded_DrawItem;
            lstExcluded.MouseDoubleClick += (s, e) =>
            {
                int i = lstExcluded.IndexFromPoint(e.Location);
                if (i >= 0 && lstExcluded.Items[i] is PublishItem item) RevealFile(item);
            };
            lstExcluded.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && lstExcluded.SelectedItem is PublishItem item) { RevealFile(item); e.Handled = true; }
            };
            lstExternal.ItemCheck += (s, e) =>
            {
                if (lstExternal.Items[e.Index] is ExternalEntry x) x.Ext.AddPlaceholder = e.NewValue == CheckState.Checked;
            };
            FormClosing += (s, e) => cts?.Cancel();

            if (initialFile != null) Shown += async (s, e) => await StartFrom(initialFile);
        }

        /// <summary>いま開いているファイルから始める(車両ならその車両フォルダ、シナリオならそのシナリオ)。</summary>
        private async Task StartFrom(string file)
        {
            if (!File.Exists(file)) return;
            if (Publisher.IsScenarioFile(file))
            {
                rbRoute.Checked = true;
                scenarioFiles = new List<string> { Path.GetFullPath(file) };
                txtTarget.Text = Path.GetFileName(file);
                await ScanAsync();
                return;
            }
            var kind = RefScanner.DetectKind(file, null, FileKind.Unknown);
            if (kind == FileKind.Vehicle)
            {
                rbVehicle.Checked = true;
                // 車両フォルダ(参照の半数以上が収まるフォルダ)
                SetBusy(true, "車両フォルダを調べています…");
                try
                {
                    var node = await Task.Run(() => new RefScanner().ScanRoot(file));
                    vehicleFolder = node.VehicleRoot ?? Path.GetDirectoryName(file);
                }
                finally { SetBusy(false, null); }
                txtTarget.Text = vehicleFolder;
                await ScanAsync();
            }
        }

        private void ModeChanged()
        {
            btnTarget.Text = rbVehicle.Checked ? "車両フォルダを選ぶ..." : "シナリオを選ぶ...";
            vehicleFolder = null;
            scenarioFiles.Clear();
            txtTarget.Text = "";
            SetPlan(null);
        }

        private void ChooseOutput()
        {
            string picked = FolderPicker.Show(this, "まとめる先のフォルダを選んでください(この中に「Scenarios」フォルダを作ります)",
                                              txtOut.Text.Length > 0 && Directory.Exists(txtOut.Text) ? txtOut.Text : null);
            if (picked != null) txtOut.Text = picked;
        }

        private async void ChooseTarget()
        {
            if (rbVehicle.Checked)
            {
                string picked = FolderPicker.Show(this, "公開する車両のフォルダを選んでください(下にある車両ファイルをすべて調べます)", vehicleFolder);
                if (picked == null) return;
                vehicleFolder = picked;
                txtTarget.Text = vehicleFolder;
            }
            else
            {
                using (var dlg = new OpenFileDialog
                {
                    Title = "公開する路線のシナリオを選んでください(複数選べます)",
                    Filter = "シナリオ (*.txt)|*.txt|すべてのファイル (*.*)|*.*",
                    Multiselect = true,
                })
                {
                    if (scenarioFiles.Count > 0) dlg.InitialDirectory = Path.GetDirectoryName(scenarioFiles[0]);
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    var notScenario = dlg.FileNames.Where(f => !Publisher.IsScenarioFile(f)).ToList();
                    if (notScenario.Count > 0)
                    {
                        MessageBox.Show(this, "シナリオファイル(BveTs Scenario)ではないものがあります:\r\n" + string.Join("\r\n", notScenario.Select(Path.GetFileName)),
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    scenarioFiles = dlg.FileNames.ToList();
                    txtTarget.Text = string.Join("  |  ", scenarioFiles.Select(Path.GetFileName));
                }
            }
            await ScanAsync();
        }

        /// <summary>対象を調べて、まとめる内容を作る。</summary>
        private async Task ScanAsync()
        {
            if (Busy) return;
            bool vehicle = rbVehicle.Checked;
            if (vehicle ? vehicleFolder == null : scenarioFiles.Count == 0) return;

            string scenariosRoot = null;
            bool askedRoot = false;
            if (vehicle)
            {
                // 車両フォルダの上の「Scenarios」。見つからなければ、どのフォルダが Scenarios にあたるかを聞く
                scenariosRoot = Publisher.FindScenariosRoot(vehicleFolder);
                if (scenariosRoot == null)
                {
                    scenariosRoot = AskScenariosRoot(vehicleFolder);
                    if (scenariosRoot == null) return;
                    askedRoot = true;
                }
            }

            cts = new CancellationTokenSource();
            var token = cts.Token;
            SetBusy(true, "調べています…(路線は数十秒かかることがあります)");
            var sp = new Progress<ScanProgress>(ShowScanProgress);
            try
            {
                List<PublishVehicleChoice> vehicles = null;
                var p = vehicle
                    ? await Task.Run(() => Publisher.BuildVehicle(vehicleFolder, scenariosRoot, token, sp), token)
                    : await Task.Run(() =>
                    {
                        var r = Publisher.BuildRoute(scenarioFiles, token, sp);
                        // シナリオが使う車両と、その車両フォルダにあるほかの車両ファイル(既定は含めない)
                        vehicles = Publisher.VehiclesOf(r);
                        Publisher.AddFoundVehicles(r, vehicles, token, sp);
                        return r;
                    }, token);
                if (!vehicle)
                {
                    // 路線: シナリオが使う車両も含めるかを聞く
                    int used = vehicles.Count(v => !v.Found);
                    if (used > 0 &&
                        MessageBox.Show(this, $"選んだシナリオは車両を {used} 両使っています。車両も含めますか?",
                            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    {
                        if (ChooseVehicles(vehicles))
                        {
                            SetBusy(true, "車両を調べています…");
                            await Task.Run(() => Publisher.AddVehicles(p, vehicles, token, sp), token);
                        }
                    }
                }
                p.EndSession(); // 調べ終わった(車両を加えないときも)
                // BveEX を使う車両は、参照をたどるだけでは関連ファイルを拾い切れないことがあるので知らせる
                if (p.BveExVehicleFolders.Count > 0)
                    MessageBox.Show(this, Publisher.BveExNotice, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                if (askedRoot)
                    p.Warnings.Insert(0, $"車両フォルダの上に「Scenarios」フォルダが無いため、選んだ {scenariosRoot} を Scenarios として扱っています" +
                                         "(まとめ先の Scenarios フォルダには、この中と同じ形で置きます)");
                SetPlan(p);
            }
            catch (OperationCanceledException)
            {
                lblStatus.Text = "調べるのをキャンセルしました。" + (plan != null ? "(前に調べた内容のままです)" : "");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "調べられませんでした: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                SetPlan(null);
            }
            finally
            {
                SetBusy(false, null);
            }
        }

        /// <summary>調べている途中の表示: 経過時間・読んだファイルと参照の数・いま読んでいるファイル。</summary>
        private void ShowScanProgress(ScanProgress p)
        {
            if (!Busy) return;
            double sec = busyWatch?.Elapsed.TotalSeconds ?? 0;
            string what = p.Phase ?? $"ファイル {p.Files:#,0} 個 / 参照 {p.References:#,0} 件";
            string cur = p.Current ?? "";
            if (cur.Length > 60) cur = "…" + cur.Substring(cur.Length - 60);
            lblStatus.Text = $"調べています… {sec:0.0} 秒   {what}   {cur}";
        }

        /// <summary>
        /// 車両フォルダの上に「Scenarios」が無いとき、どのフォルダが Scenarios にあたるかを決める。
        /// 推定したフォルダ(作者のフォルダの 1 つ上)でよいかを聞き、「いいえ」なら車両フォルダを開いた状態で選んでもらう。やめたらnull。
        /// </summary>
        private string AskScenariosRoot(string folder)
        {
            string guess = Publisher.GuessScenariosRoot(folder);
            if (guess != null)
            {
                var answer = MessageBox.Show(this, "車両フォルダの上に「Scenarios」という名前のフォルダが見つかりません。\r\n" +
                                                   "次のフォルダを Scenarios にあたるフォルダとしてまとめます。よろしいですか?\r\n\r\n" +
                                                   guess + "\r\n\r\n" +
                                                   "「いいえ」を押すと、Scenarios にあたるフォルダを選べます。",
                    Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.Yes) return guess;
                if (answer == DialogResult.Cancel) return null;
            }
            else
            {
                MessageBox.Show(this, "車両フォルダの上に「Scenarios」という名前のフォルダが見つかりません。\r\n" +
                                      "次の画面で、Scenarios にあたるフォルダを選んでください。",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            string start = folder;
            string picked;
            while ((picked = FolderPicker.Show(this, "Scenarios にあたるフォルダを選んでください", start)) != null)
            {
                if (Publisher.IsUnder(folder, picked) &&
                    !string.Equals(Path.GetFullPath(folder).TrimEnd('\\'), Path.GetFullPath(picked).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    return picked;
                MessageBox.Show(this, "車両フォルダより上のフォルダを選んでください。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                start = picked;
            }
            return null;
        }

        /// <summary>
        /// 含める車両を選ぶ。シナリオで使う車両はチェックを付け、同じ車両フォルダで見つけたほかの車両ファイルはチェックを外して並べる。
        /// 選んだらtrue。
        /// </summary>
        private bool ChooseVehicles(List<PublishVehicleChoice> vehicles)
        {
            using (var f = new Form
            {
                Text = "含める車両を選んでください", Size = new Size(720, 400), StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Font = Font,
            })
            {
                var list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
                foreach (var v in vehicles)
                    list.Items.Add(v.Rel + (v.Found ? "   (シナリオでは使っていない。同じ車両フォルダにあったもの)" : ""), v.Include);
                bool anyFound = vehicles.Any(v => v.Found);
                var note = new Label
                {
                    Dock = DockStyle.Top, AutoSize = false, Height = 44, Padding = new Padding(6, 6, 6, 4),
                    Text = anyFound
                        ? "シナリオで使う車両にチェックを付けています。同じ車両フォルダにあるほかの車両ファイルも並べました(含めるならチェックを付けてください)。"
                        : "シナリオで使う車両です。",
                };
                var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "含めない", AutoSize = true, DialogResult = DialogResult.Cancel };
                var checkAll = new Button { Text = "すべてをチェック", AutoSize = true, Anchor = AnchorStyles.Left };
                checkAll.Click += (s, e) => { for (int i = 0; i < list.Items.Count; i++) list.SetItemChecked(i, true); };
                // 左に「すべてをチェック」、右に OK・含めない
                var bar = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 3, Padding = new Padding(6) };
                bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                bar.Controls.Add(checkAll, 0, 0);
                bar.Controls.Add(ok, 1, 0);
                bar.Controls.Add(cancel, 2, 0);
                f.Controls.Add(list);
                f.Controls.Add(note);
                f.Controls.Add(bar);
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                if (f.ShowDialog(this) != DialogResult.OK) return false;
                for (int i = 0; i < vehicles.Count; i++) vehicles[i].Include = list.GetItemChecked(i);
                return vehicles.Any(v => v.Include);
            }
        }

        private void SetBusy(bool busy, string status)
        {
            Busy = busy;
            UseWaitCursor = busy;
            progressBar.Visible = btnCancel.Visible = busy;
            btnCancel.Enabled = busy;
            if (busy)
            {
                progressBar.Style = ProgressBarStyle.Marquee;
                busyWatch = Stopwatch.StartNew();
            }
            btnCancel.UseWaitCursor = false; // キャンセルは押せることが分かるように
            foreach (var c in new Control[] { rbVehicle, rbRoute, btnOut, btnTarget, btnScan, btnAddFile, btnAddFolder, btnPublish, chkOptimize, tree, lstExcluded })
                c.Enabled = !busy;
            if (!busy)
            {
                btnScan.Enabled = rbVehicle.Checked ? vehicleFolder != null : scenarioFiles.Count > 0;
                btnAddFile.Enabled = btnAddFolder.Enabled = btnPublish.Enabled = plan != null;
            }
            if (status != null) lblStatus.Text = status;
        }

        // ------------------------------------------------------------------
        // ツリー
        // ------------------------------------------------------------------

        /// <summary>
        /// まとめるファイルのツリー。
        ///   ・チェックボックスのダブルクリックは捨てる(TreeView は、チェックの表示と AfterCheck がずれることがある)。
        ///   ・フォルダの名前・アイコンのダブルクリックは、開閉せずに FolderDoubleClick を出す。
        /// </summary>
        private sealed class PublishTree : TreeView
        {
            private const int WM_LBUTTONDBLCLK = 0x0203;

            public event Action<TreeNode> FolderDoubleClick;

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_LBUTTONDBLCLK)
                {
                    long lp = m.LParam.ToInt64();
                    var hit = HitTest(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                    if (hit.Location == TreeViewHitTestLocations.StateImage) return;
                    if (hit.Node != null && hit.Node.Tag is string &&
                        (hit.Location == TreeViewHitTestLocations.Label || hit.Location == TreeViewHitTestLocations.Image))
                    {
                        var node = hit.Node;
                        SelectedNode = node;
                        BeginInvoke((Action)(() => FolderDoubleClick?.Invoke(node))); // マウスの処理が終わってから聞く
                        return;
                    }
                }
                base.WndProc(ref m);
            }
        }

        private sealed class ExternalEntry
        {
            public PublishExternal Ext;
            public override string ToString() => $"{Ext.PlaceholderName}   (参照 {Ext.Files} 件)";
        }

        private void SetPlan(PublishPlan p)
        {
            plan = p;
            lstExternal.Items.Clear();
            txtWarnings.Text = "";
            BuildTree();
            FillExcluded();
            if (p == null) { UpdateSum(); return; }
            foreach (var e in p.Externals.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                lstExternal.Items.Add(new ExternalEntry { Ext = e }, e.AddPlaceholder);
            var warnings = p.AllWarnings();
            // 「  」で始まる行は前の行の続き(推定したファイルの名前)なので、「・」を付けずに字下げする
            txtWarnings.Text = warnings.Count == 0 ? "ありません"
                : string.Join("\r\n", warnings.Select(w => w.StartsWith("  ") ? "    " + w.Substring(2) : "・" + w));
            int refd = p.Items.Values.Count(i => i.Referenced);
            int guessed = p.Items.Values.Count(i => i.Note != null && i.Note.StartsWith(Publisher.GuessedNotePrefix));
            lblStatus.Text = $"元の Scenarios: {p.ScenariosRoot}   読み込まれるファイル {refd} 個" +
                             (guessed > 0 ? $"(うち、マップの式から推定 {guessed} 個)" : "") +
                             $"、読み込まれていないファイル {p.Items.Count - refd} 個";
            UpdateSum();
        }

        /// <summary>
        /// まとめる内容のフォルダ。ツリーのノードは開くときに作る(路線では1万個を超えるので、全部を先に作ると画面が長く止まる)ので、
        /// 中身とチェックの状態はこちらで持つ。
        /// </summary>
        private sealed class FolderEntry
        {
            public string Rel;
            public string Name;
            public FolderEntry Parent;
            public List<FolderEntry> Folders = new List<FolderEntry>();
            public List<PublishItem> Files = new List<PublishItem>();
            /// <summary>フォルダのチェック(中にまとめるファイルが1つでもあるか。フォルダごと切り替えたときはその値)。</summary>
            public bool Checked;
            /// <summary>作ったノード(まだ作っていなければ null)。</summary>
            public TreeNode Node;
            /// <summary>フォルダごと「最適化しない」にした。</summary>
            public bool NoOptimize;
        }

        // ------------------------------------------------------------------
        // 右クリックの「最適化しない」
        // ------------------------------------------------------------------

        /// <summary>ノードのファイル(フォルダなら下のフォルダも含めたすべて)。</summary>
        private List<PublishItem> ItemsOf(TreeNode node, out FolderEntry folder)
        {
            folder = null;
            var list = new List<PublishItem>();
            if (node?.Tag is PublishItem item) list.Add(item);
            else if (node?.Tag is string rel && folderEntries.TryGetValue(rel, out folder))
            {
                void Collect(FolderEntry x) { list.AddRange(x.Files); foreach (var sub in x.Folders) Collect(sub); }
                Collect(folder);
            }
            return list;
        }

        /// <summary>選んだファイル・フォルダの「最適化しない」を切り替える(全部が「最適化しない」なら外し、そうでなければ付ける)。</summary>
        private void ToggleNoOptimize(TreeNode node)
        {
            var items = ItemsOf(node, out var folder);
            if (items.Count == 0 && folder == null) return;
            bool value = !(items.Count > 0 ? items.All(i => i.NoOptimize) : folder.NoOptimize);
            foreach (var i in items) i.NoOptimize = value;
            void Mark(FolderEntry x) { x.NoOptimize = value; foreach (var sub in x.Folders) Mark(sub); }
            if (folder != null) Mark(folder);
            else if (!value)
                for (var p = node.Parent; p != null; p = p.Parent) // ファイルを戻したら、上のフォルダの印も外す
                    if (p.Tag is string prel && folderEntries.TryGetValue(prel, out var pf)) pf.NoOptimize = false;
            tree.BeginUpdate();
            try { RefreshTexts(tree.Nodes); }
            finally { tree.EndUpdate(); }
        }

        /// <summary>作ってあるノードの文字を、持っている状態に合わせる。</summary>
        private void RefreshTexts(TreeNodeCollection nodes)
        {
            foreach (TreeNode n in nodes)
            {
                if (n.Tag is PublishItem item) { string t = FileText(item); if (n.Text != t) n.Text = t; }
                else if (n.Tag is string rel && folderEntries.TryGetValue(rel, out var f))
                {
                    string t = FolderText(f); if (n.Text != t) n.Text = t;
                    RefreshTexts(n.Nodes);
                }
            }
        }

        private readonly Dictionary<string, FolderEntry> folderEntries = new Dictionary<string, FolderEntry>(StringComparer.OrdinalIgnoreCase);
        /// <summary>まだ作っていない子の代わりに置くノードの印(開くと本当の子に置き換える)。</summary>
        private static readonly object Placeholder = new object();

        /// <summary>まとめる内容をフォルダツリーにする(Scenarios が根)。</summary>
        private void BuildTree(string reveal = null)
        {
            tree.BeginUpdate();
            updatingChecks = true;
            try
            {
                tree.Nodes.Clear();
                folderEntries.Clear();
                if (plan == null) return;
                var root = new FolderEntry { Rel = "", Name = "Scenarios" };
                folderEntries[""] = root;

                FolderEntry Folder(string rel)
                {
                    if (folderEntries.TryGetValue(rel, out var f)) return f;
                    int i = rel.LastIndexOf('\\');
                    var parent = Folder(i < 0 ? "" : rel.Substring(0, i));
                    f = new FolderEntry { Rel = rel, Name = i < 0 ? rel : rel.Substring(i + 1), Parent = parent };
                    parent.Folders.Add(f);
                    folderEntries[rel] = f;
                    return f;
                }

                foreach (var f in plan.Folders) Folder(f);
                // パスの順にたどる(大文字・小文字だけ違う書き方があるとき、フォルダの名前は先に出てきた方で表示する)
                foreach (var item in plan.Items.Values.OrderBy(x => x.Rel, StringComparer.OrdinalIgnoreCase))
                {
                    int i = item.Rel.LastIndexOf('\\');
                    Folder(i < 0 ? "" : item.Rel.Substring(0, i)).Files.Add(item);
                }
                // フォルダは中身を先に、ファイルを後に、それぞれ表示する名前の順に並べる
                foreach (var f in folderEntries.Values)
                {
                    f.Folders = f.Folders.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
                    f.Files = f.Files.OrderBy(FileText, StringComparer.OrdinalIgnoreCase).ToList();
                }
                RefreshFolderChecks(root);
                // フォルダの「最適化しない」の印は、中のファイルが全部「最適化しない」のときに付ける(作り直したときも残るように)
                bool MarkNoOptimize(FolderEntry f)
                {
                    bool all = f.Files.All(x => x.NoOptimize);
                    foreach (var sub in f.Folders) all &= MarkNoOptimize(sub);
                    f.NoOptimize = all && (f.Files.Count > 0 || f.Folders.Count > 0);
                    return all;
                }
                if (plan.Items.Values.Any(x => x.NoOptimize)) MarkNoOptimize(root);
                var rootNode = MakeFolderNode(root);
                tree.Nodes.Add(rootNode);
                rootNode.Expand();
                // 車両・路線のフォルダまで開く(読み込まれるファイルのあるフォルダの、1つ上まで)
                foreach (var f in root.Folders) ExpandToContent(f, 0);
                if (reveal != null && folderEntries.TryGetValue(reveal, out var rv))
                {
                    var n = NodeFor(rv);
                    n.Expand();
                    tree.SelectedNode = n;
                    n.EnsureVisible();
                }
                else tree.SelectedNode = rootNode;
            }
            finally
            {
                updatingChecks = false;
                tree.EndUpdate();
            }
        }

        private const string NoOptimizeMark = "   (最適化しない)";

        private static string FileText(PublishItem item) =>
            Path.GetFileName(item.Rel) + (item.Note != null && item.Note.StartsWith(Publisher.GuessedNotePrefix) ? "   (式から推定)" : "")
            + (item.Manual ? "   (追加)" : "") + (item.NoOptimize ? NoOptimizeMark : "");

        private static string FolderText(FolderEntry f) => f.Name + (f.NoOptimize ? NoOptimizeMark : "");

        private TreeNode MakeFolderNode(FolderEntry f)
        {
            var n = new TreeNode(FolderText(f)) { Tag = f.Rel, Checked = f.Checked };
            if (f.Folders.Count + f.Files.Count > 0) n.Nodes.Add(new TreeNode { Tag = Placeholder }); // 開けることを示す
            f.Node = n;
            return n;
        }

        private static TreeNode MakeFileNode(PublishItem item) => new TreeNode(FileText(item))
        {
            Tag = item,
            Checked = item.Checked,
            ForeColor = item.Manual ? ManualColor : item.Referenced ? SystemColors.WindowText : UnreferencedColor,
        };

        /// <summary>フォルダを開くときに、子のノードを作る(まだ作っていなければ)。</summary>
        private void PopulateChildren(TreeNode node)
        {
            if (node.Nodes.Count != 1 || node.Nodes[0].Tag != Placeholder) return;
            if (!(node.Tag is string rel) || !folderEntries.TryGetValue(rel, out var f)) return;
            bool was = updatingChecks;
            updatingChecks = true; // チェックを付けたノードを足すだけなので、切り替えの処理は動かさない
            tree.BeginUpdate();
            try
            {
                var list = new List<TreeNode>(f.Folders.Count + f.Files.Count);
                foreach (var sub in f.Folders) list.Add(MakeFolderNode(sub));
                foreach (var item in f.Files) list.Add(MakeFileNode(item));
                node.Nodes.Clear();
                node.Nodes.AddRange(list.ToArray());
            }
            finally
            {
                tree.EndUpdate();
                updatingChecks = was;
            }
        }

        /// <summary>フォルダのノード(上のフォルダから順に、まだ作っていなければ作る)。</summary>
        private TreeNode NodeFor(FolderEntry f)
        {
            if (f.Node != null) return f.Node;
            PopulateChildren(NodeFor(f.Parent));
            return f.Node;
        }

        /// <summary>ファイルを直接持たないフォルダが続くあいだは開く(Scenarios\作者名\train\車両 のような所を一目で見せる)。</summary>
        private void ExpandToContent(FolderEntry f, int depth)
        {
            if (depth > 6) return;
            if (!f.Checked) return; // 何もまとめないフォルダは閉じておく
            NodeFor(f).Expand();
            if (f.Files.Count > 0) return;
            foreach (var sub in f.Folders) ExpandToContent(sub, depth + 1);
        }

        /// <summary>フォルダのチェックを、中にまとめるファイルが1つでもあるかに合わせる。</summary>
        private static bool RefreshFolderChecks(FolderEntry f)
        {
            bool any = false;
            foreach (var sub in f.Folders) any |= RefreshFolderChecks(sub);
            foreach (var item in f.Files) any |= item.Checked;
            f.Checked = any;
            return any;
        }

        private void Tree_AfterCheck(object sender, TreeViewEventArgs e)
        {
            if (updatingChecks) return;
            updatingChecks = true;
            try
            {
                if (e.Node.Tag is PublishItem item) item.Checked = e.Node.Checked;
                else if (e.Node.Tag is string rel && folderEntries.TryGetValue(rel, out var f))
                {
                    // フォルダ: 中のファイルをまとめて切り替え、作ってあるノードの表示も合わせる
                    SetChecked(f, e.Node.Checked);
                    ShowChecks(f);
                }
                RefreshAncestors(e.Node);
            }
            finally
            {
                updatingChecks = false;
            }
            UpdateSum();
            lstExcluded.Invalidate(); // 除外されたファイルの「まとめる」の表示
        }

        /// <summary>上のフォルダのチェックを、中にまとめるものが1つでもあるかに合わせる(updatingChecks の中で呼ぶ)。</summary>
        private void RefreshAncestors(TreeNode node)
        {
            for (var p = node.Parent; p != null; p = p.Parent)
            {
                if (!(p.Tag is string prel) || !folderEntries.TryGetValue(prel, out var pf)) continue;
                pf.Checked = pf.Folders.Any(x => x.Checked) || pf.Files.Any(x => x.Checked);
                p.Checked = pf.Checked;
            }
        }

        /// <summary>フォルダの名前をダブルクリック: 確かめてから、下のフォルダも含めて中のファイルをすべてチェックする。</summary>
        private void CheckAllInFolder(TreeNode node)
        {
            if (Busy || plan == null || !(node.Tag is string rel) || !folderEntries.TryGetValue(rel, out var f)) return;
            var files = new List<PublishItem>();
            void Collect(FolderEntry x) { files.AddRange(x.Files); foreach (var sub in x.Folders) Collect(sub); }
            Collect(f);
            int off = files.Count(i => !i.Checked);
            string path = rel.Length == 0 ? "Scenarios" : "Scenarios\\" + rel;
            string detail = files.Count == 0 ? "(中にファイルはありません)"
                : off == 0 ? $"(ファイル {files.Count:#,0} 個。すべてチェック済みです)"
                : $"(ファイル {files.Count:#,0} 個のうち、チェックの無いもの {off:#,0} 個)";
            if (MessageBox.Show(this, $"フォルダ内のすべてのファイルにチェックを入れますか?(以下のフォルダも含む)\r\n\r\n{path}\r\n{detail}",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            updatingChecks = true;
            tree.BeginUpdate();
            try
            {
                SetChecked(f, true);
                node.Checked = true;
                ShowChecks(f);
                RefreshAncestors(node);
                node.Expand();
            }
            finally
            {
                tree.EndUpdate();
                updatingChecks = false;
            }
            UpdateSum();
            lstExcluded.Invalidate();
        }

        // ------------------------------------------------------------------
        // 除外されたファイル
        // ------------------------------------------------------------------

        /// <summary>除外されたファイル(フォルダにあるが読み込まれていないもの。自分で追加したものは除く)の一覧を作り直す。</summary>
        private void FillExcluded()
        {
            lstExcluded.BeginUpdate();
            try
            {
                lstExcluded.Items.Clear();
                lstExcluded.HorizontalExtent = 0;
                if (plan == null) { ShowExcludedTitle(0); return; }
                var list = plan.Items.Values.Where(i => !i.Referenced && !i.Manual)
                    .OrderBy(i => i.Rel, StringComparer.OrdinalIgnoreCase).ToArray();
                lstExcluded.Items.AddRange(list);
                // 横に長いパスも見えるように(自分で描くので、横の長さは自分で決める)
                int w = 0;
                foreach (var i in list) w = Math.Max(w, TextRenderer.MeasureText(ExcludedText(i), lstExcluded.Font).Width);
                lstExcluded.HorizontalExtent = w + 8;
                ShowExcludedTitle(list.Length);
            }
            finally
            {
                lstExcluded.EndUpdate();
            }
        }

        private void ShowExcludedTitle(int n) =>
            excludedBox.Text = $"除外されたファイル {n:#,0} 個(ダブルクリックでツリーの場所へ)";

        private static string ExcludedText(PublishItem item) => item.Checked ? item.Rel + "   (まとめる)" : item.Rel;

        private void LstExcluded_DrawItem(object sender, DrawItemEventArgs e)
        {
            e.DrawBackground();
            if (e.Index >= 0 && e.Index < lstExcluded.Items.Count && lstExcluded.Items[e.Index] is PublishItem item)
            {
                bool selected = (e.State & DrawItemState.Selected) != 0;
                Color color = selected ? SystemColors.HighlightText : item.Checked ? ManualColor : SystemColors.WindowText;
                var bounds = new Rectangle(e.Bounds.X + 2, e.Bounds.Y, Math.Max(e.Bounds.Width, lstExcluded.HorizontalExtent), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, ExcludedText(item), e.Font, bounds, color,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
            e.DrawFocusRectangle();
        }

        /// <summary>ツリーでそのファイルを選んで見せる(上のフォルダのノードは、まだ作っていなければ作る)。</summary>
        private void RevealFile(PublishItem item)
        {
            int i = item.Rel.LastIndexOf('\\');
            if (!folderEntries.TryGetValue(i < 0 ? "" : item.Rel.Substring(0, i), out var f)) return;
            var folderNode = NodeFor(f);
            PopulateChildren(folderNode);
            foreach (TreeNode c in folderNode.Nodes)
            {
                if (c.Tag != item) continue;
                tree.SelectedNode = c;
                c.EnsureVisible();
                tree.Focus();
                return;
            }
        }

        private static void SetChecked(FolderEntry f, bool value)
        {
            f.Checked = value;
            foreach (var item in f.Files) item.Checked = value;
            foreach (var sub in f.Folders) SetChecked(sub, value);
        }

        /// <summary>作ってあるノードのチェックを、持っている状態に合わせる。</summary>
        private void ShowChecks(FolderEntry f)
        {
            if (f.Node == null) return;
            foreach (TreeNode c in f.Node.Nodes)
            {
                if (c.Tag is PublishItem item) c.Checked = item.Checked;
                else if (c.Tag is string rel && folderEntries.TryGetValue(rel, out var sub)) { c.Checked = sub.Checked; ShowChecks(sub); }
            }
        }

        private void UpdateSum()
        {
            if (plan == null) { lblSum.Text = ""; return; }
            var chk = plan.CheckedItems.ToList();
            lblSum.Text = $"まとめるファイル {chk.Count} 個({chk.Sum(i => i.Size) / 1024.0 / 1024.0:F1} MB)";
        }

        /// <summary>選んでいるツリーの場所(追加するファイルを置くフォルダ)。Scenarios からの相対パス。</summary>
        private string SelectedFolderRel()
        {
            var n = tree.SelectedNode;
            if (n == null) return "";
            if (n.Tag is string rel) return rel;
            return n.Parent?.Tag as string ?? "";
        }

        private void AddFiles()
        {
            if (plan == null) return;
            string dest = SelectedFolderRel();
            using (var dlg = new OpenFileDialog
            {
                Title = $"追加するファイルを選んでください(Scenarios\\{dest} に置きます)",
                Filter = "すべてのファイル (*.*)|*.*",
                Multiselect = true,
            })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                foreach (var f in dlg.FileNames) Publisher.AddManualFile(plan, f, dest);
            }
            BuildTree(dest);
            FillExcluded(); // 同じ場所に追加したファイルは、除外されたファイルから外れる
            UpdateSum();
        }

        private void AddFolder()
        {
            if (plan == null) return;
            string dest = SelectedFolderRel();
            string picked = FolderPicker.Show(this, $"追加するフォルダを選んでください(中身ごと Scenarios\\{dest} に置きます)");
            if (picked == null) return;
            Publisher.AddManualFolder(plan, picked, dest);
            BuildTree(dest);
            FillExcluded(); // 同じ場所に追加したファイルは、除外されたファイルから外れる
            UpdateSum();
        }

        // ------------------------------------------------------------------
        // まとめる
        // ------------------------------------------------------------------

        private async Task PublishAsync()
        {
            if (plan == null || Busy) return;
            if (txtOut.Text.Trim().Length == 0) ChooseOutput();
            string outDir = txtOut.Text.Trim();
            string err = Publisher.CheckOutput(plan, outDir);
            if (err != null) { MessageBox.Show(this, err, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (!plan.CheckedItems.Any()) { MessageBox.Show(this, "まとめるファイルがありません。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (Publisher.OutputHasFiles(outDir) &&
                MessageBox.Show(this, $"{Publisher.OutputScenarios(outDir)} には、もうファイルがあります。\r\n同じ名前のファイルは上書きします。まとめますか?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            cts = new CancellationTokenSource();
            var token = cts.Token;
            int total = plan.CheckedItems.Count(), copied = 0;
            bool optimizing = false;
            string doneText = null, doneOut = null;
            bool doneOptimized = false;
            var progress = new Progress<int>(n =>
            {
                if (!Busy) return;
                copied = n;
                progressBar.Value = Math.Min(n, progressBar.Maximum);
                lblStatus.Text = $"まとめています… {n:#,0} / {total:#,0} 個";
            });
            SetBusy(true, "まとめています…");
            progressBar.Style = ProgressBarStyle.Continuous;
            progressBar.Maximum = Math.Max(1, total);
            progressBar.Value = 0;
            try
            {
                int n = await Task.Run(() => Publisher.Copy(plan, outDir, progress, token), token);
                string outScen = Publisher.OutputScenarios(outDir);
                if (chkOptimize.Checked && optimizeOptions.Any)
                {
                    // まとめ先のファイルを最適化する(元のファイルは変えない)
                    optimizing = true;
                    progressBar.Style = ProgressBarStyle.Marquee;
                    var op = new Progress<string>(s => { if (Busy) lblStatus.Text = s; });
                    var opts = optimizeOptions;
                    var result = await Task.Run(() => FileOptimizer.Run(plan, outDir, opts, op, token), token);
                    lblStatus.Text = $"{n} 個のファイルを {outScen} にまとめ、最適化しました。";
                    doneText = PublishDoneForm.BuildText(n, outScen, opts, result);
                    doneOptimized = true;
                }
                else
                {
                    lblStatus.Text = $"{n} 個のファイルを {outScen} にまとめました。";
                    doneText = PublishDoneForm.BuildText(n, outScen, null, null);
                }
                doneOut = outScen; // 完了の画面は、画面を操作できる状態に戻してから出す(下)
            }
            catch (OperationCanceledException)
            {
                lblStatus.Text = optimizing
                    ? "最適化をキャンセルしました(まとめたファイルと、途中まで最適化したファイルは、まとめ先に残っています)。"
                    : $"まとめるのをキャンセルしました(コピーし終えた {copied:#,0} 個ほどは、まとめ先に残っています)。";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, (optimizing ? "最適化できませんでした: " : "まとめられませんでした: ") + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                SetBusy(false, null);
            }
            if (doneText != null)
                using (var f = new PublishDoneForm(doneText, doneOut, doneOptimized)) f.ShowDialog(this);
        }
    }
}
