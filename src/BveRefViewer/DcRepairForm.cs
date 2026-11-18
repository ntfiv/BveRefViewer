using System;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;

namespace BveRefViewer
{
    /// <summary>
    /// 気動車車両パック最新版への応急修復の画面。改造にあたることの注意を必ず表示し、
    /// 「理解しました」にチェックしたときだけ書き換えられるようにする。
    /// </summary>
    internal sealed class DcRepairForm : Form
    {
        private readonly DcRepairPlan plan;
        private readonly TextBox txtPlan = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            BackColor = SystemColors.Window, Font = new Font("MS Gothic", 10F),
        };
        private readonly CheckBox chkAgree = new CheckBox
        {
            Text = "上の注意を理解したうえで、ファイルを書き換えます", AutoSize = true, Margin = new Padding(3, 8, 12, 3),
        };
        private readonly Button btnApply = new Button { Text = "修復する", AutoSize = true, Enabled = false };
        private readonly Button btnClose = new Button { Text = "閉じる", AutoSize = true, DialogResult = DialogResult.Cancel };

        /// <summary>書き換えを行ったか(行ったら、呼び出し元で読み込み直す)。</summary>
        public bool Applied { get; private set; }

        public DcRepairForm(DcRepairPlan plan)
        {
            this.plan = plan;
            Text = "気動車車両パック最新版への応急修復";
            Size = new Size(980, 700);
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Yu Gothic UI", 9F);
            MinimizeBox = false;
            ShowInTaskbar = false;
            CancelButton = btnClose;

            // 注意書き(必ず表示する)
            var noticeTitle = new Label
            {
                Dock = DockStyle.Top, AutoSize = false, Height = 26, Padding = new Padding(8, 6, 8, 0),
                Font = new Font("Yu Gothic UI", 10.5F, FontStyle.Bold), ForeColor = Color.DarkRed,
                Text = "⚠ この機能の利用は改造にあたります。取り扱いに注意してください。",
            };
            var notice = new Label
            {
                Dock = DockStyle.Top, AutoSize = false, Height = 104, Padding = new Padding(8, 4, 8, 6),
                Text = DcRepairPlan.Notice,
            };
            var noticePanel = new Panel { Dock = DockStyle.Top, Height = 134, BackColor = Color.FromArgb(255, 238, 230) };
            noticePanel.Controls.Add(notice);
            noticePanel.Controls.Add(noticeTitle);

            txtPlan.Text = plan.Describe();
            txtPlan.Select(0, 0);

            // 古いブレーキ DLL の設定を移すときは、移す先の方式を選べるようにする(既定は推定したもの)
            var convPanel = BuildConversionPanel();

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6), FlowDirection = FlowDirection.LeftToRight };
            bottom.Controls.AddRange(new Control[] { chkAgree, btnApply, btnClose });
            if (!plan.HasWork)
            {
                chkAgree.Enabled = false;
                chkAgree.Text = "自動で直せる項目がありません(手で直す必要がある項目だけです)";
            }
            chkAgree.CheckedChanged += (s, e) => btnApply.Enabled = chkAgree.Checked && plan.HasWork && !Applied;
            btnApply.Click += (s, e) => Apply();

            Controls.Add(txtPlan);
            if (convPanel != null) Controls.Add(convPanel);
            Controls.Add(noticePanel);
            Controls.Add(bottom);
        }

        /// <summary>移す先の方式を選ぶ欄(移行が無ければnull)。選び直すと、書き換えの内容を作り直して表示する。</summary>
        private Control BuildConversionPanel()
        {
            if (plan.Conversions.Count == 0) return null;
            var panel = new TableLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(6, 6, 6, 2),
                BackColor = Color.FromArgb(240, 244, 250),
            };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var head = new Label
            {
                Text = "古いブレーキ DLL の設定の移す先(SystemType)。推定が違うときは選び直してください:",
                AutoSize = true, Margin = new Padding(3, 3, 3, 6), Font = new Font(Font, FontStyle.Bold),
            };
            panel.Controls.Add(head, 0, 0);
            panel.SetColumnSpan(head, 3);
            int row = 1;
            foreach (var c in plan.Conversions)
            {
                var conv = c;
                var label = new Label { Text = conv.Title + " →", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3) };
                var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90, Margin = new Padding(3) };
                combo.Items.AddRange(conv.Choices.Cast<object>().ToArray());
                combo.SelectedItem = conv.Target;
                var evidence = new Label { Text = "推定: " + conv.Inferred + "(" + conv.Evidence + ")", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 6, 3, 3) };
                combo.SelectedIndexChanged += (s, e) =>
                {
                    if (Applied || !(combo.SelectedItem is string t)) return;
                    conv.Target = t;
                    RefreshPlan(conv);
                };
                panel.Controls.Add(label, 0, row);
                panel.Controls.Add(combo, 1, row);
                panel.Controls.Add(evidence, 2, row);
                row++;

                // 値を借りる設定: 既定はパック同梱の同じ方式の設定。同じ車両の新しい版など、新しい形の設定を選ぶと、その値を移す
                var refRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(16, 0, 3, 6) };
                var refLabel = new Label { AutoSize = true, Margin = new Padding(3, 6, 6, 3) };
                var btnRef = new Button { Text = "参考にする設定を選ぶ...", AutoSize = true };
                var btnRefClear = new Button { Text = "パック同梱の設定に戻す", AutoSize = true, Enabled = false };
                void ShowRef()
                {
                    refLabel.Text = conv.Reference == null
                        ? "値を借りる設定: パック同梱の同じ方式の設定(足りない必須の項目だけ)"
                        : "値を借りる設定: " + conv.Reference.Path + "(項目をまとめて移す)";
                    btnRefClear.Enabled = conv.Reference != null && !Applied;
                }
                ShowRef();
                btnRef.Click += (s, e) =>
                {
                    if (Applied) return;
                    using (var dlg = new OpenFileDialog
                    {
                        Title = "参考にする設定(新しい形の [AutomaticBrakeSystem.dll] が書かれたファイル)を選ぶ",
                        Filter = "設定ファイル (*.txt)|*.txt|すべてのファイル (*.*)|*.*",
                        InitialDirectory = System.IO.Path.GetDirectoryName(conv.Old.File),
                    })
                    {
                        if (dlg.ShowDialog(this) != DialogResult.OK) return;
                        var ini = IniFile.Load(dlg.FileName);
                        if (ini == null || !ini.Sections.ContainsKey("AutomaticBrakeSystem.dll"))
                        {
                            MessageBox.Show(this, "このファイルには [AutomaticBrakeSystem.dll] がありません。\r\n新しい形のブレーキの設定が書かれたファイル(PluginParameters.txt など)を選んでください。",
                                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                            return;
                        }
                        conv.Reference = ini;
                        // 参考の設定の方式が移す先と違えば、合わせるか聞く
                        string refSystem = ini.Value("AutomaticBrakeSystem.dll", "SystemType");
                        if (refSystem != null && !refSystem.Equals(conv.Target, StringComparison.OrdinalIgnoreCase)
                            && conv.Choices.Contains(refSystem.ToUpperInvariant())
                            && MessageBox.Show(this, $"参考にする設定の方式は SystemType = {refSystem} です。移す先も {refSystem.ToUpperInvariant()} にしますか?",
                                   Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        {
                            conv.Target = refSystem.ToUpperInvariant();
                            combo.SelectedItem = conv.Target; // SelectedIndexChanged で作り直される
                        }
                        ShowRef();
                        RefreshPlan(conv);
                    }
                };
                btnRefClear.Click += (s, e) => { conv.Reference = null; ShowRef(); RefreshPlan(conv); };
                refRow.Controls.AddRange(new Control[] { refLabel, btnRef, btnRefClear });
                panel.Controls.Add(refRow, 0, row);
                panel.SetColumnSpan(refRow, 3);
                row++;
            }
            return panel;
        }

        /// <summary>移す先・参考の設定を変えたら、書き換えの内容を作り直して表示する。</summary>
        private void RefreshPlan(DcConversion changed)
        {
            plan.Rebuild();
            txtPlan.Text = plan.Describe();
            txtPlan.Select(0, 0);
            btnApply.Enabled = chkAgree.Checked && plan.HasWork && !Applied;
        }

        private void Apply()
        {
            Cursor = Cursors.WaitCursor;
            try
            {
                var log = plan.Apply();
                Applied = true;
                txtPlan.Text = "■ 修復の結果\r\n" + string.Join("\r\n", log) + "\r\n\r\n"
                               + "閉じると、修復したファイルで読み込み直します。BVE で動きを確かめてください。\r\n"
                               + "元に戻すときは、「元のファイル」を元の名前に戻してください。\r\n\r\n"
                               + DcRepairPlan.Notice;
                btnApply.Enabled = false;
                chkAgree.Enabled = false;
                btnClose.DialogResult = DialogResult.OK;
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }
    }
}
