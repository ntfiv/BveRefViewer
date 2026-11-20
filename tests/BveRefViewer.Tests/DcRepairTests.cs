using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// DcRepairPlan / DcRepairEdit: 応急修復の書き換え。
    /// ファイルを書き換える機能なので、正常系(バックアップ・挿入)と置換文字列の扱いを押さえる。
    /// </summary>
    public class DcRepairTests : IDisposable
    {
        private readonly string dir;
        private static readonly Encoding Sjis = Encoding.GetEncoding(932);

        public DcRepairTests()
        {
            dir = Path.Combine(Path.GetTempPath(), "bveref-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }

        [Fact]
        public void ReplaceIn_DollarInReplacement_IsLiteral()
        {
            // 置換後の文字列に $ があっても、正規表現のグループ参照として解釈しない
            var e = new DcRepairEdit { Find = @"X\s*=.*$", Replace = "X = $100" };
            Assert.Equal("X = $100", e.ReplaceIn("X = 5"));
        }

        [Fact]
        public void Apply_InsertsLines_AndCreatesBackup()
        {
            string f = Path.Combine(dir, "pluginparams.txt");
            File.WriteAllText(f, "[AutomaticBrakeSystem.dll]\nSystemType = DE\nFoo = 1\n", Sjis);

            var plan = new DcRepairPlan();
            plan.Edits.Add(new DcRepairEdit
            {
                File = f, Line = 3,
                Insert = new List<string> { "PistonArea = 0.635" },
                Description = "insert test",
            });
            var log = plan.Apply();

            string after = File.ReadAllText(f, Sjis);
            Assert.Contains("PistonArea = 0.635", after);
            Assert.Single(Directory.GetFiles(dir, "pluginparams.txt.bak_*"));
            Assert.Contains(log, l => l.StartsWith("✓"));
        }

        [Fact]
        public void MakeRelative_PointsFromSoundFolderToPack()
        {
            // 音の設定に足す行: 車両の Sound.txt のフォルダから、パックの音を相対パスで指す
            string rel = DcRepairPlan.MakeRelative(@"C:\S\ntfiv\train\JRW_DC120\ATS\PluginData\De1a",
                                                   @"C:\S\BveDcTrainPack-master\Sound\Brake\B3a\Exhaust.wav");
            Assert.Equal(@"..\..\..\..\..\..\BveDcTrainPack-master\Sound\Brake\B3a\Exhaust.wav", rel);
            Assert.Equal(@"D:\x.wav", DcRepairPlan.MakeRelative(@"C:\a", @"D:\x.wav"));
        }

        [Fact]
        public void LatestData_DeRequiresRpExhaustSound_C26DoesNot()
        {
            // 最新版の DE は音の設定に RpExhaust・B3aExhaust が必須(無いと読み込みで止まる)。C26 は RpExhaust を読まない
            var data = DcPackData.Instance;
            var brake = data.BrakeAt(data.Latest.Index);
            Assert.Contains("RpExhaust", brake.SoundRequired["DE"]);
            Assert.Contains("B3aExhaust", brake.SoundRequired["DE"]);
            // Default… 属性の付いた音(音量の既定値があるだけ)も必須(実機で Controller_0To1 が無いと止まった)
            Assert.Contains("Controller_0To1", brake.SoundRequired["DE"]);
            Assert.DoesNotContain("ShoeNoise", brake.SoundRequired["DE"]);
            Assert.DoesNotContain("RpExhaust", brake.SoundRequired["C26"]);
        }

        [Fact]
        public void Apply_TwiceInSameSecond_KeepsBothBackups()
        {
            // 同じ秒に2回修復しても、2回目がバックアップ名の重複で失敗しない
            string f = Path.Combine(dir, "pluginparams.txt");
            File.WriteAllText(f, "[AutomaticBrakeSystem.dll]\nSystemType = DE\n", Sjis);
            for (int i = 0; i < 2; i++)
            {
                var plan = new DcRepairPlan();
                plan.Edits.Add(new DcRepairEdit { File = f, Line = 2, Insert = new List<string> { "K" + i + " = 1" }, Description = "insert" });
                var log = plan.Apply();
                Assert.DoesNotContain(log, l => l.StartsWith("✗"));
            }
            Assert.Equal(2, Directory.GetFiles(dir, "pluginparams.txt.bak_*").Length);
            Assert.Empty(Directory.GetFiles(dir, "*.tmp_*"));
        }

        [Fact]
        public void Apply_WhenOneEditFails_NothingIsWritten()
        {
            string f = Path.Combine(dir, "pluginparams.txt");
            File.WriteAllText(f, "[AutomaticBrakeSystem.dll]\nSystemType = DE\nFoo = 1\n", Sjis);

            var plan = new DcRepairPlan();
            plan.Edits.Add(new DcRepairEdit { File = f, Line = 1, Find = "ZZZ_NOT_PRESENT", Replace = "ZZZ", Description = "will fail" });
            plan.Edits.Add(new DcRepairEdit { File = f, Line = 3, Insert = new List<string> { "InsertedKey = 9" }, Description = "insert" });
            plan.Apply();

            string after = File.ReadAllText(f, Sjis);
            Assert.DoesNotContain("InsertedKey", after);
        }
    }
}
