using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// シナリオ専用のリストを別の名前で作るときの、マップの書き換え(MapEdit)。
    /// 全体の流れ(FileOptimizer.TrimLists)は System.Drawing を使うプロジェクトにあるので、ここでは試さない。
    /// </summary>
    public class MapEditTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "bveref-mapedit-" + Guid.NewGuid().ToString("N"));
        public MapEditTests() { Directory.CreateDirectory(dir); }
        public void Dispose() { try { Directory.Delete(dir, true); } catch (Exception) { } }

        private string Write(string rel, string content, Encoding enc)
        {
            string p = Path.Combine(dir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, content, enc);
            return p;
        }

        private Dictionary<string, string> Map(params string[] pairs)
        {
            var m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pairs.Length; i += 2) m[Path.Combine(dir, pairs[i])] = Path.Combine(dir, pairs[i + 1]);
            return m;
        }

        [Fact]
        public void Rewrite_LoadAndInclude_FileNameOnly()
        {
            if (!OperatingSystem.IsWindows()) return;
            var sjis = Encoding.GetEncoding(932);
            string map = Write(@"r\633M.txt",
                "BveTs Map 2.02:shift_jis\r\n" +
                "include 'common\\head.txt';\r\n" +
                "Structure.Load('Structures\\Structures.txt');\r\n" +
                "Sound.Load ( 'sounds.csv' );\r\n" +
                "Sound3D.Load($dir + 'sounds3d.csv');\r\n" +   // 式は書き換えない
                "0;\r\n", sjis);
            var m = Map(@"r\common\head.txt", @"r\common\head_633M.txt",
                        @"r\Structures\Structures.txt", @"r\Structures\Structures_633M.txt",
                        @"r\sounds.csv", @"r\sounds_633M.csv",
                        @"r\sounds3d.csv", @"r\sounds3d_633M.csv");
            Assert.Equal(3, MapEdit.Count(map, Path.GetDirectoryName(map), m));
            Assert.Equal(3, MapEdit.Rewrite(map, map, Path.GetDirectoryName(map), m));
            Assert.Equal(
                "BveTs Map 2.02:shift_jis\r\n" +
                "include 'common\\head_633M.txt';\r\n" +
                "Structure.Load('Structures\\Structures_633M.txt');\r\n" +
                "Sound.Load ( 'sounds_633M.csv' );\r\n" +
                "Sound3D.Load($dir + 'sounds3d.csv');\r\n" +
                "0;\r\n",
                File.ReadAllText(map, sjis));
        }

        [Fact]
        public void Rewrite_IncludeCopy_UsesRootMapFolder()
        {
            if (!OperatingSystem.IsWindows()) return;
            // include したファイルの中のパスも、最上位のマップのフォルダが基準。写しは別の名前で書き、元は変えない
            var utf8 = new UTF8Encoding(false);
            string inc = Write(@"r\common\head.txt", "BveTs Map 2.02\nStructure.Load('list\\s.txt');\n", utf8);
            string copy = Path.Combine(dir, @"r\common\head_A.txt");
            int n = MapEdit.Rewrite(inc, copy, Path.Combine(dir, "r"), Map(@"r\list\s.txt", @"r\list\s_A.txt"));
            Assert.Equal(1, n);
            Assert.Equal("BveTs Map 2.02\nStructure.Load('list\\s_A.txt');\n", File.ReadAllText(copy));
            Assert.Equal("BveTs Map 2.02\nStructure.Load('list\\s.txt');\n", File.ReadAllText(inc));
        }
    }
}
