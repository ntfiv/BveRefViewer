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
        private readonly RadioButton rbVehicle = new RadioButton { Text = "車両を公開する", AutoSize = true, Checked = true, Margin = new Padding(3, 5, 12, 3) };
        private readonly RadioButton rbRoute = new RadioButton { Text = "路線を公開する(車両も含められます)", AutoSize = true, Margin = new Padding(3, 5, 3, 3) };
        private readonly TextBox txtOut = new TextBox { Dock = DockStyle.Fill };
        private readonly Button btnOut = new Button { Text = "参照...", AutoSize = true };
        private readonly TextBox txtTarget = new TextBox { Dock = DockStyle.Fill, ReadOnly = true };
        private readonly Button btnTarget = new Button { Text = "車両フォルダを選ぶ...", AutoSize = true };
        private readonly Button btnScan = new Button { Text = "調べ直す", AutoSize = true, Enabled = false };
        private readonly Label lblStatus = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 6, 3, 3) };

        private readonly TreeView tree = new TreeView { Dock = DockStyle.Fill, CheckBoxes = true, HideSelection = false };
        private readonly CheckedListBox lstExternal = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
        private readonly TextBox txtWarnings = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            BackColor = SystemColors.Window,
        };
        private readonly Button btnAddFile = new Button { Text = "ファイルを追加...", AutoSize = true, Enabled = false };
        private readonly Button btnAddFolder = new Button { Text = "フォルダを追加...", AutoSize = true, Enabled = false };
        private readonly Label lblSum = new Label { AutoSize = true, Margin = new Padding(12, 9, 12, 3) };
        private readonly Button btnPublish = new Button { Text = "まとめる", AutoSize = true, Enabled = false, Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold) };
        private readonly Button btnClose = new Button { Text = "閉じる", AutoSize = true, DialogResult = DialogResult.Cancel };
        // 調べている・まとめているあいだだけ出す
        private readonly ProgressBar progressBar = new ProgressBar
        {
            Width = 220, Height = 18, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30, Visible = false, Margin = new Padding(12, 9, 3, 3),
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
            Text = "公開用にまとめる";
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

            // 中: ツリー(左)と、外部・知らせること(右)
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
            var treeBox = new GroupBox { Text = "まとめるファイル(灰色は読み込まれていないもの。必要ならチェックを付けてください)", Dock = DockStyle.Fill, Padding = new Padding(6) };
            treeBox.Controls.Add(tree);
            split.Panel1.Controls.Add(treeBox);
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 35));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 65));
            var extBox = new GroupBox { Text = "外部(含めません。チェックすると「名前_が必要です」の空フォルダを付けます)", Dock = DockStyle.Fill, Padding = new Padding(6) };
            extBox.Controls.Add(lstExternal);
            var warnBox = new GroupBox { Text = "確認してほしいこと", Dock = DockStyle.Fill, Padding = new Padding(6) };
            warnBox.Controls.Add(txtWarnings);
            right.Controls.Add(extBox, 0, 0);
            right.Controls.Add(warnBox, 0, 1);
            split.Panel2.Controls.Add(right);

            // 下: 追加・まとめる
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6), WrapContents = false };
            bottom.Controls.AddRange(new Control[] { btnAddFile, btnAddFolder, lblSum, progressBar, btnCancel, btnPublish, btnClose });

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
            btnCancel.Click += (s, e) =>
            {
                cts?.Cancel();
                btnCancel.Enabled = false;
                lblStatus.Text = "キャンセルしています…";
            };
            tree.AfterCheck += Tree_AfterCheck;
            tree.BeforeExpand += (s, e) => PopulateChildren(e.Node);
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
            using (var dlg = new FolderBrowserDialog { Description = "まとめる先のフォルダを選んでください(この中に「Scenarios」フォルダを作ります)", ShowNewFolderButton = true })
            {
                if (txtOut.Text.Length > 0 && Directory.Exists(txtOut.Text)) dlg.SelectedPath = txtOut.Text;
                if (dlg.ShowDialog(this) == DialogResult.OK) txtOut.Text = dlg.SelectedPath;
            }
        }

        private async void ChooseTarget()
        {
            if (rbVehicle.Checked)
            {
                using (var dlg = new FolderBrowserDialog { Description = "公開する車両のフォルダを選んでください(下にある車両ファイルをすべて調べます)" })
                {
                    if (vehicleFolder != null) dlg.SelectedPath = vehicleFolder;
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    vehicleFolder = dlg.SelectedPath;
                    txtTarget.Text = vehicleFolder;
                }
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
            if (vehicle)
            {
                // 車両フォルダの上の「Scenarios」。見つからなければ、どのフォルダが Scenarios にあたるかを聞く
                scenariosRoot = Publisher.FindScenariosRoot(vehicleFolder);
                if (scenariosRoot == null)
                {
                    scenariosRoot = AskScenariosRoot(vehicleFolder);
                    if (scenariosRoot == null) return;
                }
            }

            cts = new CancellationTokenSource();
            var token = cts.Token;
            SetBusy(true, "調べています…(路線は数十秒かかることがあります)");
            var sp = new Progress<ScanProgress>(ShowScanProgress);
            try
            {
                var p = vehicle
                    ? await Task.Run(() => Publisher.BuildVehicle(vehicleFolder, scenariosRoot, token, sp), token)
                    : await Task.Run(() => Publisher.BuildRoute(scenarioFiles, token, sp), token);
                if (!vehicle)
                {
                    // 路線: シナリオが使う車両も含めるかを聞く
                    var vehicles = Publisher.VehiclesOf(p);
                    if (vehicles.Count > 0 &&
                        MessageBox.Show(this, $"選んだシナリオは車両を {vehicles.Count} 両使っています。車両も含めますか?",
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

        /// <summary>車両フォルダの上に「Scenarios」が無いとき、どのフォルダが Scenarios にあたるかを選んでもらう。</summary>
        private string AskScenariosRoot(string folder)
        {
            MessageBox.Show(this, "車両フォルダの上に「Scenarios」という名前のフォルダが見つかりません。\r\n" +
                                  "次の画面で、Scenarios にあたるフォルダ(車両フォルダの上のフォルダ)を選んでください。",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            using (var dlg = new FolderBrowserDialog { Description = "Scenarios にあたるフォルダを選んでください(車両フォルダの上のフォルダ)", SelectedPath = Path.GetDirectoryName(folder) })
            {
                while (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    if (Publisher.IsUnder(folder, dlg.SelectedPath) &&
                        !string.Equals(Path.GetFullPath(folder).TrimEnd('\\'), Path.GetFullPath(dlg.SelectedPath).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                        return dlg.SelectedPath;
                    MessageBox.Show(this, "車両フォルダより上のフォルダを選んでください。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            return null;
        }

        /// <summary>含める車両を選ぶ(既定はすべて)。選んだらtrue。</summary>
        private bool ChooseVehicles(List<PublishVehicleChoice> vehicles)
        {
            using (var f = new Form
            {
                Text = "含める車両を選んでください", Size = new Size(640, 360), StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Font = Font,
            })
            {
                var list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
                foreach (var v in vehicles) list.Items.Add(v.Rel, true);
                var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "含めない", AutoSize = true, DialogResult = DialogResult.Cancel };
                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
                bar.Controls.AddRange(new Control[] { cancel, ok });
                f.Controls.Add(list);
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
            foreach (var c in new Control[] { rbVehicle, rbRoute, btnOut, btnTarget, btnScan, btnAddFile, btnAddFolder, btnPublish, tree })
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
            if (p == null) { UpdateSum(); return; }
            foreach (var e in p.Externals.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                lstExternal.Items.Add(new ExternalEntry { Ext = e }, e.AddPlaceholder);
            var warnings = p.AllWarnings();
            txtWarnings.Text = warnings.Count == 0 ? "ありません" : string.Join("\r\n", warnings.Select(w => "・" + w));
            int refd = p.Items.Values.Count(i => i.Referenced);
            int guessed = p.Items.Values.Count(i => i.Note != null);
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

        private static string FileText(PublishItem item) =>
            Path.GetFileName(item.Rel) + (item.Note != null ? "   (式から推定)" : "") + (item.Manual ? "   (追加)" : "");

        private TreeNode MakeFolderNode(FolderEntry f)
        {
            var n = new TreeNode(f.Name) { Tag = f.Rel, Checked = f.Checked };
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
                for (var p = e.Node.Parent; p != null; p = p.Parent)
                {
                    if (!(p.Tag is string prel) || !folderEntries.TryGetValue(prel, out var pf)) continue;
                    pf.Checked = pf.Folders.Any(x => x.Checked) || pf.Files.Any(x => x.Checked);
                    p.Checked = pf.Checked;
                }
            }
            finally
            {
                updatingChecks = false;
            }
            UpdateSum();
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
            UpdateSum();
        }

        private void AddFolder()
        {
            if (plan == null) return;
            string dest = SelectedFolderRel();
            using (var dlg = new FolderBrowserDialog { Description = $"追加するフォルダを選んでください(中身ごと Scenarios\\{dest} に置きます)" })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                Publisher.AddManualFolder(plan, dlg.SelectedPath, dest);
            }
            BuildTree(dest);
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
                lblStatus.Text = $"{n} 個のファイルを {outScen} にまとめました。";
                if (MessageBox.Show(this, $"{n} 個のファイルを\r\n{outScen}\r\nにまとめました。フォルダを開きますか?",
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                {
                    try { Process.Start("explorer.exe", "\"" + outScen + "\""); } catch (Exception) { }
                }
            }
            catch (OperationCanceledException)
            {
                lblStatus.Text = $"まとめるのをキャンセルしました(コピーし終えた {copied:#,0} 個ほどは、まとめ先に残っています)。";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "まとめられませんでした: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                SetBusy(false, null);
            }
        }
    }
}
