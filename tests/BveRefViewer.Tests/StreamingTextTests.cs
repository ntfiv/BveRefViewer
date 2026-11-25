using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// 1行ずつ読む読み込み(BveText.OpenLines)が、全体を読む読み込み(BveText.Read)と同じ結果になること。
    /// 文字コード(BOM・ヘッダーの指定・自動判定・指定違いの警告)、改行(CR+LF・LF・CR・混在)、
    /// 1MB を超えて少しずつ読むファイル(多バイト文字が読む区切りをまたぐ)を確かめる。
    /// .x のテクスチャも、行をまたぐ書き方・64MB を超えるファイルで確かめる。
    /// </summary>
    public class StreamingTextTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "bveref-stream-" + Guid.NewGuid().ToString("N"));
        private static readonly Encoding Sjis = Encoding.GetEncoding(932);

        public StreamingTextTests() { Directory.CreateDirectory(dir); }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }

        private string Write(string name, byte[] bytes)
        {
            string p = Path.Combine(dir, name);
            File.WriteAllBytes(p, bytes);
            return p;
        }

        /// <summary>同じファイルを2通りで読み、行・文字コード名・警告・ヘッダーが一致することを確かめる。</summary>
        private static void AssertSame(string path)
        {
            var whole = BveText.Read(path, int.MaxValue);
            using (var s = BveText.OpenLines(path))
            {
                Assert.Equal(whole.EncodingName, s.EncodingName);
                Assert.Equal(whole.EncodingWarning, s.EncodingWarning);
                Assert.Equal(whole.HeaderType, s.HeaderType);
                Assert.Equal(whole.HeaderVersion, s.HeaderVersion);
                Assert.Equal(whole.FirstLineIsHeader, s.FirstLineIsHeader);
                Assert.Equal(whole.IsBveTs, s.IsBveTs);
                Assert.Equal(whole.HasBom, s.HasBom);
                Assert.Equal(whole.Encoding.CodePage, s.Encoding.CodePage);
                Assert.Equal(whole.Lines, s.Lines.ToArray());
            }
        }

        public static IEnumerable<object[]> Cases()
        {
            string jp = "Panel = パネル\\計器.txt";
            yield return new object[] { "utf8.txt", new UTF8Encoding(false).GetBytes("BveTs Vehicle 2.00:utf-8\r\n" + jp + "\r\n") };
            yield return new object[] { "utf8bom.txt", new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes("BveTs Vehicle 2.00:shift_jis\n" + jp)).ToArray() };
            yield return new object[] { "utf16le.txt", Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("BveTs Vehicle 2.00\r\n" + jp + "\r")).ToArray() };
            yield return new object[] { "utf16be.txt", Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes("BveTs Vehicle 2.00\n" + jp)).ToArray() };
            yield return new object[] { "sjis_auto.txt", Sjis.GetBytes("BveTs Vehicle 2.00\r\n" + jp + "\r\n") };
            yield return new object[] { "sjis_declared.txt", Sjis.GetBytes("BveTs Vehicle 2.00:shift_jis\r\n" + jp) };
            // ヘッダーは UTF-8 なのに中身は Shift_JIS(警告が出る)
            yield return new object[] { "mismatch.txt", Sjis.GetBytes("BveTs Vehicle 2.00:utf-8\r\n" + jp + "\r\n") };
            // ヘッダーは Shift_JIS なのに中身は UTF-8
            yield return new object[] { "mismatch2.txt", Encoding.UTF8.GetBytes("BveTs Vehicle 2.00:shift_jis\n" + jp) };
            yield return new object[] { "ascii.txt", Encoding.ASCII.GetBytes("Panel = a.txt\rSound = b.txt\n\r\nX\r") };
            yield return new object[] { "mixed_eol.txt", Encoding.UTF8.GetBytes("a\r\nb\nc\rd\r\n\r\ne") };
            yield return new object[] { "empty.txt", new byte[0] };
            yield return new object[] { "only_newline.txt", Encoding.ASCII.GetBytes("\r\n") };
            // UTF-8 として正しくない(途中で切れた)ファイル → Shift_JIS として読む
            yield return new object[] { "broken.txt", new byte[] { 0x41, 0x0D, 0x0A, 0xE3, 0x81 } };
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public void SmallFiles_SameAsWholeRead(string name, byte[] bytes) => AssertSame(Write(name, bytes));

        [Theory]
        [InlineData("utf-8", 65001)]
        [InlineData("shift_jis", 932)]
        public void LargeFile_SameAsWholeRead(string declared, int codePage)
        {
            // 1MB を超えると少しずつ読む。日本語(多バイト)の行を並べて、読む区切り(64KB)を文字がまたぐようにする
            var enc = Encoding.GetEncoding(codePage);
            var sb = new StringBuilder("BveTs Map 2.02:" + declared + "\r\n");
            for (int i = 0; sb.Length < 1_500_000; i++)
                sb.Append("Structure.Load('ストラクチャー\\リスト").Append(i).Append(".txt'); # コメント").Append(i % 3 == 0 ? "\n" : "\r\n");
            AssertSame(Write("large_" + codePage + ".txt", enc.GetBytes(sb.ToString())));
        }

        [Fact]
        public void LargeFile_LineBreakOnReadBoundary()
        {
            // 少しずつ読む区切り(32KB)のちょうど境目に「\r\n」や「\r」が来ても、Read と同じ行になる
            const int chunk = 32 * 1024;
            var sb = new StringBuilder();
            sb.Append('a', chunk - 1).Append("\r\n");              // 「\r」が1回目の最後、「\n」が2回目の最初
            sb.Append('b', chunk - 2).Append("\r");                 // 「\r」だけが2回目の最後(次は「c」)
            sb.Append('c', chunk - 1).Append("\n\r");               // 「\n」が最後、「\r」が次の最初
            while (sb.Length < 1_200_000) sb.Append("line\r\n");
            sb.Append("end");
            AssertSame(Write("boundary.txt", Encoding.ASCII.GetBytes(sb.ToString())));
        }

        [Fact]
        public void LargeFile_HeaderMismatch_StillWarns()
        {
            // 指定は UTF-8・中身は Shift_JIS の大きなファイル: 少しずつ調べても、全体を調べたのと同じ警告になる
            var sb = new StringBuilder("BveTs Map 2.02:utf-8\r\n");
            while (sb.Length < 1_200_000) sb.Append("# ああああ\r\n");
            string p = Write("large_mismatch.txt", Sjis.GetBytes(sb.ToString()));
            AssertSame(p);
            using (var s = BveText.OpenLines(p)) Assert.NotNull(s.EncodingWarning);
        }

        // 文字コードの自動判定は中身を 32KB ずつ調べて決める。区切りの境目で多バイト文字が割れるファイルでも、
        // 正しい文字コードで読めること(Read と OpenLines の一致ではなく、判定結果そのもの)を確かめる。
        // (以前は検証に GetCharCount を使っていて、境目で割れた文字を「不正」と誤判定し、
        //  UTF-8 のファイルを Shift_JIS と決めて文字化けしていた)
        private static string StraddleContent(string header, string jp)
        {
            // ヘッダー行の後ろを ASCII で埋め、最初の日本語の文字がバイト位置 32767 から始まる
            // (UTF-8 では 32767〜32769、Shift_JIS では 32767〜32768 で、32KB の区切りをまたぐ)ようにする
            int headerBytes = Encoding.UTF8.GetByteCount(header + "\n");
            return header + "\n" + new string('a', 32767 - headerBytes) + jp + "\n" + jp + "\n";
        }

        [Fact]
        public void Utf8NoDeclared_CharStraddlingScanBoundary_IsUtf8()
        {
            string jp = "日本語フォルダ\\日本語ファイル.x";
            string p = Write("u8_straddle.txt", new UTF8Encoding(false).GetBytes(
                StraddleContent("BveTs Structure List 2.00", jp)));
            var whole = BveText.Read(p, int.MaxValue);
            Assert.Equal(65001, whole.Encoding.CodePage);
            Assert.Contains(jp, whole.Lines[1]);
            using (var s = BveText.OpenLines(p))
            {
                Assert.Equal(65001, s.Encoding.CodePage);
                Assert.Contains(jp, s.Lines.ToArray()[1]);
            }
        }

        [Fact]
        public void Utf8DeclaredSjis_CharStraddlingScanBoundary_WarnsAndReadsUtf8()
        {
            string jp = "日本語フォルダ\\日本語ファイル.x";
            string p = Write("u8_straddle_decl.txt", new UTF8Encoding(false).GetBytes(
                StraddleContent("BveTs Structure List 2.00:shift_jis", jp)));
            var whole = BveText.Read(p, int.MaxValue);
            Assert.Equal(65001, whole.Encoding.CodePage);
            Assert.NotNull(whole.EncodingWarning);
            Assert.Contains(jp, whole.Lines[1]);
        }

        [Fact]
        public void SjisDeclaredUtf8_CharStraddlingScanBoundary_WarnsAndReadsSjis()
        {
            string jp = "日本語フォルダ\\日本語ファイル.x";
            string p = Write("sjis_straddle_decl.txt", Sjis.GetBytes(
                StraddleContent("BveTs Structure List 2.00:UTF-8", jp)));
            var whole = BveText.Read(p, int.MaxValue);
            Assert.Equal(932, whole.Encoding.CodePage);
            Assert.NotNull(whole.EncodingWarning);
            Assert.Contains(jp, whole.Lines[1]);
        }

        [Fact]
        public void Cancel_StopsReading()
        {
            var sb = new StringBuilder();
            while (sb.Length < 3_000_000) sb.Append("line\n");
            string p = Write("cancel.txt", Encoding.ASCII.GetBytes(sb.ToString()));
            var cts = new CancellationTokenSource();
            using (var s = BveText.OpenLines(p, cts.Token))
            {
                int n = 0;
                Assert.Throws<OperationCanceledException>(() =>
                {
                    foreach (var _ in s.Lines) if (++n == 10) cts.Cancel();
                });
                Assert.True(n < 100_000); // 途中で止まった
            }
        }

        // ------------------------------------------------------------------
        // .x のテクスチャ
        // ------------------------------------------------------------------

        /// <summary>以前の読み方(全体を1つの文字列にして正規表現で探す)。結果が同じことの比べ先。</summary>
        private static List<(string, int)> OldWay(string path)
        {
            var re = new Regex(@"TextureFilename\s*\{\s*""(?<path>[^""]*)""", RegexOptions.IgnoreCase);
            string all = string.Join("\n", BveText.Read(path, int.MaxValue).Lines);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<(string, int)>();
            int lineNo = 1, scanned = 0;
            foreach (Match m in re.Matches(all))
            {
                for (; scanned < m.Index; scanned++) if (all[scanned] == '\n') lineNo++;
                string p = m.Groups["path"].Value.Replace("\\\\", "\\").Trim();
                if (p.Length > 0 && seen.Add(p)) list.Add((p, lineNo));
            }
            return list;
        }

        [Fact]
        public void XTextures_SameAsOldWay()
        {
            string x =
                "xof 0302txt 0064\r\n" +
                "template TextureFilename {\r\n <A42790E1-7810-11cf-8F52-0040333594A3>\r\n STRING filename;\r\n}\r\n" +
                "Material m1 { 1.0;1.0;1.0;1.0;; 0.0; 0.0;0.0;0.0;; 0.0;0.0;0.0;;\r\n" +
                "  TextureFilename {\r\n    \"tex\\\\a.png\";\r\n  }\r\n}\r\n" +
                "Material m2 { TextureFilename { \"b.png\"; } } Material m3 { textureFILENAME{\"c.png\";} }\r\n" +
                "Material m4 { TextureFilename\r\n{\r\n\r\n\"d.png\";\r\n}\r\n}\r\n" +
                "Material m5 { TextureFilename { \"B.PNG\"; } }\r\n" + // 大文字小文字違いの重複は1回
                "// TextureFilename があるだけの行\r\n" +
                "Material m6 { TextureFilename { \"e.png\"; } }\r\n";
            string p = Write("model.x", Encoding.ASCII.GetBytes(x));
            var expected = OldWay(p);
            var actual = RefScanner.ReadXTextures(p).Textures;
            Assert.Equal(expected, actual);
            Assert.Equal(new[] { @"tex\a.png", "b.png", "c.png", "d.png", "e.png" }, actual.Select(t => t.path));
        }

        [Fact]
        public void XTextures_LargeFile_SameAsOldWay()
        {
            // 1MB を超える .x は1行ずつ読む。行をまたぐ書き方・テンプレートの宣言・重複を、前後に詰め物をはさんで確かめる
            var sb = new StringBuilder("xof 0302txt 0064\r\ntemplate TextureFilename {\r\n <A42790E1-7810-11cf-8F52-0040333594A3>\r\n STRING filename;\r\n}\r\n");
            string pad = new string(' ', 200) + "\r\n";
            string[] mats =
            {
                "Material m1 { TextureFilename {\r\n    \"tex\\\\a.png\";\r\n  } }\r\n",
                "Material m2 { TextureFilename { \"b.png\"; } } Material m3 { textureFILENAME{\"c.png\";} }\r\n",
                "Material m4 { TextureFilename\r\n{\r\n\r\n\"d.png\";\r\n}\r\n}\r\n",
                "Material m5 { TextureFilename { \"B.PNG\"; } }\r\n",
                "// TextureFilename があるだけの行\r\nMaterial m6 { TextureFilename { \"e.png\"; } }\r\n",
            };
            foreach (var m in mats) { for (int i = 0; i < 2000; i++) sb.Append(pad); sb.Append(m); }
            string p = Write("large_model.x", Encoding.UTF8.GetBytes(sb.ToString()));
            Assert.True(new FileInfo(p).Length > 1024 * 1024);
            Assert.Equal(OldWay(p), RefScanner.ReadXTextures(p).Textures);
        }

        [Fact]
        public void XTextures_BeyondOld64MBLimit_AreFound()
        {
            // 以前は 64MB で読むのをやめていたため、後ろの方のテクスチャを見落としていた。今は最後まで読む
            string p = Path.Combine(dir, "huge.x");
            using (var w = new StreamWriter(p, false, Encoding.ASCII))
            {
                w.Write("xof 0302txt 0064\r\nMaterial a { TextureFilename { \"first.png\"; } }\r\n");
                string filler = new string(' ', 1000) + "\r\n";
                long written = 0;
                while (written < 66L * 1024 * 1024) { w.Write(filler); written += filler.Length; }
                w.Write("Material z { TextureFilename {\r\n \"last.png\"; } }\r\n");
            }
            var t = RefScanner.ReadXTextures(p).Textures.Select(x => x.path).ToList();
            Assert.Equal(new[] { "first.png", "last.png" }, t);
        }
    }
}
