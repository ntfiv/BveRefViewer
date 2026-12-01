using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// Publisher: 公開用にまとめる。
    ///   Scenarios\me\train\V\vehicle.txt(自分の車両) が Panel(車両フォルダの中)と
    ///   Scenarios\Lib\common.txt(外部)を読む構成で、含めるもの・外部・空のフォルダ・コピーを確かめる。
    /// </summary>
    public class PublishTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "bveref-pub-" + Guid.NewGuid().ToString("N"));
        private string Scen => Path.Combine(dir, "Scenarios");
        private string VehDir => Path.Combine(Scen, "me", "train", "V");
        private static bool OnWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        private static readonly Encoding Sjis = Encoding.GetEncoding(932);

        public PublishTests()
        {
            if (!OnWindows) return;
            Directory.CreateDirectory(Path.Combine(VehDir, "Panel"));
            Directory.CreateDirectory(Path.Combine(Scen, "Lib"));
            File.WriteAllText(Path.Combine(VehDir, "Panel", "panel.txt"), "BveTs Instrument Panel 2.00\n", Sjis);
            File.WriteAllText(Path.Combine(Scen, "Lib", "sound.txt"), "BveTs Vehicle Sound 2.00\n", Sjis);
            File.WriteAllText(Path.Combine(VehDir, "vehicle.txt"),
                "BveTs Vehicle 2.00\nPanel = Panel\\panel.txt\nSound = ..\\..\\..\\Lib\\sound.txt\n", Sjis);
            File.WriteAllText(Path.Combine(VehDir, "readme.txt"), "説明", Sjis);
            File.WriteAllText(Path.Combine(Scen, "Readme_all.txt"), "説明", Sjis);
        }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }

        [Fact]
        public void FindScenariosRoot_IsAncestorNamedScenarios()
        {
            if (!OnWindows) return;
            Assert.Equal(Path.GetFullPath(Scen), Publisher.FindScenariosRoot(VehDir));
            Assert.Null(Publisher.FindScenariosRoot(Path.GetTempPath()));
        }

        [Fact]
        public void GuessScenariosRoot_IsAboveAuthorFolder()
        {
            if (!OnWindows) return;
            // 根\作者\Train\車両・根\作者\Trains\車両(大文字小文字は問わない)・根\作者\車両 は、どれも「根」
            Assert.Equal(@"D:\data\root", Publisher.GuessScenariosRoot(@"D:\data\root\author\Train\E217"));
            Assert.Equal(@"D:\data\root", Publisher.GuessScenariosRoot(@"D:\data\root\author\trains\E217\"));
            Assert.Equal(@"D:\data\root", Publisher.GuessScenariosRoot(@"D:\data\root\author\E217"));
            // 上が足りなければ推定しない
            Assert.Null(Publisher.GuessScenariosRoot(@"D:\E217"));
            Assert.Null(Publisher.GuessScenariosRoot(@"D:\Train\E217"));
        }

        [Fact]
        public void Vehicle_IncludesOwnFiles_LeavesOutExternal()
        {
            if (!OnWindows) return;
            var plan = Publisher.BuildVehicle(VehDir, Scen);

            // 読み込まれているファイルはチェック済み
            Assert.True(plan.Items[@"me\train\V\vehicle.txt"].Checked);
            Assert.True(plan.Items[@"me\train\V\Panel\panel.txt"].Checked);
            // Readme など読み込まれていないものは、チェックを外して並べる(車両フォルダの中と Scenarios 直下)
            Assert.False(plan.Items[@"me\train\V\readme.txt"].Checked);
            Assert.False(plan.Items["Readme_all.txt"].Checked);
            // Scenarios 直下のフォルダが違うもの(Lib)は外部: 含めず、「Lib_が必要です」を付けられる
            Assert.DoesNotContain(plan.Items.Keys, k => k.StartsWith("Lib"));
            var ext = Assert.Single(plan.Externals);
            Assert.Equal("Lib", ext.Name);
            Assert.Equal("Lib_が必要です", ext.PlaceholderName);
            // Scenarios から車両フォルダまでの間のフォルダ
            Assert.Contains("me", plan.Folders);
            Assert.Contains(@"me\train", plan.Folders);
        }

        [Fact]
        public void Vehicle_DirectlyUnderScenarios_IsOwn()
        {
            // 車両フォルダが Scenarios(にあたるフォルダ)の直下にあるとき、車両フォルダ自身が外部にならない
            // (Scenarios が無く、車両フォルダの1つ上を選んだとき。以前は何もチェックされなかった)
            if (!OnWindows) return;
            string root = Path.Combine(Scen, "me", "train");
            var plan = Publisher.BuildVehicle(VehDir, root);
            Assert.True(plan.Items[@"V\vehicle.txt"].Checked);
            Assert.True(plan.Items[@"V\Panel\panel.txt"].Checked);
            Assert.False(plan.Items[@"V\readme.txt"].Checked);
            Assert.Empty(plan.Externals);
            // 選んだフォルダの外のファイルは含められないことを知らせる
            Assert.Contains(plan.Warnings, w => w.Contains("Scenarios の外のファイル") && w.EndsWith("sound.txt"));
        }

        [Fact]
        public void AllWarnings_GuessedFiles_AreListedByName()
        {
            // マップの式から推定したファイルは、数の行に続けて1個ずつ名前と式を出す(「  」で始まる行)
            var plan = new PublishPlan();
            plan.Items[@"r\Map\b2.txt"] = new PublishItem { Rel = @"r\Map\b2.txt", Referenced = true, Checked = true, Note = "式から推定: 'b'+$x+'.txt'" };
            plan.Items[@"r\Map\b1.txt"] = new PublishItem { Rel = @"r\Map\b1.txt", Referenced = true, Checked = true, Note = "式から推定: 'b'+$x+'.txt'" };
            plan.Items[@"r\map.txt"] = new PublishItem { Rel = @"r\map.txt", Referenced = true, Checked = true };
            var w = plan.AllWarnings();
            Assert.Equal(3, w.Count);
            Assert.Contains("2 個", w[0]);
            Assert.Equal(@"  r\Map\b1.txt(式: 'b'+$x+'.txt')", w[1]);
            Assert.Equal(@"  r\Map\b2.txt(式: 'b'+$x+'.txt')", w[2]);
        }

        [Fact]
        public void Copy_PutsCheckedFilesUnderScenarios()
        {
            if (!OnWindows) return;
            var plan = Publisher.BuildVehicle(VehDir, Scen);
            plan.Items["Readme_all.txt"].Checked = true; // 利用者がチェックを付けた
            string extra = Path.Combine(dir, "extra.txt");
            File.WriteAllText(extra, "追加");
            Publisher.AddManualFile(plan, extra, @"me\train\V");
            string outDir = Path.Combine(dir, "out");

            int n = Publisher.Copy(plan, outDir);

            string o = Path.Combine(outDir, "Scenarios");
            Assert.Equal(4, n);
            Assert.True(File.Exists(Path.Combine(o, @"me\train\V\vehicle.txt")));
            Assert.True(File.Exists(Path.Combine(o, @"me\train\V\Panel\panel.txt")));
            Assert.True(File.Exists(Path.Combine(o, "Readme_all.txt")));
            Assert.True(File.Exists(Path.Combine(o, @"me\train\V\extra.txt")));
            Assert.False(File.Exists(Path.Combine(o, @"me\train\V\readme.txt")));
            Assert.True(Directory.Exists(Path.Combine(o, "Lib_が必要です")));
            Assert.False(Directory.Exists(Path.Combine(o, "Lib")));
        }

        [Fact]
        public void Output_InsideSourceScenarios_IsRefused()
        {
            if (!OnWindows) return;
            var plan = Publisher.BuildVehicle(VehDir, Scen);
            Assert.NotNull(Publisher.CheckOutput(plan, Path.Combine(Scen, "out")));
            Assert.Null(Publisher.CheckOutput(plan, Path.Combine(dir, "out")));
        }

        [Fact]
        public void FoundVehicles_SameFolder_AreOfferedUnchecked()
        {
            // シナリオは vehicle.txt だけを使う。同じ車両フォルダの vehicle2.txt は「見つけた車両」としてチェックなしで加わる
            if (!OnWindows) return;
            File.WriteAllText(Path.Combine(VehDir, "vehicle2.txt"), "BveTs Vehicle 2.00\nPanel = Panel\\panel.txt\n", Sjis);
            string scenario = Path.Combine(Scen, "s.txt");
            File.WriteAllText(scenario, "BveTs Scenario 2.00\nVehicle = me\\train\\V\\vehicle.txt\n", Sjis);

            var plan = Publisher.BuildRoute(new[] { scenario });
            var vehicles = Publisher.VehiclesOf(plan);
            Assert.Single(vehicles);
            Assert.Equal(1, Publisher.AddFoundVehicles(plan, vehicles));
            Assert.Equal(2, vehicles.Count);
            var found = vehicles[1];
            Assert.True(found.Found);
            Assert.False(found.Include);
            Assert.EndsWith("vehicle2.txt", found.Rel);

            // 既定のまま(見つけた車両は含めない)なら、vehicle2.txt は読み込まれていないファイルの扱い
            Publisher.AddVehicles(plan, vehicles);
            Assert.False(plan.Items[@"me\train\V\vehicle2.txt"].Checked);

            // 含めると選んだら、まとめるファイルになる
            var plan2 = Publisher.BuildRoute(new[] { scenario });
            var v2 = Publisher.VehiclesOf(plan2);
            Publisher.AddFoundVehicles(plan2, v2);
            foreach (var v in v2) v.Include = true;
            Publisher.AddVehicles(plan2, v2);
            Assert.True(plan2.Items[@"me\train\V\vehicle2.txt"].Checked);
        }

        [Fact]
        public void AllWarnings_UncheckedModels_AreOneLine()
        {
            // テクスチャを確認できない .x は、1つなら名前を、2つ以上なら数と例を1行で知らせる(ほかの知らせの後ろ)
            var plan = new PublishPlan();
            plan.Warnings.Add("見つからないファイル: a.x");
            Assert.Single(plan.AllWarnings());

            plan.UncheckedModels.Add(@"r\b.x");
            Assert.Contains(@"r\b.x", plan.AllWarnings()[1]);

            plan.UncheckedModels.Add(@"r\a.x");
            plan.UncheckedModels.Add(@"R\A.x"); // 大文字・小文字だけ違うものは同じファイル
            var w = plan.AllWarnings();
            Assert.Equal(2, w.Count);
            Assert.Equal("見つからないファイル: a.x", w[0]);
            Assert.Contains("2 個", w[1]);
            Assert.Contains(@"例: r\a.x", w[1]);
            Assert.Single(plan.Warnings); // 元の知らせの一覧は変えない
        }
    }
}
