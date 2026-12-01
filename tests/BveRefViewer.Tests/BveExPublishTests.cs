using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// BveEX を使う路線・車両を公開用にまとめるとき(他の作者の路線で見つかったもの):
    /// マップの「BveEx.MapPlugin.Load」、プラグインのフォルダの中身、XML の見つからない名前、DLL の中のキー。
    /// </summary>
    public class BveExPublishTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "bveref-bveex-" + Guid.NewGuid().ToString("N"));
        private string Scen => Path.Combine(dir, "Scenarios");
        private static bool OnWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        public BveExPublishTests() { Directory.CreateDirectory(dir); }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }

        private string Write(string rel, string content)
        {
            string p = Path.Combine(Scen, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, content, new UTF8Encoding(false));
            return p;
        }

        /// <summary>路線 r: マップが BveEx.MapPlugin.Load で一覧を読み、一覧が Plugin\P\a.dll を指す。</summary>
        private string MakeRoute()
        {
            Write("r\\map.txt", "BveTs Map 2.02\nBveEx.MapPlugin.Load('MapPluginUsing.xml');\n");
            Write("r\\MapPluginUsing.xml", "<?xml version=\"1.0\" encoding=\"utf-8\" ?>\n<BveExPluginUsing>\n  <Assembly Path=\"Plugin\\P\\a.dll\" />\n</BveExPluginUsing>\n");
            Write("r\\Plugin\\P\\a.dll", "MZ");           // DLL として読めなくても、フォルダの扱いは試せる
            Write("r\\Plugin\\P\\Config.xml", "<Config><R DaytimePath=\"Panel/rain.png\" /></Config>\n"); // 名前で見分けるだけの値(ファイルは無い)
            Write("r\\Plugin\\P\\dep.dll", "MZ");         // 依存する DLL(どこからも参照されない)
            Write("r\\Plugin\\P\\img\\lamp on_0.png", "png"); // プラグインが名前で読む画像
            Write("r\\Plugin\\P\\Log\\a.log", "log");
            Write("r\\Plugin\\P\\b.log", "log");
            return Write("s.txt", "BveTs Scenario 2.00\nRoute = r\\map.txt\n");
        }

        [Fact]
        public void Map_BveExMapPluginLoad_IsFollowed()
        {
            if (!OnWindows) return;
            var root = new RefScanner().ScanRoot(MakeRoute());
            var list = root.DescendantsAndSelf().Single(n => n.Kind == FileKind.AtsExPluginList);
            Assert.Equal("MapPluginUsing.xml", Path.GetFileName(list.FullPath));
            var dll = list.Children.Single();
            Assert.Equal(FileKind.AtsExPlugin, dll.Kind);
            Assert.True(root.DescendantsAndSelf().First(n => n.Kind == FileKind.Route).UsesAtsEx);
        }

        [Fact]
        public void Xml_MissingNames_AreNotReferenced()
        {
            if (!OnWindows) return;
            MakeRoute();
            Write("r\\Plugin\\P\\there.png", "png");
            string cfg = Write("r\\Plugin\\P\\Config2.xml",
                "<Config>\n<R DaytimePath=\"Panel/rain.png\" />\n<S Path=\"there.png\" />\n</Config>\n");
            var root = new RefScanner().ScanRoot(cfg);
            // ファイルの無い値(運転台の部品を名前で見分けるためのもの)は入れず、あるものだけ入れる
            Assert.Equal(new[] { "there.png" }, root.Children.Select(c => Path.GetFileName(c.FullPath)).ToArray());
        }

        [Fact]
        public void Publish_IncludesWholePluginFolder_ExceptLogs()
        {
            if (!OnWindows) return;
            var plan = Publisher.BuildRoute(new[] { MakeRoute() });
            bool Checked(string rel) => plan.Items.TryGetValue(rel, out var i) && i.Checked;
            Assert.True(Checked("r\\MapPluginUsing.xml"));
            Assert.True(Checked("r\\Plugin\\P\\a.dll"));
            Assert.True(Checked("r\\Plugin\\P\\dep.dll"));
            Assert.True(Checked("r\\Plugin\\P\\Config.xml"));
            Assert.True(Checked("r\\Plugin\\P\\img\\lamp on_0.png"));
            Assert.False(Checked("r\\Plugin\\P\\Log\\a.log"));
            Assert.False(Checked("r\\Plugin\\P\\b.log"));
            Assert.DoesNotContain(plan.AllWarnings(), w => w.Contains("rain.png"));
        }

        [Fact]
        public void PluginFolderRecursive_NotForRouteOrVehicleFolder()
        {
            if (!OnWindows) return;
            // 路線のフォルダそのものにある DLL は、下のフォルダ(路線のファイル)まで含めない
            Write("q\\map.txt", "BveTs Map 2.02\nBveEx.MapPlugin.Load('MapPluginUsing.xml');\n");
            Write("q\\MapPluginUsing.xml", "<BveExPluginUsing><Assembly Path=\"top.dll\" /></BveExPluginUsing>\n");
            Write("q\\top.dll", "MZ");
            Write("q\\Structures\\big.x", "xof 0303txt 0032\n");
            string s = Write("t.txt", "BveTs Scenario 2.00\nRoute = q\\map.txt\n");
            var plan = Publisher.BuildRoute(new[] { s });
            Assert.True(plan.Items["q\\top.dll"].Checked);
            Assert.False(plan.Items.TryGetValue("q\\Structures\\big.x", out var item) && item.Checked);
        }

        [Fact]
        public void ListTrim_KeysInPluginDll_AreKept()
        {
            string dll = Path.Combine(dir, "p.dll");
            var bytes = new byte[] { 0x4D, 0x5A, 0, 0, 1 }.Concat(Encoding.Unicode.GetBytes("lamp on")).Concat(new byte[] { 0, 0, 7, 7 }).ToArray();
            File.WriteAllBytes(dll, bytes);
            var t = new ListTrim();
            t.CollectFromDll(dll);
            Assert.True(t.IsUsed("lamp on"));
            Assert.False(t.IsUsed("lamp off"));
        }
    }
}
