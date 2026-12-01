using System;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// 「ファイルを最適化する」の部品: シナリオ専用のリスト(ListTrim)、.x のマテリアルの整理(XFile)、DDS(DdsWriter / DdsReader)、WAV。
    /// 画像ファイルの読み書き(TextureImage)と全体の流れ(FileOptimizer)は System.Drawing を使うので、ここでは試さない。
    /// </summary>
    public class OptimizeTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "bveref-opt-" + Guid.NewGuid().ToString("N"));

        public OptimizeTests() { Directory.CreateDirectory(dir); }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }

        private string Write(string name, string content)
        {
            string p = Path.Combine(dir, name);
            File.WriteAllText(p, content, new UTF8Encoding(false));
            return p;
        }

        private static string[] Lines(string path) => File.ReadAllLines(path).Where(l => l.Length > 0).ToArray();

        // ------------------------------------------------------------------
        // シナリオ専用のリスト
        // ------------------------------------------------------------------

        [Fact]
        public void ListTrim_KeepsOnlyUsedKeys()
        {
            string map = Write("map.txt",
                "BveTs Map 2.02\n" +
                "Structure.Load('s.csv');\nSound.Load('snd.csv');\nStation.Load('st.csv');\n" +
                "$n = 1;\n0;\n" +
                "Structure['a'].Put(0, 0, 0, 0, 0, 0, 0, 1, 25);\n" +
                "Repeater['r'].Begin0(0, 1, 25, 25, 'rep1');\n" +
                "Structure['p' + $n].Put(0, 0, 0, 0, 0, 0, 0, 1, 25); // 値の決まらない部分は「*」(p*)\n" +
                "# Structure['b'].Put(0, 0, 0, 0, 0, 0, 0, 1, 25);\n");
            string st = Write("st.csv", "BveTs Station List 2.00\nsta1,駅,10:00:00,10:01:00,20,10:01:00,0,10:00:00,1,arr1,dep1\n");
            string s = Write("s.csv", "BveTs Structure List 2.00\na,a.x\nb,b.x\nrep1,r.x\np1,p1.x\np2,p2.x\n;x,x.x\n;//説明,\n");
            string snd = Write("snd.csv", "BveTs Sound List 2.00\narr1,arr.wav\ns2,s2.wav\n");

            var t = new ListTrim();
            t.CollectFromMap(map);
            t.CollectFromKeyFile(st); // 停車場リストの到着音・発車音はサウンドリストのキー
            var r = t.Trim(s, "structure");
            Assert.False(r.Skipped);
            Assert.Equal(6, r.EntriesBefore); // 「;//説明,」はファイルが無いので数えない
            Assert.Equal(new[] { "BveTs Structure List 2.00", "a,a.x", "rep1,r.x", "p1,p1.x", "p2,p2.x" }, Lines(s));
            Assert.Contains(";x", r.RemovedKeys); // 「;」で始まる行は BVE が読み込むが、どこからも使われないので外れる
            t.Trim(snd, "sound");
            Assert.Equal(new[] { "BveTs Sound List 2.00", "arr1,arr.wav" }, Lines(snd));
        }

        [Fact]
        public void ListTrim_KeepsUsedKeyWithoutFile()
        {
            // 「Rail4,」のようにファイルの無いキーも BVE は読む(何も置かない)。マップで使うなら残さないと「キーが存在しません」になる
            string map = Write("map2.txt",
                "BveTs Map 2.02\nStructure.Load('s2.csv');\n0;\n" +
                "Repeater['Rail0'].Begin0(0, 1, 25, 25, 'Rail4');\n" +
                "Structure['Free703'].Put(0, 0, 0, 4, 0, 0, 0, 1, 25);\n");
            string s = Write("s2.csv", "BveTs Structure List 2.00,\nRail0,rail.x\nRail4,\nFree703,\nUnused,\n");
            var t = new ListTrim();
            t.CollectFromMap(map);
            t.Trim(s, "structure");
            // Rail0 は Repeater の名前として引用符の中にあるので、キーの候補として残る
            Assert.Equal(new[] { "BveTs Structure List 2.00,", "Rail0,rail.x", "Rail4,", "Free703," }, Lines(s));
        }

        [Fact]
        public void ListTrim_UnresolvedKey_KeepsList()
        {
            string map = Write("map.txt", "BveTs Map 2.02\nStructure.Load('s.csv');\n0;\nStructure[$k].Put(0, 0, 0, 0, 0, 0, 0, 1, 25);\n");
            string s = Write("s.csv", "BveTs Structure List 2.00\na,a.x\nb,b.x\n");
            string before = File.ReadAllText(s);
            var t = new ListTrim();
            t.CollectFromMap(map);
            var r = t.Trim(s, "structure");
            Assert.True(r.Skipped);
            Assert.Equal(before, File.ReadAllText(s)); // 書き換えない
        }

        // ------------------------------------------------------------------
        // .x のマテリアル
        // ------------------------------------------------------------------

        private const string XHeader = "xof 0303txt 0032\n";

        [Fact]
        public void XFile_RemovesUnusedAndMergesSameMaterials()
        {
            string x = Write("m.x", XHeader +
                "Mesh m {\n 3;\n 0;0;0;,\n 1;0;0;,\n 0;1;0;;\n 3;\n 3;0,1,2;,\n 3;0,2,1;,\n 3;1,2,0;;\n" +
                " MeshMaterialList {\n  3;\n  3;\n  0,\n  2,\n  0;\n" +
                "  Material { 1.000000;1.000000;1.000000;1.000000;; 5.0; 0;0;0;; 0;0;0;; TextureFilename { \"a.png\"; } }\n" +
                "  Material { 0.5;0.5;0.5;1.0;; 5.0; 0;0;0;; 0;0;0;; TextureFilename { \"b.png\"; } }\n" +
                "  Material { 1.0;1.0;1.0;1.0;; 5.0; 0;0;0;; 0;0;0;; TextureFilename { \"a.png\"; } }\n" +
                " }\n}\n");
            var xf = XFile.Load(x);
            var r = xf.CleanMaterials(true, true);
            Assert.Equal(1, r.RemovedUnused); // b.png のマテリアルはどの面にも使われていない
            Assert.Equal(1, r.Merged);        // 1 つ目と 3 つ目は同じ(数の書き方の違いは無視)
            Assert.DoesNotContain("b.png", r.TexturesAfter);
            xf.Save(x);

            var again = XFile.Load(x);
            var ml = again.All().Single(o => o.Type == "MeshMaterialList");
            Assert.Equal(new[] { "1", "3", "0", "0", "0" }, ml.Data.Take(5).ToArray());
            Assert.Single(ml.Children, c => c.Type == "Material");
            again.CountGeometry(out long v, out long f, out int meshes, out int mats);
            Assert.Equal(3, v); Assert.Equal(3, f); Assert.Equal(1, mats);
        }

        [Fact]
        public void XFile_RenameTextures_KeepsFolderPart()
        {
            string x = Write("r.x", XHeader + "Material { 1;1;1;1;; 0; 0;0;0;; 0;0;0;; TextureFilename { \"tex\\\\a.png\"; } }\n");
            var xf = XFile.Load(x);
            var map = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [Path.GetFullPath(Path.Combine(dir, "tex", "a.png"))] = Path.GetFullPath(Path.Combine(dir, "tex", "a.dds")),
            };
            Assert.Equal(1, xf.RenameTextures(x, map));
            Assert.Contains("\"tex\\\\a.dds\"", xf.Text);
        }

        // ------------------------------------------------------------------
        // DDS
        // ------------------------------------------------------------------

        private static Rgba Gradient(int w, int h, Func<int, int, byte> alpha)
        {
            var img = new Rgba { W = w, H = h, Px = new byte[w * h * 4] };
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int o = (y * w + x) * 4;
                    img.Px[o] = (byte)(x * 255 / (w - 1)); img.Px[o + 1] = (byte)(y * 255 / (h - 1)); img.Px[o + 2] = 128;
                    img.Px[o + 3] = alpha(x, y);
                }
            return img;
        }

        [Fact]
        public void Dds_Dxt1_RoundTrip()
        {
            // DXT1 は 4×4 の区画ごとに色空間の直線上の 4 色で表すので、色が 1 方向に変わる画像で確かめる
            var img = Gradient(16, 16, (x, y) => 255);
            for (int i = 0; i < img.Px.Length; i += 4) img.Px[i + 1] = img.Px[i];
            string p = Path.Combine(dir, "g.dds");
            DdsWriter.Write(p, img, DdsWriter.Kind.Dxt1, true);
            var info = ImageInfo.Read(p);
            Assert.Equal("DDS-DXT1", info.Format);
            Assert.Equal(16, info.Width);
            Assert.Equal(5, info.MipLevels); // 16, 8, 4, 2, 1
            var dec = DdsReader.Decode(p);
            DdsReader.Psnr(img, dec, out double color, out _);
            Assert.True(color > 30, $"PSNR {color:0.0} dB");
        }

        [Fact]
        public void Dds_Dxt1Alpha_KeepsTransparentPixels()
        {
            var img = Gradient(8, 8, (x, y) => (byte)(((x / 2 + y / 2) & 1) == 0 ? 255 : 0));
            img.AlphaKind(out bool any, out bool binary);
            Assert.True(any); Assert.True(binary);
            string p = Path.Combine(dir, "a.dds");
            DdsWriter.Write(p, img, DdsWriter.Kind.Dxt1Alpha, false);
            var dec = DdsReader.Decode(p);
            for (int i = 3; i < img.Px.Length; i += 4) Assert.Equal(img.Px[i], dec.Px[i]);
        }

        [Fact]
        public void Dds_Dxt5_KeepsSmoothAlpha()
        {
            var img = Gradient(16, 16, (x, y) => (byte)(x * 17));
            img.AlphaKind(out bool any, out bool binary);
            Assert.True(any); Assert.False(binary);
            string p = Path.Combine(dir, "s.dds");
            DdsWriter.Write(p, img, DdsWriter.Kind.Dxt5, true);
            DdsReader.Psnr(img, DdsReader.Decode(p), out _, out double alpha);
            Assert.True(alpha > 35, $"α PSNR {alpha:0.0} dB");
        }

        // ------------------------------------------------------------------
        // WAV
        // ------------------------------------------------------------------

        [Fact]
        public void Wav_DualMonoAndResample()
        {
            int n = 4800;
            var l = new float[n];
            for (int i = 0; i < n; i++) l[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * i / 48000.0));
            var w = new WavFile { Channels = 2, SampleRate = 48000, Bits = 16, Samples = new[] { l, (float[])l.Clone() } };
            string p = Path.Combine(dir, "t.wav");
            w.Write16(p, 1);

            var r = WavFile.ReadAll(p);
            Assert.Null(r.Error);
            Assert.Equal(2, r.Channels);
            Assert.True(r.IsDualMono());
            r.ToMono();
            r.Resample(44100, r.LooksLooped());
            Assert.Equal(4410, r.Samples[0].Length);
            r.Write16(p, 44100.0 / 48000);

            var h = WavFile.ReadHeader(p);
            Assert.Equal(44100, h.SampleRate);
            Assert.Equal(1, h.Channels);
            Assert.Equal(16, h.Bits);
            // 1kHz のまま(ゼロ交差の数がおよそ 2×1000×0.1 秒)
            var s = WavFile.ReadAll(p).Samples[0];
            int crossings = 0;
            for (int i = 1; i < s.Length; i++) if ((s[i - 1] < 0) != (s[i] < 0)) crossings++;
            Assert.InRange(crossings, 190, 210);
        }

        // ------------------------------------------------------------------
        // メモリーの見積もりのための数え方
        // ------------------------------------------------------------------

        [Fact]
        public void XFile_CountForMemory_CountsTexturedSlotsIncludingRefs()
        {
            // 名前で定義したマテリアル(画像あり)を { 名前 } で 2 回使い、ほかに画像ありと画像なしを 1 つずつ
            string x = Write("m.x",
                "xof 0302txt 0032\n" +
                "Material Wood { 1;1;1;1;; 0; 0;0;0;; 0;0;0;; TextureFilename { \"tex/wood.png\"; } }\n" +
                "Frame F { Mesh M { 3; 0;0;0;, 1;0;0;, 0;1;0;; 1; 3;0,1,2;;\n" +
                " MeshMaterialList { 4; 1; 0;;\n" +
                "  { Wood }\n" +
                "  { Wood }\n" +
                "  Material { 1;1;1;1;; 0; 0;0;0;; 0;0;0;; TextureFilename { \"a.dds\"; } }\n" +
                "  Material { 1;1;1;1;; 0; 0;0;0;; 0;0;0;; }\n" +
                " } } }\n");
            XFile.Load(x).CountForMemory(out long vertices, out var slots);
            Assert.Equal(3, vertices);
            Assert.Equal(new[] { "tex/wood.png", "tex/wood.png", "a.dds", null }, slots.ToArray());
        }

        [Fact]
        public void ListTrim_OpenRepeater_EndsAtLastStation()
        {
            // 終わりの無い Repeater は最後の駅(2000 m)まで。1,000 km 先に他列車を止める文があっても、そこまでは延ばさない
            string map = Write("rep.txt",
                "BveTs Map 2.02\nStation.Load('st.csv');\n" +
                "1000;\nStation['a'].Put(1, -5, 5);\nRepeater['r'].Begin0(0, 1, 10, 10, 'rep');\n" +
                "2000;\nStation['b'].Put(1, -5, 5);\n" +
                "1002000;\nTrain['t'].Stop(10000, 1, 10000, 10000);\n");
            var t = new ListTrim();
            t.CollectFromMap(map);
            Assert.Equal(100, t.RepeaterPlacements);
        }

        [Fact]
        public void ListTrim_NearStartKeys()
        {
            // 始まり(最初の駅)は 1000 m。そこから NearStartAhead までに置くものだけが「近く」
            double far = 1000 + MemoryModel.NearStartAhead + 500;
            string map = Write("near.txt",
                "BveTs Map 2.02\nStructure.Load('s.csv');\nStation.Load('st.csv');\n$n = 2;\n" +
                "0;\nStructure['before'].Put(0, 0, 0, 0, 0, 0, 0, 1, 25);\n" +
                "1000;\nStation['a'].Put(1, -5, 5);\nStructure['near'].Put(0, 0, 0, 0, 0, 0, 0, 1, 25);\n" +
                "Structure['p' + $n].Put(0, 0, 0, 0, 0, 0, 0, 1, 25);\n" +
                "Repeater['r'].Begin0(0, 1, 25, 25, 'rep');\n" +
                "1100;\nRepeater['r'].End();\n" +
                far.ToString(System.Globalization.CultureInfo.InvariantCulture) + ";\nStructure['far'].Put(0, 0, 0, 0, 0, 0, 0, 1, 25);\n" +
                "Repeater['r2'].Begin0(0, 1, 25, 25, 'farrep');\n");
            var t = new ListTrim();
            t.CollectFromMap(map);
            Assert.Equal(4, t.Puts);
            Assert.Equal(4, t.RepeaterPlacements); // 1000〜1100 m を 25 m おき(終わりの無い r2 は、マップの最後で終わるので 0)
            Assert.True(t.IsNearStart("near"));
            Assert.True(t.IsNearStart("rep"));
            Assert.True(t.IsNearStart("p1")); // 'p' + $n は p* として照らし合わせる
            Assert.False(t.IsNearStart("before")); // 始まりより 1000 m 手前
            Assert.False(t.IsNearStart("far"));
            Assert.False(t.IsNearStart("farrep"));
        }
    }
}
