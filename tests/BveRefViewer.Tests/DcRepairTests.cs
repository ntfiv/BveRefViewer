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

        [Fact(Skip = "既知の問題: 同じファイルで置換が失敗しても挿入が適用され、部分的に書き換わったファイルが残る。" +
                      "DcRepairPlan.Apply をファイル単位で原子的にしたら、この Skip を外して期待どおりになるか確認する")]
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
