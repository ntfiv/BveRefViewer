using System;
using System.IO;
using System.Text;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>BveText: 文字コードの判定とヘッダーの解析。</summary>
    public class BveTextTests : IDisposable
    {
        private readonly string dir;
        private static readonly Encoding Sjis = Encoding.GetEncoding(932);

        public BveTextTests()
        {
            dir = Path.Combine(Path.GetTempPath(), "bveref-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }

        private string Write(string name, string content, Encoding enc)
        {
            string p = Path.Combine(dir, name);
            File.WriteAllText(p, content, enc);
            return p;
        }

        [Fact]
        public void HeaderSaysUtf8_ButContentIsSjis_WarnsAndDecodesAsSjis()
        {
            string p = Write("mismatch.txt", "BveTs Vehicle 2.00:UTF-8\n# 日本語テスト\n", Sjis);
            var t = BveText.Read(p);
            Assert.NotNull(t.EncodingWarning);
            Assert.Contains("日本語", t.Lines[1]);
        }

        [Fact]
        public void HeaderSaysSjis_ButContentIsUtf8_Warns()
        {
            string p = Write("mismatch2.txt", "BveTs Vehicle 2.00:shift_jis\n# 日本語テスト\n", new UTF8Encoding(false));
            var t = BveText.Read(p);
            Assert.NotNull(t.EncodingWarning);
            Assert.Contains("日本語", t.Lines[1]);
        }

        [Fact]
        public void BomUtf8_WithSjisHeader_NoWarning()
        {
            // BOM 付きは BOM の文字コードで読まれるので警告しない(公式の内房線にも実例がある、という仕様)
            string p = Write("bom.txt", "BveTs Vehicle 2.00:shift_jis\n# 日本語\n", new UTF8Encoding(true));
            var t = BveText.Read(p);
            Assert.Null(t.EncodingWarning);
            Assert.Equal("Vehicle", t.HeaderType);
            Assert.Equal("2.00", t.HeaderVersion);
        }

        [Fact]
        public void PerformanceTableHeader_TrailingCommas()
        {
            string p = Write("table.csv", "BveTs Vehicle Performance Table 1.00,,,,,\n0,0\n", Sjis);
            var t = BveText.Read(p);
            Assert.NotNull(t.HeaderType);
            Assert.Contains("Performance Table", t.HeaderType);
            Assert.True(t.FirstLineIsHeader);
        }
    }
}
