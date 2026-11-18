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
                    plan.Rebuild();
                    txtPlan.Text = plan.Describe();
                    txtPlan.Select(0, 0);
                    btnApply.Enabled = chkAgree.Checked && plan.HasWork;
                };
                panel.Controls.Add(label, 0, row);
                panel.Controls.Add(combo, 1, row);
                panel.Controls.Add(evidence, 2, row);
                row++;
            }
            return panel;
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
