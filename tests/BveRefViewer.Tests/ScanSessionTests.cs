using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// ScanSession: 複数の調査で、ファイルから分かること(書かれた参照・ヘッダー・DLL・.x)を使い回す。
    /// 参照ツリー・参照元・行番号は調査ごとに作るので、セッションを使っても使わなくても同じツリーになること、
    /// 2回目はファイルを読み直さないこと、途中でファイルが変わったら読み直すことを確かめる。
    /// </summary>
    public class ScanSessionTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "bveref-sess-" + Guid.NewGuid().ToString("N"));
        private static bool OnWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        private static readonly Encoding Sjis = Encoding.GetEncoding(932);
        private string V1 => Path.Combine(dir, "V", "vehicle1.txt");
        private string V2 => Path.Combine(dir, "V", "sub", "vehicle2.txt");

        public ScanSessionTests()
        {
            if (!OnWindows) return;
            // 2両が同じパネル・サウンド(とその先のファイル)を、違う相対パス・違う行で読む
            Directory.CreateDirectory(Path.Combine(dir, "V", "sub"));
            Directory.CreateDirectory(Path.Combine(dir, "Common"));
            File.WriteAllText(Path.Combine(dir, "Common", "panel.txt"), "BveTs Instrument Panel 2.00\n[This]\nDaytimeImage = panel.png\n", Sjis);
            File.WriteAllText(Path.Combine(dir, "Common", "panel.png"), "png");
            File.WriteAllText(Path.Combine(dir, "Common", "sound.txt"), "BveTs Vehicle Sound 2.00\n[Run]\n0 = run.wav\n1 = missing.wav\n", Sjis);
            File.WriteAllText(Path.Combine(dir, "Common", "run.wav"), "wav");
            File.WriteAllText(V1, "BveTs Vehicle 2.00\nPanel = ..\\Common\\panel.txt\nSound = ..\\Common\\sound.txt\n", Sjis);
            File.WriteAllText(V2, "BveTs Vehicle 2.00\n\n\nSound = ..\\..\\Common\\sound.txt\nPanel = ..\\..\\Common\\panel.txt\n", Sjis);
        }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }

        /// <summary>ツリーを文字にする(比べる用): パス・種類・キー・行番号・あるか・警告・親子。</summary>
        private static string Tree(RefNode n, int depth = 0)
        {
            var sb = new StringBuilder();
            sb.Append(new string(' ', depth * 2)).Append(n.FullPath).Append(" | ").Append(n.Kind).Append(" | ").Append(n.Key)
              .Append(" | ").Append(n.Line).Append(" | ").Append(n.Exists).Append(" | ").Append(n.EncodingName)
              .Append(" | ").Append(string.Join(";", n.Warnings)).Append('\n');
            foreach (var c in n.Children) sb.Append(Tree(c, depth + 1));
            return sb.ToString();
        }

        [Fact]
        public void SharedSession_SameTrees_AsSeparateScans()
        {
            if (!OnWindows) return;
            string a1 = Tree(new RefScanner().ScanRoot(V1));
            string a2 = Tree(new RefScanner().ScanRoot(V2));

            var session = new ScanSession();
            string b1 = Tree(new RefScanner { Session = session }.ScanRoot(V1));
            int hits1 = session.Hits;
            string b2 = Tree(new RefScanner { Session = session }.ScanRoot(V2));

            Assert.Equal(a1, b1);
            Assert.Equal(a2, b2); // 2両目の行番号(4・5行目)・相対パスは2両目のもの
            // 2両目では、パネル・サウンドに書かれた参照とヘッダーをセッションから使った
            // (IoStats はプロセス全体の数で、ほかのテストと同時に動くので、ここではセッションの数で確かめる)
            Assert.True(session.Hits - hits1 >= 2, $"hits {session.Hits - hits1}");
        }

        [Fact]
        public void ChangedFile_IsReadAgain()
        {
            if (!OnWindows) return;
            var session = new ScanSession();
            new RefScanner { Session = session }.ScanRoot(V1);
            // サウンドファイルを書き換える(大きさも変わる)
            string snd = Path.Combine(dir, "Common", "sound.txt");
            File.WriteAllText(snd, "BveTs Vehicle Sound 2.00\n[Run]\n0 = run.wav\n", Sjis);
            File.SetLastWriteTimeUtc(snd, DateTime.UtcNow.AddMinutes(1));
            var root = new RefScanner { Session = session }.ScanRoot(V2);
            var sound = root.Children.Single(c => c.Kind == FileKind.Sound);
            Assert.DoesNotContain(sound.Children, c => c.FullPath.EndsWith("missing.wav"));
            Assert.Equal(Tree(new RefScanner().ScanRoot(V2)), Tree(root));
        }

        [Fact]
        public void Publish_EndsSession()
        {
            if (!OnWindows) return;
            // Scenarios の下に置き直して、車両フォルダの2両をまとめる
            string scen = Path.Combine(dir, "Scenarios");
            Directory.CreateDirectory(scen);
            Directory.Move(Path.Combine(dir, "V"), Path.Combine(scen, "V"));
            Directory.Move(Path.Combine(dir, "Common"), Path.Combine(scen, "Common"));
            var plan = Publisher.BuildVehicle(Path.Combine(scen, "V"), scen);
            Assert.Null(plan.Session);         // 調べ終わったら捨てる
            Assert.True(plan.SessionHits > 0); // 2両目は使い回した
            Assert.Equal(2, plan.Roots.Count);
        }
    }
}
