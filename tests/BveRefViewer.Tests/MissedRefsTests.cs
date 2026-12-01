using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// 公開用にまとめるときに抜けていた参照(BVE データ軽量化の試作で見つかったもの):
    /// リストの「;」で始まる行、バイナリ形式の .x のテクスチャ、BveEX のプラグインの XML に書かれた .x。
    /// </summary>
    public class MissedRefsTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "bveref-missed-" + Guid.NewGuid().ToString("N"));
        private static bool OnWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        public MissedRefsTests() { Directory.CreateDirectory(dir); }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }

        private string Write(string rel, string content)
        {
            string p = Path.Combine(dir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, content, new UTF8Encoding(false)); // BOM を付けない(.x の先頭は「xof 」でないといけない)
            return p;
        }

        [Fact]
        public void StructureList_SemicolonLine_IsLoadedWithWarning()
        {
            if (!OnWindows) return; // パスの区切り「\」を使うため
            Write("a.x", "xof 0303txt 0032\n");
            Write("b.x", "xof 0303txt 0032\n");
            Write("c.x", "xof 0303txt 0032\n");
            Write("s.csv", "BveTs Structure List 2.00\n" +
                           "a,a.x\n" +
                           ";b,b.x\n" +            // BVE はコメントにしない(「;b」というキー)
                           ";//説明,\n" +           // 「//」から後ろはコメント
                           "#c,c.x\n");             // 「#」はコメント
            string map = Write("map.txt", "BveTs Map 2.02\nStructure.Load('s.csv');\n");
            var root = new RefScanner().ScanRoot(map);
            var list = root.DescendantsAndSelf().First(n => n.Kind == FileKind.StructureList);
            var names = list.Children.Select(c => Path.GetFileName(c.FullPath)).ToList();
            Assert.Equal(new[] { "a.x", "b.x" }, names);
            var b = list.Children.Single(c => c.Key == ";b");
            Assert.True(b.Exists);
            Assert.Contains(b.Warnings, w => w.Contains("コメントになりません"));
            Assert.Empty(list.Children.Single(c => c.Key == "a").Warnings);
        }

        [Fact]
        public void SignalList_Semicolon_IsStillComment()
        {
            // 信号現示リスト・停車場リストは今までどおり「;」をコメントとする
            Assert.Equal("", RefScanner.StripListComment("#x,y.x"));
            Assert.Equal(";x,y.x", RefScanner.StripListComment(";x,y.x"));
            Assert.Equal(";", RefScanner.StripListComment(";//説明"));
        }

        /// <summary>バイナリ形式の .x を作る(Material { … TextureFilename { "tex.png"; } } と小数の並び)。</summary>
        private static byte[] BinaryX(string texture)
        {
            var ms = new MemoryStream();
            var bw = new BinaryWriter(ms);
            bw.Write(Encoding.ASCII.GetBytes("xof 0303bin 0032"));
            void Name(string s) { bw.Write((ushort)1); bw.Write(s.Length); bw.Write(Encoding.ASCII.GetBytes(s)); }
            Name("Material");
            bw.Write((ushort)0x0A);                               // {
            bw.Write((ushort)7); bw.Write(11u);                   // 小数 11 個(色・光沢)
            for (int i = 0; i < 11; i++) bw.Write(1.0f);
            Name("TextureFilename");
            bw.Write((ushort)0x0A);
            var sb = Encoding.GetEncoding(932).GetBytes(texture);
            bw.Write((ushort)2); bw.Write(sb.Length); bw.Write(sb); bw.Write((ushort)0x14); // 文字列 + ;
            bw.Write((ushort)0x0B);                               // }
            bw.Write((ushort)0x0B);
            return ms.ToArray();
        }

        [Fact]
        public void BinaryX_TexturesAreRead()
        {
            var info = new RefScanner.XTextureInfo();
            Assert.True(RefScanner.ReadBinaryXTextures(BinaryX("tex\\赤.png"), info));
            Assert.Equal("tex\\赤.png", info.Textures.Single().path);
        }

        [Fact]
        public void BinaryX_FileIsExpanded()
        {
            if (!OnWindows) return;
            string x = Path.Combine(dir, "m.x");
            File.WriteAllBytes(x, BinaryX("t.dds"));
            Write("t.dds", "DDS ");
            var info = RefScanner.ReadXTextures(x);
            Assert.False(info.NotText);
            Assert.Equal("t.dds", info.Textures.Single().path);
        }

        [Fact]
        public void BinaryX_BrokenToken_IsNotText()
        {
            var b = BinaryX("t.png").ToList();
            b.AddRange(new byte[] { 0xFF, 0x7F }); // 知らないトークン
            var info = new RefScanner.XTextureInfo();
            Assert.False(RefScanner.ReadBinaryXTextures(b.ToArray(), info));
        }

        [Fact]
        public void PluginXml_AttributeModel_IsReferenced()
        {
            if (!OnWindows) return;
            Write("815oi\\N0_McR.x", "xof 0303txt 0032\nMaterial { 1;1;1;1;; 0; 0;0;0;; 0;0;0;; TextureFilename { \"car.png\"; } }\n");
            Write("815oi\\car.png", "png");
            string xml = Write("VehicleStructure.Config.xml",
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
                "<Config xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">\n" +
                "  <Structure Model=\"815oi\\N0_McR.x\" Distance=\"0\" Span=\"14\" />\n" +
                "  <!-- <Structure Model=\"old.x\" /> -->\n" +
                "  <Path>815oi\\car.png</Path>\n" +
                "</Config>\n");
            var root = new RefScanner { CheckTextures = true }.ScanRoot(xml);
            var model = root.Children.Single(c => c.Key == "Model");
            Assert.Equal(FileKind.Model, model.Kind);
            Assert.True(model.Exists);
            Assert.Contains(model.Children, c => Path.GetFileName(c.FullPath) == "car.png" && c.Exists); // .x のテクスチャもたどる
            Assert.Contains(root.Children, c => c.Key == "Path");
            Assert.DoesNotContain(root.Children, c => c.FullPath.EndsWith("old.x")); // コメントの中は読まない
        }
    }
}
