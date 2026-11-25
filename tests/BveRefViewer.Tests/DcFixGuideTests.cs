using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// DcFixGuide / DcFixStep: 気動車車両パック最新版への直し方(表示だけ)。
    /// ファイルは書き換えず、書き換える前と後の行を正しく示すことを押さえる。
    /// </summary>
    public class DcFixGuideTests : IDisposable
    {
        private readonly string dir;
        private static readonly Encoding Sjis = Encoding.GetEncoding(932);

        public DcFixGuideTests()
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
            var e = new DcFixStep { Find = @"X\s*=.*$", Replace = "X = $100" };
            Assert.Equal("X = $100", e.ReplaceIn("X = 5"));
        }

        [Fact]
        public void Describe_ShowsBeforeAndAfter_AndDoesNotWriteFile()
        {
            string f = Path.Combine(dir, "pluginparams.txt");
            File.WriteAllText(f, "[C26.dll]\nFoo = 1\n", Sjis);
            byte[] before = File.ReadAllBytes(f);

            var guide = new DcFixGuide();
            guide.Edits.Add(new DcFixStep
            {
                File = f, Line = 1, Find = @"\[\s*C26\.dll\s*\]", Replace = "[AutomaticBrakeSystem.dll]",
                Insert = new List<string> { "SystemType = DE" }, Description = "見出しを変える",
            });
            guide.Edits.Add(new DcFixStep { File = f, Line = 2, Insert = new List<string> { "PistonArea = 0.635" }, Description = "足す" });
            string text = guide.Describe();

            // 書き換える前(-)と後(+)、足す行(+)を示す
            Assert.Contains("- [C26.dll]", text);
            Assert.Contains("+ [AutomaticBrakeSystem.dll]", text);
            Assert.Contains("+ SystemType = DE", text);
            Assert.Contains("Foo = 1   ← この行の後ろに足す", text);
            Assert.Contains("+ PistonArea = 0.635", text);
            // ファイルはそのまま(バックアップも作らない)
            Assert.Equal(before, File.ReadAllBytes(f));
            Assert.Single(Directory.GetFiles(dir));
        }

        [Fact]
        public void Describe_WhenTextNotFound_SaysSo()
        {
            // 書き換える文字列が行に無ければ、そう書く(違う行を示さない)
            string f = Path.Combine(dir, "pluginparams.txt");
            File.WriteAllText(f, "[AutomaticBrakeSystem.dll]\n", Sjis);
            var guide = new DcFixGuide();
            guide.Edits.Add(new DcFixStep { File = f, Line = 1, Find = "ZZZ_NOT_PRESENT", Replace = "ZZZ", Description = "合わない" });
            Assert.Contains("(書き換える文字列が見つかりません)", guide.Describe());
        }

        [Fact]
        public void MakeRelative_PointsFromSoundFolderToPack()
        {
            // Windows のパス(C:\…)の扱いを確かめるので、Windows でだけ動かす(Linux では Path が「\」を区切りとみなさない)
            if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) return;
            // 音の設定に足す行: 車両の Sound.txt のフォルダから、パックの音を相対パスで指す
            string rel = DcFixGuide.MakeRelative(@"C:\S\ntfiv\train\JRW_DC120\ATS\PluginData\De1a",
                                                 @"C:\S\BveDcTrainPack-master\Sound\Brake\B3a\Exhaust.wav");
            Assert.Equal(@"..\..\..\..\..\..\BveDcTrainPack-master\Sound\Brake\B3a\Exhaust.wav", rel);
            Assert.Equal(@"D:\x.wav", DcFixGuide.MakeRelative(@"C:\a", @"D:\x.wav"));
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
    }
}
