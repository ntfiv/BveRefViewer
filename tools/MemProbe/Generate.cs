using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using BveRefViewer;

namespace MemProbe
{
    /// <summary>測る条件(1 つだけ変えた試しのデータ)。</summary>
    internal sealed class Cond
    {
        public string Name, Group, Desc;
        /// <summary>変えたものの数(テクスチャの枚数・.x の数・置いた回数・文の数・WAV の数など)。</summary>
        public int Count;
        /// <summary>1 個あたりの大きさ(テクスチャの画素数・.x の頂点数・WAV のデータのバイト数。置く数・文の数は 1)。</summary>
        public long Unit;

        public string ToLine() => string.Join("\t", Name, Group, Count.ToString(CultureInfo.InvariantCulture), Unit.ToString(CultureInfo.InvariantCulture), Desc);

        public static Cond Parse(string line)
        {
            var c = line.Split('\t');
            return new Cond { Name = c[0], Group = c[1], Count = int.Parse(c[2], CultureInfo.InvariantCulture), Unit = long.Parse(c[3], CultureInfo.InvariantCulture), Desc = c[4] };
        }
    }

    /// <summary>
    /// 試しのデータを作る。どの条件も「基準」(線路 5 km・駅 2 つ・小さな板 1 枚)に 1 つの種類だけを足したもの。
    /// 名前はすべて英数字(BveEX の無い BVE6 は日本語の名前のシナリオを引数で開けないため)。
    /// </summary>
    internal sealed class Generator
    {
        private const double Start = 100, End = 5100;
        private readonly string root;
        private readonly Random rnd = new Random(1234);

        public Generator(string root) { this.root = root; }

        /// <summary>
        /// 2 回目: 実際の路線で見積もりが足りなかった分を探す。.x の数による固定分・テクスチャの共有・1 つの .x の複数のテクスチャ。
        /// </summary>
        public List<Cond> Round2(string vehicleSrc)
        {
            Directory.CreateDirectory(root);
            WriteVehicle(vehicleSrc);
            var list = new List<Cond> { Build("base", "base", 0, 0, "基準", r => { }) };
            // 小さな板の .x を n 個(own: 1 個ずつ別のテクスチャ、それ以外は全部で 1 枚を共有)
            void Many(string name, int n, int texSize, bool own, bool place, string desc)
                => list.Add(Build(name, "many", n, 1, desc, r =>
                {
                    if (!own) MakeImage(Path.Combine(r.Dir, "shared.png"), texSize, texSize, "png24");
                    for (int i = 0; i < n; i++)
                    {
                        string key = "q" + i.ToString("0000");
                        string img = own ? key + ".png" : "shared.png";
                        if (own) MakeImage(Path.Combine(r.Dir, img), texSize, texSize, "png24");
                        File.WriteAllText(Path.Combine(r.Dir, key + ".x"), Quad(img), Encoding.ASCII);
                        r.Structures.Add(key + ", " + key + ".x");
                        if (place) r.At(Start + 10 + (i / 2) * 4, $"Structure['{key}'].Put(0, {(i % 2 == 0 ? 4 : -4)}, 0, 0, 0, 0, 0, 0, 0);");
                    }
                }));
            Many("x1000_own64", 1000, 64, true, true, "小さな板の .x を 1,000 個(1 個ずつ別の 64x64 PNG)置く");
            Many("x1000_own64_listed", 1000, 64, true, false, "同じものをリストに書くだけ");
            Many("x1000_shared64", 1000, 64, false, true, "小さな板の .x を 1,000 個(64x64 PNG 1 枚を共有)置く");
            Many("x1000_shared64_listed", 1000, 64, false, false, "同じものをリストに書くだけ");
            Many("x300_own256", 300, 256, true, true, "小さな板の .x を 300 個(1 個ずつ別の 256x256 PNG)置く");
            // 1 つの .x に 32 枚のテクスチャ(マテリアル 32 個)
            list.Add(Build("mat32_own512", "tex", 32, 512L * 512, "1 つの .x にマテリアル 32 個、それぞれ別の 512x512 PNG", r =>
            {
                var sb = new StringBuilder("xof 0302txt 0032\r\nMesh {\r\n");
                int n = 32;
                sb.Append(' ').Append(n * 4).Append(";\r\n");
                for (int i = 0; i < n; i++)
                    for (int v = 0; v < 4; v++)
                        sb.Append(' ').Append(F(i * 2.5 + (v == 1 || v == 2 ? 2 : 0))).Append(';').Append(F(v >= 2 ? 2 : 0)).Append(";0.0").Append(i == n - 1 && v == 3 ? ";;\r\n" : ";,\r\n");
                sb.Append(' ').Append(n * 2).Append(";\r\n");
                for (int i = 0; i < n; i++)
                {
                    int b = i * 4;
                    sb.Append(" 3;").Append(b).Append(',').Append(b + 2).Append(',').Append(b + 1).Append(";,\r\n");
                    sb.Append(" 3;").Append(b).Append(',').Append(b + 3).Append(',').Append(b + 2).Append(i == n - 1 ? ";;\r\n" : ";,\r\n");
                }
                sb.Append(" MeshMaterialList {\r\n  ").Append(n).Append(";\r\n  ").Append(n * 2).Append(";\r\n");
                for (int k = 0; k < n * 2; k++) sb.Append("  ").Append(k / 2).Append(k == n * 2 - 1 ? ";;\r\n" : ",\r\n");
                for (int i = 0; i < n; i++)
                {
                    string img = "t" + i.ToString("00") + ".png";
                    MakeImage(Path.Combine(r.Dir, img), 512, 512, "png24");
                    sb.Append("  Material {\r\n   1.000000;1.000000;1.000000;1.000000;;\r\n   0.000000;\r\n   0.000000;0.000000;0.000000;;\r\n   0.000000;0.000000;0.000000;;\r\n")
                      .Append("   TextureFilename {\r\n    \"").Append(img).Append("\";\r\n   }\r\n  }\r\n");
                }
                sb.Append(" }\r\n MeshTextureCoords {\r\n  ").Append(n * 4).Append(";\r\n");
                for (int i = 0; i < n; i++) sb.Append("  0.0;1.0;,\r\n  1.0;1.0;,\r\n  1.0;0.0;,\r\n  0.0;0.0;").Append(i == n - 1 ? ";\r\n" : ",\r\n");
                sb.Append(" }\r\n}\r\n");
                File.WriteAllText(Path.Combine(r.Dir, "multi.x"), sb.ToString(), Encoding.ASCII);
                r.Structures.Add("multi, multi.x");
                r.At(Start + 10, "Structure['multi'].Put(0, 4, 0, 0, 0, 0, 0, 0, 0);");
            }));
            // 32 個の .x が 512x512 PNG 1 枚を共有
            list.Add(Build("x32_shared512", "tex", 1, 512L * 512, "32 個の .x が 512x512 PNG 1 枚を共有", r =>
            {
                MakeImage(Path.Combine(r.Dir, "shared.png"), 512, 512, "png24");
                for (int i = 0; i < 32; i++)
                {
                    string key = "t" + i.ToString("00");
                    File.WriteAllText(Path.Combine(r.Dir, key + ".x"), Quad("shared.png"), Encoding.ASCII);
                    r.Structures.Add(key + ", " + key + ".x");
                    r.At(Start + 10 + i * 10, $"Structure['{key}'].Put(0, 4, 0, 0, 0, 0, 0, 0, 0);");
                }
            }));
            File.WriteAllLines(Path.Combine(root, "conditions.txt"), list.Select(c => c.ToLine()), new UTF8Encoding(false));
            return list;
        }

