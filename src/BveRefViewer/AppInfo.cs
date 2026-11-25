using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace BveRefViewer
{
    /// <summary>
    /// アプリの名前とバージョン。バージョンは csproj の &lt;Version&gt; だけで決める(ここに番号を書かない)。
    /// </summary>
    internal static class AppInfo
    {
        public const string Name = "BVE 参照ファイルビューア";
        public const string Url = "https://github.com/ntfiv/BveRefViewer";

        private static readonly Assembly Asm = typeof(AppInfo).Assembly;

        /// <summary>ビルド時の版の文字列。「1.1.0+コミットのハッシュ」の形(ハッシュが無いビルドもある)。</summary>
        private static string Informational =>
            Asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? Asm.GetName().Version.ToString(3);

        /// <summary>表示用のバージョン("1.1.0")。</summary>
        public static string Version
        {
            get
            {
                string s = Informational;
                int plus = s.IndexOf('+');
                return plus >= 0 ? s.Substring(0, plus) : s;
            }
        }

        /// <summary>ビルドしたときのコミット(先頭7文字)。分からなければ null。</summary>
        public static string Commit
        {
            get
            {
                string s = Informational;
                int plus = s.IndexOf('+');
                if (plus < 0 || plus + 1 >= s.Length) return null;
                string h = s.Substring(plus + 1);
                return h.Length > 7 ? h.Substring(0, 7) : h;
            }
        }

        public static string Copyright =>
            Asm.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "";

        /// <summary>ウインドウのタイトル(「BVE 参照ファイルビューア 1.1.0」)。</summary>
        public static string Title => Name + " " + Version;

        /// <summary>「バージョン情報」の画面を開く。</summary>
        public static void ShowAbout(IWin32Window owner)
        {
            using (var f = CreateAboutForm()) f.ShowDialog(owner);
        }

        /// <summary>「バージョン情報」の画面を作る(表示確認用に、開かずに作るだけにも使う)。</summary>
        internal static Form CreateAboutForm()
        {
            var f = new Form
            {
                Text = "バージョン情報",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
                StartPosition = FormStartPosition.CenterParent,
                Font = new Font("Yu Gothic UI", 9F),
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(16),
            };
            var panel = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            };
            panel.Controls.Add(new Label { Text = Name + " (BveRefViewer)", AutoSize = true, Font = new Font("Yu Gothic UI", 12F, FontStyle.Bold) });
            panel.Controls.Add(new Label
            {
                Text = "バージョン " + Version + (Commit != null ? "  (ビルド " + Commit + ")" : ""),
                AutoSize = true, Margin = new Padding(3, 6, 3, 3),
            });
            panel.Controls.Add(new Label { Text = Copyright + "   MIT ライセンス", AutoSize = true });
            var link = new LinkLabel { Text = Url, AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
            link.LinkClicked += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true }); }
                catch (Exception ex) { MessageBox.Show(f, "開けませんでした: " + ex.Message, Name); }
            };
            panel.Controls.Add(link);
            panel.Controls.Add(new Label
            {
                Text = "BVE Trainsim は mackoy 氏のソフトウェアで、このツールは作者とは関係ありません。",
                AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 10, 3, 3),
            });
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Anchor = AnchorStyles.Right, Margin = new Padding(3, 12, 3, 3) };
            panel.Controls.Add(ok);
            f.Controls.Add(panel);
            f.AcceptButton = ok;
            f.CancelButton = ok;
            return f;
        }
    }
}
