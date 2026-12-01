using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace BveRefViewer
{
    /// <summary>「ファイルを最適化する」でする処理を選ぶ画面。</summary>
    internal sealed class OptimizeForm : Form
    {
        private readonly CheckBox chkLists = new CheckBox { Text = "シナリオ専用のリストを作る", AutoSize = true };
        private readonly CheckBox chkX = new CheckBox { Text = ".x のマテリアルを整理する", AutoSize = true };
        private readonly CheckBox chkDds = new CheckBox { Text = "テクスチャを DDS にする", AutoSize = true };
        private readonly CheckBox chkKeepPng = new CheckBox { Text = "元の PNG を残す", AutoSize = true, Margin = new Padding(23, 0, 3, 3) };
        private readonly CheckBox chkResize = new CheckBox { Text = "テクスチャを縮小する: 長辺", AutoSize = true, Margin = new Padding(3, 6, 0, 3) };
        private readonly ComboBox cmbResize = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
        private readonly CheckBox chkRate = new CheckBox { Text = "WAV の周波数を下げる:", AutoSize = true, Margin = new Padding(3, 6, 0, 3) };
        private readonly ComboBox cmbRate = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
        private readonly CheckBox chkWavFmt = new CheckBox { Text = "WAV を 16 ビットにし、左右が同じならモノラルにする", AutoSize = true };

        private static readonly int[] Sizes = { 2048, 1024, 512, 256 };
        private static readonly int[] Rates = { 44100, 32000, 22050 };

        public OptimizeOptions Options { get; private set; }

        public OptimizeForm(OptimizeOptions current)
        {
            Text = "ファイルを最適化する";
            Font = new Font("Yu Gothic UI", 9F);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            foreach (var s in Sizes) cmbResize.Items.Add(s + " 画素");
            foreach (var r in Rates) cmbRate.Items.Add(r.ToString("#,0") + " Hz");

            chkLists.Checked = current.TrimLists;
            chkX.Checked = current.CleanX;
            chkDds.Checked = current.Dds;
            chkKeepPng.Checked = current.KeepPng;
            chkKeepPng.Enabled = chkDds.Checked;
            chkDds.CheckedChanged += (s, e) => chkKeepPng.Enabled = chkDds.Checked;
            chkResize.Checked = current.MaxTexture > 0;
            cmbResize.SelectedIndex = Math.Max(0, Array.IndexOf(Sizes, current.MaxTexture > 0 ? current.MaxTexture : 1024));
            chkRate.Checked = current.WavMaxRate > 0;
            cmbRate.SelectedIndex = Math.Max(0, Array.IndexOf(Rates, current.WavMaxRate > 0 ? current.WavMaxRate : 44100));
            chkWavFmt.Checked = current.WavFormat;
            cmbResize.Enabled = chkResize.Checked;
            cmbRate.Enabled = chkRate.Checked;
            chkResize.CheckedChanged += (s, e) => cmbResize.Enabled = chkResize.Checked;
            chkRate.CheckedChanged += (s, e) => cmbRate.Enabled = chkRate.Checked;

            FlowLayoutPanel Row(params Control[] cs)
            {
                var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
                p.Controls.AddRange(cs);
                return p;
            }
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(90, 28) };
            var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(90, 28) };
            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
            buttons.Controls.AddRange(new Control[] { cancel, ok });

            // チェックの下に出す説明(何をするか)と、チェックするデメリット。indent はチェックボックスの文字の位置に合わせる
            const int ColumnWidth = 470;
            Control Note(string what, string demerit, int indent = 23)
            {
                var p = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(indent, 0, 3, 8) };
                p.Controls.Add(new Label { Text = what, AutoSize = true, MaximumSize = new Size(ColumnWidth - indent, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(0, 0, 0, 2) });
                p.Controls.Add(new Label { Text = "デメリット: " + demerit, AutoSize = true, MaximumSize = new Size(ColumnWidth - indent, 0), ForeColor = Color.FromArgb(170, 60, 0), Margin = new Padding(0) });
                return p;
            }
            Control Column(params Control[] cs)
            {
                var p = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 16, 0) };
                p.Controls.AddRange(cs);
                return p;
            }

            // 左: リスト・.x・縮小、右: DDS と音(左右の高さがだいたいそろうように分けている)
            var left = Column(
                chkLists,
                Note("ストラクチャー・サウンド・3D サウンドのリストから、このシナリオ(マップ・他列車など)で使わない行を外した新しいリスト(「元の名前_マップの名前」)を作り、マップがそれを読むように書き換えます。元のリストは変えないので、ほかのシナリオと混じりません。使われなくなったファイルは消すので、読み込みが速くなり、容量も減ります。",
                     "マップの読み込みの行が書き換わり、リストのファイル名が元と変わります。プラグインが名前で使うストラクチャー・音を見落とすと、それも消えます。"),
                chkX,
                Note("どの面にも使っていないマテリアルを外し、色・テクスチャが同じマテリアルを 1 つにまとめます。見た目は変わらず、描く回数が減ります。",
                     ".x の中身が書き換わるため、あとで .x を手で直すときは元のファイルを使う必要があります。"),
                Row(chkResize, cmbResize),
                Note("テクスチャの長辺を、選んだ画素数までに縮めます。メモリーと容量が減ります。",
                     "近くで見ると画像がぼやけます。看板の文字などは読みにくくなることがあります。"));
            var right = Column(
                chkDds,
                Note(".x のテクスチャを DDS(圧縮・ミップマップ付き)にします。メモリーが大きく減り、遠くの模様のちらつきも減ります。運転台の画像は変えません。",
                     "圧縮のため、細かい模様や文字がにじんだり、色が少し変わったりすることがあります。画像の大きさは 2 のべき乗にそろえます。DDS は画像編集ソフトで開きにくく、元の画像は消えます(下で残せます)。"),
                chkKeepPng,
                Note("DDS にしても元の画像を消さずに残します。プラグインが元の名前で画像を読むとき用です。",
                     "使われない画像が残るので、容量は減らず、かえって増えます。", 46),
                Row(chkRate, cmbRate),
                Note("選んだ周波数より高い WAV を、その周波数に下げます。容量とメモリーが減ります。",
                     "高い音(ブレーキのきしみ・シャリシャリした音など)が弱くなります。22,050 Hz では約 11 kHz より上が消えます。高い周波数の音を目印にして動くプラグインがあると、動かなくなることがあります。"),
                chkWavFmt,
                Note("24・32 ビットの WAV を 16 ビットにし、左右がまったく同じステレオはモノラルにします。左右が違う音はステレオのままです。",
                     "16 ビットにすると、ごく小さな音の細かさが減ります(ふつうは聞き分けられません)。"));

            var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Padding = new Padding(12), Dock = DockStyle.Fill };
            var header = new Label { Text = "「まとめる」でコピーしたあと、まとめ先のファイルだけに処理をします(元のファイルは変えません)。", AutoSize = true, Margin = new Padding(3, 0, 3, 10) };
            layout.Controls.Add(header, 0, 0);
            layout.SetColumnSpan(header, 2);
            layout.Controls.Add(left, 0, 1);
            layout.Controls.Add(right, 1, 1);
            layout.Controls.Add(buttons, 0, 2);
            layout.SetColumnSpan(buttons, 2);
            Controls.Add(layout);
            AcceptButton = ok;
            CancelButton = cancel;

            ok.Click += (s, e) =>
            {
                Options = new OptimizeOptions
                {
                    TrimLists = chkLists.Checked,
                    CleanX = chkX.Checked,
                    Dds = chkDds.Checked,
                    KeepPng = chkKeepPng.Checked,
                    MaxTexture = chkResize.Checked ? Sizes[cmbResize.SelectedIndex] : 0,
                    WavMaxRate = chkRate.Checked ? Rates[cmbRate.SelectedIndex] : 0,
                    WavFormat = chkWavFmt.Checked,
                };
            };
        }
    }

    /// <summary>
    /// 「まとめる」が終わったときの画面。最適化したときは、適用した最適化と前後の結果(容量・メモリーの見積もり、各処理の内容)も出す。
    /// </summary>
    internal sealed class PublishDoneForm : Form
    {
        /// <summary>画面に出す文(コマンドラインの確認でも使う)。optimized は最適化しなかったとき null。</summary>
        public static string BuildText(int copied, string outScenarios, OptimizeOptions options, OptimizeResult optimized)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("まとめるのが完了しました。");
            sb.AppendLine();
            sb.AppendLine($"{copied:#,0} 個のファイルを {outScenarios} にまとめました。");
            if (optimized == null) return sb.ToString();
            sb.AppendLine();
            sb.AppendLine("■ 適用した最適化");
            foreach (var a in options.Applied()) sb.AppendLine("  " + a);
            sb.AppendLine();
            sb.Append(optimized.Describe());
            return sb.ToString();
        }

        public PublishDoneForm(string summary, string outScenarios, bool optimized)
        {
            Text = "完了しました";
            Font = new Font("Yu Gothic UI", 9F);
            Size = optimized ? new Size(900, 680) : new Size(640, 220);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            ShowInTaskbar = false;

            var text = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = optimized ? ScrollBars.Both : ScrollBars.None, WordWrap = !optimized,
                BackColor = SystemColors.Window, Font = new Font("MS Gothic", 10F), Text = summary,
            };
            var open = new Button { Text = "フォルダを開く", AutoSize = true };
            var copy = new Button { Text = "コピー", AutoSize = true, Visible = optimized };
            var close = new Button { Text = "閉じる", AutoSize = true, DialogResult = DialogResult.Cancel };
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
            bottom.Controls.AddRange(new Control[] { close, copy, open });
            Controls.Add(text);
            Controls.Add(bottom);
            CancelButton = close;
            open.Click += (s, e) => { try { Process.Start("explorer.exe", "\"" + outScenarios + "\""); } catch (Exception) { } };
            copy.Click += (s, e) => { try { Clipboard.SetText(summary); } catch (Exception) { } };
            Shown += (s, e) => { text.SelectionStart = 0; text.SelectionLength = 0; };
        }
    }
}