        /// <summary>
        /// 3 回目: 小さな DDS に 1 枚ごとの固定分があるか、実際の路線のストラクチャーリストを「書くだけ」「全部 1 回ずつ置く」とどれだけ使うか。
        /// vehicleTxt はすでにフルパスに書き換えた車両ファイル(前の回のものを写す)。realLists は 名前=リストのフルパス。
        /// </summary>
        public List<Cond> Round3(string vehicleTxt, IEnumerable<KeyValuePair<string, string>> realLists)
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(Path.Combine(root, "vehicle"));
            File.Copy(vehicleTxt, Path.Combine(root, "vehicle", "vehicle.txt"), true);
            var list = new List<Cond> { Build("base", "base", 0, 0, "基準", r => { }) };
            // 小さな板の .x を n 個、1 個ずつ別のテクスチャ
            void Own(string name, int n, int size, string fmt, string desc, bool place = true)
                => list.Add(Build(name, place ? "many" : "manylist", n, (long)size * size, desc, r =>
                {
                    for (int i = 0; i < n; i++)
                    {
                        string key = "q" + i.ToString("0000");
                        string img = key + (fmt.StartsWith("dds") ? ".dds" : ".png");
                        MakeImage(Path.Combine(r.Dir, img), size, size, fmt);
                        File.WriteAllText(Path.Combine(r.Dir, key + ".x"), Quad(img), Encoding.ASCII);
                        r.Structures.Add(key + ", " + key + ".x");
                        if (place) r.At(Start + 10 + (i / 2) * 4, $"Structure['{key}'].Put(0, {(i % 2 == 0 ? 4 : -4)}, 0, 0, 0, 0, 0, 0, 0);");
                    }
                }));
            Own("x1000_own16_dxt1", 1000, 16, "dds1m", "小さな板の .x を 1,000 個(1 個ずつ別の 16x16 DDS DXT1)置く");
            Own("x1000_own64_dxt1", 1000, 64, "dds1m", "小さな板の .x を 1,000 個(1 個ずつ別の 64x64 DDS DXT1)置く");
            Own("x1000_own128_dxt1", 1000, 128, "dds1m", "小さな板の .x を 1,000 個(1 個ずつ別の 128x128 DDS DXT1)置く");
            Own("x1000_own128_dxt5", 1000, 128, "dds5m", "小さな板の .x を 1,000 個(1 個ずつ別の 128x128 DDS DXT5)置く");
            Own("x1000_own128_png", 1000, 128, "png24", "小さな板の .x を 1,000 個(1 個ずつ別の 128x128 PNG)置く");
            Own("x300_own256_dxt1", 300, 256, "dds1m", "小さな板の .x を 300 個(1 個ずつ別の 256x256 DDS DXT1)置く");
            // 同じものをリストに書くだけ(置かない)。実際の路線のリストでは、書くだけでも置いたときに近い量を使っていたため
            Own("x1000_own128_dxt1_list", 1000, 128, "dds1m", "小さな板の .x 1,000 個(1 個ずつ別の 128x128 DDS DXT1)をリストに書くだけ", false);
            Own("x1000_own128_png_list", 1000, 128, "png24", "小さな板の .x 1,000 個(1 個ずつ別の 128x128 PNG)をリストに書くだけ", false);
            Own("x300_own256_dxt1_list", 300, 256, "dds1m", "小さな板の .x 300 個(1 個ずつ別の 256x256 DDS DXT1)をリストに書くだけ", false);

            // 実際の路線のストラクチャーリスト
            foreach (var kv in realLists)
            {
                var keys = ReadListKeys(kv.Value);
                foreach (bool place in new[] { false, true })
                    list.Add(Build(kv.Key + (place ? "_place" : "_list"), "real", keys.Count, 1,
                        (place ? "全部のキーを 1 回ずつ置く: " : "リストを読むだけ(置かない): ") + Path.GetFileName(kv.Value), r =>
                        {
                            r.ExtraStructureLists.Add(kv.Value);
                            if (place) Spread(keys.Count, (d, j) => r.At(d, $"Structure['{keys[j]}'].Put(0, {(-6 + (j % 4) * 4).ToString(CultureInfo.InvariantCulture)}, 0, 0, 0, 0, 0, 0, 0);"));
                        }));
            }
            File.WriteAllLines(Path.Combine(root, "conditions.txt"), list.Select(c => c.ToLine()), new UTF8Encoding(false));
            return list;
        }

