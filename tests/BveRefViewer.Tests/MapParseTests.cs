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
    /// マップの文の読み方: 複数行に分かれた文、「+」でつないだ式、乱数で決まるファイル名、数字で始まる変数名。
    /// 公開用にまとめるとき他列車ファイルが抜けないことが目的。
    /// </summary>
    public class MapParseTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "bveref-map-" + Guid.NewGuid().ToString("N"));
        private static bool OnWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        public MapParseTests() { Directory.CreateDirectory(dir); }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }

        private static BveTextFile Text(string s) => BveText.Decode(Encoding.UTF8.GetBytes(s));

        [Fact]
        public void Statements_SpanLines_AndIgnoreComments()
        {
            var t = Text("BveTs Map 2.02\n# コメント 'x.txt';\nTrain['a'].Load(\n  'Train\\a.txt', 'L', 1);  // 後ろのコメント\n100;\n$v = 'a;b.txt';\n");
            var stmts = RefScanner.MapStatements(t.Lines, t.FirstLineIsHeader).ToList();
            Assert.Equal(2, stmts.Count); // 距離程だけの「100;」とコメントは返さない
            Assert.StartsWith("Train['a'].Load(", stmts[0].stmt);
            Assert.Contains("'Train\\a.txt'", stmts[0].stmt);
            Assert.Equal(3, stmts[0].line); // 文の始まりの行
            Assert.Equal("$v = 'a;b.txt'", stmts[1].stmt); // 引用符の中の「;」で切らない
        }

        [Fact]
        public void SplitArgs_KeepsNestedCalls()
        {
            var args = RefScanner.SplitMapArgs("'k', 'a_' + ceil(rand(3, 4)) + '.txt', 'L', 1) + x");
            Assert.Equal(4, args.Count);
            Assert.Equal(" 'a_' + ceil(rand(3, 4)) + '.txt'", args[1]);
        }

        [Fact]
        public void Eval_ConcatenatesLiteralsAndVariables()
        {
            var vars = new Dictionary<string, RefScanner.MapValue>(StringComparer.OrdinalIgnoreCase)
            {
                ["dir"] = new RefScanner.MapValue { Text = "Train\\" },
                ["3913A"] = new RefScanner.MapValue { Text = "Train\\c.txt" },
            };
            var a = RefScanner.EvalMapExpr("$dir + 'a' + 2 + '.txt'", vars).Value;
            Assert.Equal("Train\\a2.txt", a.Text);
            Assert.False(a.Pattern);
            // 数字で始まる変数名(列車番号を変数名にする路線がある)
            Assert.Equal("Train\\c.txt", RefScanner.EvalMapExpr(" $3913A", vars).Value.Text);
            // 乱数などは「*」
            var r = RefScanner.EvalMapExpr("'Train\\local_' + Ceil(Rand(35)) + '.txt'", vars).Value;
            Assert.Equal("Train\\local_*.txt", r.Text);
            Assert.True(r.Pattern);
            // 文字列の部分が無い式は値なし
            Assert.Null(RefScanner.EvalMapExpr("$unknown + rand(2)", vars));
        }

        [Fact]
        public void MatchPattern_FindsExistingFiles()
        {
            if (!OnWindows) return;
            Directory.CreateDirectory(Path.Combine(dir, "Train"));
            foreach (var n in new[] { "local_1.txt", "local_2.txt", "local_x.csv", "other.txt" })
                File.WriteAllText(Path.Combine(dir, "Train", n), "");
            var m = RefScanner.MatchPattern(dir, "Train\\local_*.txt", 100);
            Assert.Equal(new[] { "Train\\local_1.txt", "Train\\local_2.txt" }, m);
        }

        [Fact]
        public void Scan_FindsTrainsFromExpressions()
        {
            if (!OnWindows) return;
            Directory.CreateDirectory(Path.Combine(dir, "Train"));
            foreach (var n in new[] { "r_1.txt", "r_2.txt", "multi.txt", "num.txt" })
                File.WriteAllText(Path.Combine(dir, "Train", n), "BveTs Train 1.00\n");
            string map = Path.Combine(dir, "map.txt");
            File.WriteAllText(map,
                "BveTs Map 2.02:utf-8\n" +
                "$r = 'Train\\r_' + Ceil(Rand(2)) + '.txt';\n" +
                "Train.Add('r', $r, 'L', 1);\n" +
                "Train['m'].Load(\n    'Train\\multi.txt',\n    'L', 1);\n" +
                "$3913A = 'Train\\num.txt';\n" +
                "Train['3913A'].Load($3913A, 'L', 1);\n", new UTF8Encoding(false));
            var root = new RefScanner().ScanRoot(map);
            var trains = root.Children.Where(c => c.Kind == FileKind.OtherTrain && c.Exists).Select(c => Path.GetFileName(c.FullPath)).ToList();
            Assert.Contains("r_1.txt", trains);
            Assert.Contains("r_2.txt", trains);
            Assert.Contains("multi.txt", trains);
            Assert.Contains("num.txt", trains);
            Assert.All(root.Children.Where(c => c.FullPath.Contains("r_")), c => Assert.StartsWith("式から推定", c.Note));
        }
    }
}
