using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// DcPackInstall.Detect: 入っているパックの版の見分け。
    /// 版は本体(プラグイン DLL・PluginSettings)で決め、ノッチ曲線は判定に使わないことを確かめる。
    /// 実物の DLL は用意できないので、ファイルの有無の層分けを性質として検証する。
    /// </summary>
    public class DcDetectTests : IDisposable
    {
        private readonly List<string> dirs = new List<string>();
        private readonly DcPackData data = DcPackData.Instance;

        public void Dispose()
        {
            foreach (var d in dirs) { try { Directory.Delete(d, true); } catch (Exception) { } }
        }

        private string MakePack(IEnumerable<string> relPaths)
        {
            string dir = Path.Combine(Path.GetTempPath(), "bveref-pack-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            dirs.Add(dir);
            foreach (var rel in relPaths)
            {
                string f = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                File.WriteAllBytes(f, Array.Empty<byte>());
            }
            return dir;
        }

        [Fact]
        public void NotchFiles_DoNotChangeVersionDecision()
        {
            int latest = data.Latest.Index;
            var settings = data.ListedAt(latest).Where(p => p.StartsWith("pluginsettings/")).ToList();
            Assert.NotEmpty(settings);
            var notch = data.ListedAt(latest).Where(p => p.StartsWith("notch/")).ToList();
            Assert.NotEmpty(notch);

            var a = DcPackInstall.Detect(MakePack(settings), data);
            var b = DcPackInstall.Detect(MakePack(settings.Concat(notch)), data);

            Assert.True(a.HasCore);
            Assert.Equal(a.Matching, b.Matching);
            Assert.Equal(a.Nearest, b.Nearest);
            Assert.Equal(a.NearestDiff, b.NearestDiff);
            // ノッチが無い分は「差」として伝わる(判定そのものは変わらない)
            Assert.True(a.NotchDiff > 0);
            Assert.True(b.NotchDiff <= a.NotchDiff);
            Assert.Contains("ノッチ曲線に差", a.Describe(data));
        }

        [Fact]
        public void NoCoreFiles_CannotDecide()
        {
            var p = DcPackInstall.Detect(MakePack(new[] { "notch/kiha40/brake/params.csv" }), data);
            Assert.False(p.HasCore);
            Assert.Contains("版を判定できません", p.Describe(data));
        }
    }
}