        /// <summary>
        /// 5 回目: 置いたときに増える分は、始まりの位置の近くに置いたものだけか。
        /// 1 個ずつ別の 128² PNG を貼った板 1,000 個を、近く(100 m の中)・5 km に広げて・遠く(4.6〜5.1 km)に置いて比べる。
        /// </summary>
        public List<Cond> Round5(string vehicleTxt)
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(Path.Combine(root, "vehicle"));
            File.Copy(vehicleTxt, Path.Combine(root, "vehicle", "vehicle.txt"), true);
            var list = new List<Cond> { Build("base", "base", 0, 0, "基準", r => { }) };
            void Boards(string name, Func<int, double> where, string desc)
                => list.Add(Build(name, "dist", 1000, 128 * 128, desc, r =>
                {
                    for (int i = 0; i < 1000; i++)
                    {
                        string key = "q" + i.ToString("0000");
                        MakeImage(Path.Combine(r.Dir, key + ".png"), 128, 128, "png24");
                        File.WriteAllText(Path.Combine(r.Dir, key + ".x"), Quad(key + ".png"), Encoding.ASCII);
                        r.Structures.Add(key + ", " + key + ".x");
                        double at = where(i);
                        if (at >= 0) r.At(Math.Round(at, 2), $"Structure['{key}'].Put(0, {(-6 + (i % 4) * 4).ToString(CultureInfo.InvariantCulture)}, 0, 0, 0, 0, 0, 0, 0);");
                    }
                }));
            Boards("near", i => Start + 10 + (i / 4) * 0.4, "128² PNG の板 1,000 個を始まりから 100 m の中に置く");
            Boards("spread", i => Start + (i / 4) * 20.0, "128² PNG の板 1,000 個を 5 km に広げて置く");
            Boards("far", i => End - 500 + (i / 4) * 2.0, "128² PNG の板 1,000 個を 4.6〜5.1 km に置く");
            Boards("list", i => -1, "128² PNG の板 1,000 個をリストに書くだけ");
            File.WriteAllLines(Path.Combine(root, "conditions.txt"), list.Select(c => c.ToLine()), new UTF8Encoding(false));
            return list;
        }

        /// <summary>
        /// 7 回目: Put の文は 20,000 個で +17 MB、100,000 個で +1.3 GB だった。どこから急に増えるのかを、数を変えて調べる(置き方は 6 回目と同じ)。
        /// </summary>
        public List<Cond> Round7(string vehicleTxt)
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(Path.Combine(root, "vehicle"));
            File.Copy(vehicleTxt, Path.Combine(root, "vehicle", "vehicle.txt"), true);
            var list = new List<Cond> { Build("base", "base", 0, 0, "基準", r => { }) };
            void Board(RouteData r)
            {
                r.Structures.Add("q, q.x");
                MakeImage(Path.Combine(r.Dir, "q.png"), 64, 64, "png24");
                File.WriteAllText(Path.Combine(r.Dir, "q.x"), Quad("q.png"), Encoding.ASCII);
            }
            void Puts(RouteData r, int k)
            {
                // 5 km に、0.1 m おきに 2 個ずつ(6 回目の put_100k と同じ並べ方。k が少なければ前から詰める)
                for (int j = 0; j < k; j++)
                    r.At(Math.Round(Start + (j / 2) * 0.1, 2), $"Structure['q'].Put(0, {(-6 + (j % 4) * 4).ToString(CultureInfo.InvariantCulture)}, {(j % 2 * 0.1).ToString("0.0", CultureInfo.InvariantCulture)}, 0, 0, 0, 0, 0, 0);");
            }
            list.Add(Build("q_once", "putn", 1, 1, "板を 1 回だけ置く", r => { Board(r); r.At(Start + 10, "Structure['q'].Put(0, 4, 0, 0, 0, 0, 0, 0, 0);"); }));
            foreach (int k in new[] { 30000, 40000, 60000, 80000 })
                list.Add(Build("put_" + k / 1000 + "k", "putn", k, 1, $"Put の文で {k:#,0} 回置く(0.1 m おきに 2 個ずつ)", r => { Board(r); Puts(r, k); }));
            File.WriteAllLines(Path.Combine(root, "conditions.txt"), list.Select(c => c.ToLine()), new UTF8Encoding(false));
            return list;
        }

        /// <summary>
        /// 6 回目: 同じ板を Put の文で置くのと Repeater で置くのとで、置く 1 つあたりの量を比べる。
        /// 板(64² PNG)は 1 種類だけなので、.x とテクスチャの分はどの条件も同じ(q_once との差が、置く分)。
        /// 遠く(3〜5 km)だけに置く条件で、置く分も始まりの近くだけに表れるのかを見る。
        /// </summary>
        public List<Cond> Round6(string vehicleTxt)
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(Path.Combine(root, "vehicle"));
            File.Copy(vehicleTxt, Path.Combine(root, "vehicle", "vehicle.txt"), true);
            var list = new List<Cond> { Build("base", "base", 0, 0, "基準", r => { }) };
            void Board(RouteData r)
            {
                r.Structures.Add("q, q.x");
                MakeImage(Path.Combine(r.Dir, "q.png"), 64, 64, "png24");
                File.WriteAllText(Path.Combine(r.Dir, "q.x"), Quad("q.png"), Encoding.ASCII);
            }
            string X(int j) => (-6 + (j % 4) * 4).ToString(CultureInfo.InvariantCulture);
            // 横の位置を変えた Repeater を n 本、from〜to に interval おき
            void Repeaters(RouteData r, int n, double from, double to, double interval)
            {
                for (int i = 0; i < n; i++)
                {
                    string x = (-6 + (i % 13)).ToString(CultureInfo.InvariantCulture);
                    string y = (i / 13 * 0.5).ToString(CultureInfo.InvariantCulture);
                    r.At(from, $"Repeater['r{i}'].Begin(0, {x}, {y}, 0, 0, 0, 0, 0, {interval.ToString(CultureInfo.InvariantCulture)}, {interval.ToString(CultureInfo.InvariantCulture)}, 'q');");
                    r.At(to, $"Repeater['r{i}'].End();");
                }
            }
            // Put の文を k 個、from〜to に均等に(同じ距離程にいくつも置く)
            void Puts(RouteData r, int k, double from, double to)
            {
                int dists = (int)Math.Min(k, (to - from) * 10);
                int per = (int)Math.Ceiling((double)k / dists);
                int j = 0;
                for (int i = 0; i < dists && j < k; i++)
                    for (int m = 0; m < per && j < k; m++, j++)
                        r.At(Math.Round(from + i * (to - from) / dists, 2), $"Structure['q'].Put(0, {X(j)}, {(m * 0.1).ToString("0.0", CultureInfo.InvariantCulture)}, 0, 0, 0, 0, 0, 0);");
            }
            list.Add(Build("q_once", "putrep", 1, 1, "板を 1 回だけ置く(ほかの条件との差が、置く分)", r => { Board(r); r.At(Start + 10, "Structure['q'].Put(0, 4, 0, 0, 0, 0, 0, 0, 0);"); }));
            list.Add(Build("put_20k", "putrep", 20000, 1, "Put の文で 20,000 回置く(5 km に広げて)", r => { Board(r); Puts(r, 20000, Start, End); }));
            list.Add(Build("rep_20k", "putrep", 20000, 1, "Repeater 4 本で 20,000 回置く(1 m おき、5 km)", r => { Board(r); Repeaters(r, 4, Start, End, 1); }));
            list.Add(Build("put_100k", "putrep", 100000, 1, "Put の文で 100,000 回置く(5 km に広げて)", r => { Board(r); Puts(r, 100000, Start, End); }));
            list.Add(Build("rep_100k", "putrep", 100000, 1, "Repeater 20 本で 100,000 回置く(1 m おき、5 km)", r => { Board(r); Repeaters(r, 20, Start, End, 1); }));
            list.Add(Build("put_far_100k", "putrep", 100000, 1, "Put の文で 100,000 回置く(3〜5 km だけ)", r => { Board(r); Puts(r, 100000, End - 2000, End); }));
            list.Add(Build("rep_far_100k", "putrep", 100000, 1, "Repeater 20 本で 100,000 回置く(0.4 m おき、3〜5 km だけ)", r => { Board(r); Repeaters(r, 20, End - 2000, End, 0.4); }));
            list.Add(Build("rep_1m", "putrep", 1000000, 1, "Repeater 200 本で 1,000,000 回置く(1 m おき、5 km)", r => { Board(r); Repeaters(r, 200, Start, End, 1); }));
            File.WriteAllLines(Path.Combine(root, "conditions.txt"), list.Select(c => c.ToLine()), new UTF8Encoding(false));
            return list;
        }

        /// <summary>
        /// 4 回目: 実際の路線のリストは、書くだけでも試しのデータより .x 1 個あたり約 200 KB 多く使っていた。
        /// メッシュの数・マテリアルの数・(.x, 画像) の組の数のどれで増えるのかを、1 つずつ変えて調べる(画像は 16² DXT1 で、画素の分はほぼ 0)。
        /// </summary>
        public List<Cond> Round4(string vehicleTxt)
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(Path.Combine(root, "vehicle"));
            File.Copy(vehicleTxt, Path.Combine(root, "vehicle", "vehicle.txt"), true);
            var list = new List<Cond> { Build("base", "base", 0, 0, "基準", r => { }) };
            // meshes 個のメッシュ × mats 個のマテリアル。tex: 0 = 画像なし、1 = 全部同じ画像、2 = マテリアルごとに別の画像
            void Multi(string name, int meshes, int mats, int tex, string desc)
            {
                foreach (bool place in new[] { false, true })
                    list.Add(Build(name + (place ? "_place" : "_list"), place ? "shape" : "shapelist", 1000, 1, desc + (place ? "(置く)" : "(リストに書くだけ)"), r =>
                    {
                        for (int i = 0; i < 1000; i++)
                        {
                            string key = "q" + i.ToString("0000");
                            var imgs = new List<string>();
                            int nImg = tex == 0 ? 0 : tex == 1 ? 1 : mats;
                            for (int t = 0; t < nImg; t++)
                            {
                                string img = key + "_" + t + ".dds";
                                MakeImage(Path.Combine(r.Dir, img), 16, 16, "dds1m");
                                imgs.Add(img);
                            }
                            File.WriteAllText(Path.Combine(r.Dir, key + ".x"), MultiMesh(meshes, mats, m => nImg == 0 ? null : imgs[Math.Min(m, nImg - 1)]), Encoding.ASCII);
                            r.Structures.Add(key + ", " + key + ".x");
                            if (place) r.At(Start + 10 + (i / 2) * 4, $"Structure['{key}'].Put(0, {(i % 2 == 0 ? 4 : -4)}, 0, 0, 0, 0, 0, 0, 0);");
                        }
                    }));
            }
            Multi("m1t1", 1, 1, 2, "メッシュ 1・マテリアル 1・画像 1(.x 1,000 個)");
            Multi("m4t1", 4, 1, 1, "メッシュ 4(それぞれマテリアル 1)・同じ画像 1");
            Multi("mat4same", 1, 4, 1, "メッシュ 1・マテリアル 4・4 つとも同じ画像");
            Multi("mat4own", 1, 4, 2, "メッシュ 1・マテリアル 4・それぞれ別の画像(組 4)");
            Multi("mat4none", 1, 4, 0, "メッシュ 1・マテリアル 4・画像なし");
            File.WriteAllLines(Path.Combine(root, "conditions.txt"), list.Select(c => c.ToLine()), new UTF8Encoding(false));
            return list;
        }

        /// <summary>メッシュ meshes 個。1 つのメッシュは板 mats 枚で、板ごとに別のマテリアル(画像は texOf(マテリアルの番号)、null なら画像なし)。</summary>
        private static string MultiMesh(int meshes, int mats, Func<int, string> texOf)
        {
            const string NL = "\r\n";
            var sb = new StringBuilder("xof 0302txt 0032" + NL);
            for (int me = 0; me < meshes; me++)
            {
                sb.Append("Mesh {" + NL + " ").Append(4 * mats).Append(";" + NL);
                for (int q = 0; q < mats; q++)
                {
                    double x0 = me * 2.5 + q * 0.5 - 1, x1 = x0 + 0.4;
                    sb.Append(' ').Append(F(x0)).Append(";0.0;0.0;," + NL + " ").Append(F(x1)).Append(";0.0;0.0;," + NL + " ")
                      .Append(F(x1)).Append(";2.0;0.0;," + NL + " ").Append(F(x0)).Append(q == mats - 1 ? ";2.0;0.0;;" + NL : ";2.0;0.0;," + NL);
                }
                sb.Append(' ').Append(2 * mats).Append(";" + NL);
                for (int q = 0; q < mats; q++)
                {
                    int b = q * 4;
                    sb.Append(" 3;").Append(b).Append(',').Append(b + 2).Append(',').Append(b + 1).Append(";," + NL);
                    sb.Append(" 3;").Append(b).Append(',').Append(b + 3).Append(',').Append(b + 2).Append(q == mats - 1 ? ";;" + NL : ";," + NL);
                }
                sb.Append(" MeshMaterialList {" + NL + "  ").Append(mats).Append(";" + NL + "  ").Append(2 * mats).Append(";" + NL);
                for (int f = 0; f < 2 * mats; f++) sb.Append("  ").Append(f / 2).Append(f == 2 * mats - 1 ? ";;" + NL : "," + NL);
                for (int q = 0; q < mats; q++)
                {
                    sb.Append("  Material {" + NL + "   1.000000;1.000000;1.000000;1.000000;;" + NL + "   0.000000;" + NL
                        + "   0.000000;0.000000;0.000000;;" + NL + "   0.000000;0.000000;0.000000;;" + NL);
                    string t = texOf(q);
                    if (t != null) sb.Append("   TextureFilename {" + NL + "    \"").Append(t).Append("\";" + NL + "   }" + NL);
                    sb.Append("  }" + NL);
                }
                sb.Append(" }" + NL + " MeshTextureCoords {" + NL + "  ").Append(4 * mats).Append(";" + NL);
                for (int q = 0; q < mats; q++)
                    sb.Append("  0.0;1.0;," + NL + "  1.0;1.0;," + NL + "  1.0;0.0;," + NL + "  0.0;0.0;").Append(q == mats - 1 ? ";" + NL : "," + NL);
                sb.Append(" }" + NL + "}" + NL);
            }
            return sb.ToString();
        }

        /// <summary>ストラクチャーリストのキー(ファイルのある行だけ。'の入るものは除く。# から後ろはコメント。; で始まる行は BVE が読む)。</summary>
        private static List<string> ReadListKeys(string path)
        {
            var bytes = File.ReadAllBytes(path);
            string head = Encoding.ASCII.GetString(bytes, 0, Math.Min(200, bytes.Length));
            var enc = head.IndexOf("shift_jis", StringComparison.OrdinalIgnoreCase) >= 0 ? Encoding.GetEncoding(932) : (Encoding)new UTF8Encoding(false);
            var keys = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in enc.GetString(bytes).TrimStart('﻿').Split('\n').Skip(1))
            {
                int cut = line.IndexOf('#');
                var c = (cut >= 0 ? line.Substring(0, cut) : line).Split(',');
                if (c.Length < 2) continue;
                string key = c[0].Trim(), file = c[1].Trim();
                if (key.Length == 0 || file.Length == 0 || key.Contains("'") || !seen.Add(key)) continue;
                keys.Add(key);
            }
            return keys;
        }

        public List<Cond> All(string vehicleSrc)
        {
            Directory.CreateDirectory(root);
            WriteVehicle(vehicleSrc);
            var list = new List<Cond>();
            list.Add(Build("base", "base", 0, 0, "基準", r => { }));

            // テクスチャ(1 枚ずつ別の .x の板に貼り、1 回ずつ置く)
            void Tex(string name, int n, int w, int h, string fmt, bool place, string desc)
                => list.Add(Build(name, place ? "tex" : "tex_unplaced", n, (long)w * h, desc, r =>
                {
                    for (int i = 0; i < n; i++)
                    {
                        string key = "t" + i.ToString("00");
                        string img = key + "." + (fmt.StartsWith("dds") ? "dds" : fmt.StartsWith("bmp") ? "bmp" : "png");
                        MakeImage(Path.Combine(r.Dir, img), w, h, fmt);
                        File.WriteAllText(Path.Combine(r.Dir, key + ".x"), Quad(img), Encoding.ASCII);
                        r.Structures.Add(key + ", " + key + ".x");
                        if (place) r.At(Start + 10 + i * 10, $"Structure['{key}'].Put(0, 4, 0, 0, 0, 0, 0, 0, 0);");
                    }
                }));
            Tex("tex_png512_rgb", 32, 512, 512, "png24", true, "PNG 512x512 RGB を 32 枚");
            Tex("tex_png512_rgba", 32, 512, 512, "png32", true, "PNG 512x512 RGBA(透明あり)を 32 枚");
            Tex("tex_png1024_rgb", 32, 1024, 1024, "png24", true, "PNG 1024x1024 RGB を 32 枚");
            Tex("tex_png1000_rgb", 32, 1000, 1000, "png24", true, "PNG 1000x1000 RGB(2 のべき乗でない)を 32 枚");
            Tex("tex_png2048_rgb", 8, 2048, 2048, "png24", true, "PNG 2048x2048 RGB を 8 枚");
            Tex("tex_bmp512", 32, 512, 512, "bmp24", true, "BMP 512x512 24 ビットを 32 枚");
            Tex("tex_dxt1_512_mip", 32, 512, 512, "dds1m", true, "DDS DXT1 512x512 ミップマップありを 32 枚");
            Tex("tex_dxt1_512_nomip", 32, 512, 512, "dds1", true, "DDS DXT1 512x512 ミップマップなしを 32 枚");
            Tex("tex_dxt5_512_mip", 32, 512, 512, "dds5m", true, "DDS DXT5 512x512 ミップマップありを 32 枚");
            Tex("tex_dxt1_1024_mip", 32, 1024, 1024, "dds1m", true, "DDS DXT1 1024x1024 ミップマップありを 32 枚");
            Tex("tex_png512_rgb_unplaced", 32, 512, 512, "png24", false, "PNG 512x512 RGB を 32 枚、リストに書くだけで置かない");

            // .x(頂点の格子。16 個を 1 回ずつ置く)
            void Mesh(string name, int n, int side, int materials, bool normals, bool place, string desc)
                => list.Add(Build(name, place ? "mesh" : "mesh_unplaced", n, (long)side * side, desc, r =>
                {
                    for (int i = 0; i < n; i++)
                    {
                        string key = "m" + i.ToString("00");
                        File.WriteAllText(Path.Combine(r.Dir, key + ".x"), Grid(side, materials, normals, i), Encoding.ASCII);
                        r.Structures.Add(key + ", " + key + ".x");
                        if (place) r.At(Start + 10 + i * 20, $"Structure['{key}'].Put(0, 6, 0, 0, 0, 0, 0, 0, 0);");
                    }
                }));
            Mesh("mesh_10k", 16, 100, 1, false, true, ".x 16 個(頂点 10,000・面 19,602・マテリアル 1)");
            Mesh("mesh_20k", 16, 141, 1, false, true, ".x 16 個(頂点 19,881・面 39,200・マテリアル 1)");
            Mesh("mesh_10k_mat50", 16, 100, 50, false, true, ".x 16 個(頂点 10,000・マテリアル 50)");
            Mesh("mesh_10k_normals", 16, 100, 1, true, true, ".x 16 個(頂点 10,000・法線あり)");
            Mesh("mesh_10k_unplaced", 16, 100, 1, false, false, ".x 16 個(頂点 10,000)をリストに書くだけで置かない");

            // 同じ小さな板を何回も置く・文の数・Repeater
            foreach (int k in new[] { 1000, 5000, 20000 })
                list.Add(Build("put_" + k, "put", k, 1, $"同じ板を {k:#,0} 回置く", r =>
                {
                    r.Structures.Add("q, q.x");
                    MakeImage(Path.Combine(r.Dir, "q.png"), 64, 64, "png24");
                    File.WriteAllText(Path.Combine(r.Dir, "q.x"), Quad("q.png"), Encoding.ASCII);
                    Spread(k, (d, j) => r.At(d, $"Structure['q'].Put(0, {(-6 + (j % 4) * 4).ToString(CultureInfo.InvariantCulture)}, 0, 0, 0, 0, 0, 0, 0);"));
                }));
            foreach (int k in new[] { 20000, 100000 })
                list.Add(Build("stmt_" + k, "stmt", k, 1, $"何もしない文(勾配・曲線の Interpolate)を {k:#,0} 個", r =>
                    Spread(k, (d, j) => r.At(d, j % 2 == 0 ? "Gradient.Interpolate(0);" : "Curve.Interpolate(0);"))));
            list.Add(Build("rep_5000", "rep", 5000, 1, "Repeater で同じ板を 1 m ごとに 5,000 回", r =>
            {
                r.Structures.Add("q, q.x");
                MakeImage(Path.Combine(r.Dir, "q.png"), 64, 64, "png24");
                File.WriteAllText(Path.Combine(r.Dir, "q.x"), Quad("q.png"), Encoding.ASCII);
                r.At(Start, "Repeater['r'].Begin0(0, 0, 1, 1, 'q');");
                r.At(End, "Repeater['r'].End();");
            }));

            // 音(5 秒の WAV を 20 個、サウンドリストに書く)
            void Snd(string name, int rate, int ch, int bits, bool play, string desc)
            {
                long bytes = 5L * rate * ch * (bits / 8);
                list.Add(Build(name, play ? "snd_played" : "snd", 20, bytes, desc, r =>
                {
                    for (int i = 0; i < 20; i++)
                    {
                        string key = "s" + i.ToString("00");
                        MakeWav(Path.Combine(r.Dir, key + ".wav"), rate, ch, bits, 5);
                        r.Sounds.Add(key + ", " + key + ".wav");
                        if (play) r.At(Start + 50 + i * 100, $"Sound['{key}'].Play();");
                    }
                }));
            }
            Snd("snd_s16_44", 44100, 2, 16, false, "WAV 44.1kHz 16 ビット ステレオ 5 秒を 20 個(サウンドリストに書くだけ)");
            Snd("snd_m16_44", 44100, 1, 16, false, "WAV 44.1kHz 16 ビット モノラル 5 秒を 20 個");
            Snd("snd_s16_22", 22050, 2, 16, false, "WAV 22.05kHz 16 ビット ステレオ 5 秒を 20 個");
            Snd("snd_s24_44", 44100, 2, 24, false, "WAV 44.1kHz 24 ビット ステレオ 5 秒を 20 個");
            foreach (int k in new[] { 10, 1000 })
                list.Add(Build("snd3d_" + k, "snd3d", k, 1, $"3D サウンド(2 秒の WAV 1 つ)を {k:#,0} か所に置く", r =>
                {
                    MakeWav(Path.Combine(r.Dir, "s3d.wav"), 44100, 1, 16, 2);
                    r.Sounds3D.Add("s3d, s3d.wav");
                    Spread(k, (d, j) => r.At(d, $"Sound3D['s3d'].Put({(j % 2 == 0 ? 5 : -5)}, 0);"));
                }));

            File.WriteAllLines(Path.Combine(root, "conditions.txt"), list.Select(c => c.ToLine()), new UTF8Encoding(false));
            return list;
        }

        /// <summary>区間(Start〜End)に k 個を均等に並べる(1 m に 4 個まで)。</summary>
        private static void Spread(int k, Action<double, int> put)
        {
            int perDist = Math.Max(1, (int)Math.Ceiling(k / (End - Start)));
            int dists = (int)Math.Ceiling((double)k / perDist);
            double step = (End - Start) / dists;
            int j = 0;
            for (int i = 0; i < dists && j < k; i++)
                for (int m = 0; m < perDist && j < k; m++, j++)
                    put(Math.Round(Start + i * step, 2), j);
        }

        private sealed class RouteData
        {
            public string Dir;
            public readonly List<string> Structures = new List<string>(), Sounds = new List<string>(), Sounds3D = new List<string>();
            /// <summary>ほかに読み込むストラクチャーリスト(フルパス。実際の路線のもの)。</summary>
            public readonly List<string> ExtraStructureLists = new List<string>();
            public readonly SortedDictionary<double, List<string>> Map = new SortedDictionary<double, List<string>>();
            public void At(double d, string s) { if (!Map.TryGetValue(d, out var l)) Map[d] = l = new List<string>(); l.Add(s); }
        }

        private Cond Build(string name, string group, int count, long unit, string desc, Action<RouteData> fill)
        {
            string dir = Path.Combine(root, name);
            Directory.CreateDirectory(dir);
            var r = new RouteData { Dir = dir };
            // 基準: 小さな板 1 枚と駅 2 つ
            MakeImage(Path.Combine(dir, "base.png"), 64, 64, "png24");
            File.WriteAllText(Path.Combine(dir, "base.x"), Quad("base.png"), Encoding.ASCII);
            r.Structures.Add("base, base.x");
            r.At(Start, "Station['s1'].Put(-1, -5, 5);");
            r.At(Start, "Structure['base'].Put(0, -4, 0, 0, 0, 0, 0, 0, 0);");
            r.At(End, "Station['s2'].Put(-1, -5, 5);");
            fill(r);

            var map = new StringBuilder();
            bool utf8 = r.ExtraStructureLists.Count > 0;
            map.Append(utf8 ? "BveTs Map 2.02:utf-8\r\n" : "BveTs Map 2.02\r\n");
            // 実際の路線のリストを読むときは、そのリストだけにする(Structure.Load を 2 回書くと「同じキーのエントリが既に存在します」になった)
            if (utf8)
            {
                foreach (var l in r.Map.Values) l.RemoveAll(s => s.StartsWith("Structure['base']"));
            }
            else map.Append("Structure.Load('structures.txt');\r\n");
            foreach (var l in r.ExtraStructureLists) map.Append("Structure.Load('").Append(l).Append("');\r\n");
            map.Append("Station.Load('stations.txt');\r\n");
            if (r.Sounds.Count > 0) map.Append("Sound.Load('sounds.txt');\r\n");
            if (r.Sounds3D.Count > 0) map.Append("Sound3D.Load('sounds3d.txt');\r\n");
            foreach (var kv in r.Map)
            {
                map.Append(kv.Key.ToString("0.##", CultureInfo.InvariantCulture)).Append(";\r\n");
                foreach (var s in kv.Value) map.Append('\t').Append(s).Append("\r\n");
            }
            File.WriteAllText(Path.Combine(dir, "map.txt"), map.ToString(), utf8 ? new UTF8Encoding(false) : Encoding.ASCII);
            File.WriteAllText(Path.Combine(dir, "structures.txt"), "BveTs Structure List 2.00\r\n" + string.Join("\r\n", r.Structures) + "\r\n", Encoding.ASCII);
            File.WriteAllText(Path.Combine(dir, "stations.txt"),
                "Bvets Station List 1.00\r\n" +
                "s1,A,10:00:00,10:00:30,15,,0,10,0.2,,,0,0\r\n" +
                "s2,B,10:06:00,t,15,,0,10,0.2,,,0,0\r\n", Encoding.ASCII);
            if (r.Sounds.Count > 0) File.WriteAllText(Path.Combine(dir, "sounds.txt"), "Bvets Sound List 0.01\r\n" + string.Join("\r\n", r.Sounds) + "\r\n", Encoding.ASCII);
            if (r.Sounds3D.Count > 0) File.WriteAllText(Path.Combine(dir, "sounds3d.txt"), "Bvets Sound List 0.01\r\n" + string.Join("\r\n", r.Sounds3D) + "\r\n", Encoding.ASCII);
            File.WriteAllText(Path.Combine(dir, "scenario.txt"),
                "BveTs Scenario 2.00\r\n" +
                "Title = memprobe " + name + "\r\n" +
                "Route = map.txt\r\n" +
                "Vehicle = ..\\vehicle\\vehicle.txt\r\n", Encoding.ASCII);
            return new Cond { Name = name, Group = group, Count = count, Unit = unit, Desc = desc };
        }

        /// <summary>
        /// 車両: 指定した車両ファイルを写し、参照をフルパスに書き換える(ATS プラグインの行は外す。プラグインの分を測りに入れないため)。
        /// 車両の分は、どの条件でも同じ固定分になる。
        /// </summary>
        private void WriteVehicle(string src)
        {
            string dir = Path.Combine(root, "vehicle");
            Directory.CreateDirectory(dir);
            var sjis = Encoding.GetEncoding(932);
            var lines = File.ReadAllLines(src, sjis);
            var outLines = new List<string> { lines[0] };
            string baseDir = Path.GetDirectoryName(Path.GetFullPath(src));
            foreach (var line in lines.Skip(1))
            {
                int eq = line.IndexOf('=');
                string t = line.Trim();
                if (eq < 0 || t.StartsWith(";") || t.StartsWith("#") || t.StartsWith("[")) continue;
                string key = line.Substring(0, eq).Trim();
                if (key.StartsWith("Ats", StringComparison.OrdinalIgnoreCase)) continue;
                string val = line.Substring(eq + 1).Trim();
                int c = val.IndexOf(';'); if (c >= 0) val = val.Substring(0, c).Trim();
                if (val.Length == 0) continue;
                outLines.Add(key + " = " + Path.GetFullPath(Path.Combine(baseDir, val)));
            }
            // 書き出しは UTF-8(BOM なし)。BVE6 は文字コードの指定の無いファイルを UTF-8 として読むため(Shift_JIS だと日本語のフォルダ名が化けて見つからない)
            File.WriteAllLines(Path.Combine(dir, "vehicle.txt"), outLines, new UTF8Encoding(false));
        }

        // ------------------------------------------------------------------
        // ファイルを作る
        // ------------------------------------------------------------------

        private static string F(double v) => v.ToString("0.000000", CultureInfo.InvariantCulture);

        /// <summary>テクスチャを貼った板(2 m × 2 m)。</summary>
        private static string Quad(string texture) =>
            "xof 0302txt 0032\r\n" +
            "Mesh {\r\n 4;\r\n -1.0;0.0;0.0;,\r\n 1.0;0.0;0.0;,\r\n 1.0;2.0;0.0;,\r\n -1.0;2.0;0.0;;\r\n" +
            " 2;\r\n 3;0,2,1;,\r\n 3;0,3,2;;\r\n" +
            " MeshMaterialList {\r\n  1;\r\n  2;\r\n  0,\r\n  0;;\r\n" +
            "  Material {\r\n   1.000000;1.000000;1.000000;1.000000;;\r\n   0.000000;\r\n   0.000000;0.000000;0.000000;;\r\n   0.000000;0.000000;0.000000;;\r\n" +
            "   TextureFilename {\r\n    \"" + texture + "\";\r\n   }\r\n  }\r\n }\r\n" +
            " MeshTextureCoords {\r\n  4;\r\n  0.0;1.0;,\r\n  1.0;1.0;,\r\n  1.0;0.0;,\r\n  0.0;0.0;;\r\n }\r\n}\r\n";

        /// <summary>side×side の頂点の格子(地面のような板)。materials 個のマテリアルに面を順に割り当てる。seed で高さを少し変え、ファイルごとに中身を変える。</summary>
        private static string Grid(int side, int materials, bool normals, int seed)
        {
            var rnd = new Random(seed + 1);
            var sb = new StringBuilder("xof 0302txt 0032\r\nMesh {\r\n");
            int nv = side * side;
            sb.Append(' ').Append(nv).Append(";\r\n");
            for (int j = 0; j < side; j++)
                for (int i = 0; i < side; i++)
                    sb.Append(' ').Append(F(i * 0.1)).Append(';').Append(F(rnd.NextDouble() * 0.05)).Append(';').Append(F(j * 0.1))
                      .Append(j == side - 1 && i == side - 1 ? ";;\r\n" : ";,\r\n");
            int nf = 2 * (side - 1) * (side - 1);
            sb.Append(' ').Append(nf).Append(";\r\n");
            int f = 0;
            for (int j = 0; j < side - 1; j++)
                for (int i = 0; i < side - 1; i++)
                {
                    int a = j * side + i, b = a + 1, c = a + side, d = c + 1;
                    sb.Append(" 3;").Append(a).Append(',').Append(c).Append(',').Append(b).Append(++f == nf ? ";;\r\n" : ";,\r\n");
                    sb.Append(" 3;").Append(b).Append(',').Append(c).Append(',').Append(d).Append(++f == nf ? ";;\r\n" : ";,\r\n");
                }
            sb.Append(" MeshMaterialList {\r\n  ").Append(materials).Append(";\r\n  ").Append(nf).Append(";\r\n");
            for (int k = 0; k < nf; k++) sb.Append("  ").Append(k % materials).Append(k == nf - 1 ? ";;\r\n" : ",\r\n");
            for (int m = 0; m < materials; m++)
            {
                double g = 0.3 + 0.7 * m / Math.Max(1, materials - 1);
                sb.Append("  Material {\r\n   ").Append(F(g)).Append(';').Append(F(1 - g * 0.5)).Append(';').Append(F(0.5)).Append(";1.000000;;\r\n")
                  .Append("   0.000000;\r\n   0.000000;0.000000;0.000000;;\r\n   0.000000;0.000000;0.000000;;\r\n  }\r\n");
            }
            sb.Append(" }\r\n");
            if (normals)
            {
                sb.Append(" MeshNormals {\r\n  ").Append(nv).Append(";\r\n");
                for (int k = 0; k < nv; k++) sb.Append("  0.000000;1.000000;0.000000;").Append(k == nv - 1 ? ";\r\n" : ",\r\n");
                sb.Append("  ").Append(nf).Append(";\r\n");
                f = 0;
                for (int j = 0; j < side - 1; j++)
                    for (int i = 0; i < side - 1; i++)
                    {
                        int a = j * side + i, b = a + 1, c = a + side, d = c + 1;
                        sb.Append("  3;").Append(a).Append(',').Append(c).Append(',').Append(b).Append(++f == nf ? ";;\r\n" : ";,\r\n");
                        sb.Append("  3;").Append(b).Append(',').Append(c).Append(',').Append(d).Append(++f == nf ? ";;\r\n" : ";,\r\n");
                    }
                sb.Append(" }\r\n");
            }
            sb.Append(" MeshTextureCoords {\r\n  ").Append(nv).Append(";\r\n");
            for (int j = 0; j < side; j++)
                for (int i = 0; i < side; i++)
                    sb.Append("  ").Append(F((double)i / (side - 1))).Append(';').Append(F((double)j / (side - 1)))
                      .Append(j == side - 1 && i == side - 1 ? ";;\r\n" : ";,\r\n");
            sb.Append(" }\r\n}\r\n");
            return sb.ToString();
        }

        /// <summary>中身がばらばらの画像(圧縮で小さくならないように)。fmt: png24・png32・bmp24・dds1(DXT1)・dds1m(DXT1 ミップあり)・dds5m(DXT5 ミップあり)。</summary>
        private void MakeImage(string path, int w, int h, string fmt)
        {
            if (fmt.StartsWith("dds"))
            {
                var img = new Rgba { W = w, H = h, Px = new byte[w * h * 4] };
                rnd.NextBytes(img.Px);
                if (!fmt.StartsWith("dds5")) for (int i = 3; i < img.Px.Length; i += 4) img.Px[i] = 255;
                DdsWriter.Write(path, img, fmt.StartsWith("dds5") ? DdsWriter.Kind.Dxt5 : DdsWriter.Kind.Dxt1, fmt.EndsWith("m"));
                return;
            }
            var pf = fmt == "png32" ? PixelFormat.Format32bppArgb : PixelFormat.Format24bppRgb;
            using (var bmp = new Bitmap(w, h, pf))
            {
                var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, pf);
                var buf = new byte[data.Stride * h];
                rnd.NextBytes(buf);
                Marshal.Copy(buf, 0, data.Scan0, buf.Length);
                bmp.UnlockBits(data);
                bmp.Save(path, fmt.StartsWith("bmp") ? ImageFormat.Bmp : ImageFormat.Png);
            }
        }

        /// <summary>雑音の WAV(PCM)。</summary>
        private void MakeWav(string path, int rate, int ch, int bits, int seconds)
        {
            int bps = bits / 8;
            int dataBytes = rate * ch * bps * seconds;
            // 小さな音の雑音(鳴っても大きな音にならないように、振幅は最大の 1/128 ほど)
            var data = new byte[dataBytes];
            for (int i = 0; i < dataBytes; i += bps)
            {
                int v = rnd.Next(-256, 256);
                if (bps == 2) { data[i] = (byte)v; data[i + 1] = (byte)(v >> 8); }
                else { data[i] = 0; data[i + 1] = (byte)v; data[i + 2] = (byte)(v >> 8); }
            }
            using (var bw = new BinaryWriter(File.Create(path)))
            {
                bw.Write(Encoding.ASCII.GetBytes("RIFF")); bw.Write(36 + dataBytes); bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt ")); bw.Write(16); bw.Write((short)1); bw.Write((short)ch); bw.Write(rate);
                bw.Write(rate * ch * bps); bw.Write((short)(ch * bps)); bw.Write((short)bits);
                bw.Write(Encoding.ASCII.GetBytes("data")); bw.Write(dataBytes); bw.Write(data);
            }
        }
    }
}
