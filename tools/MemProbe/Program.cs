using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MemProbe
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            if (args.Length >= 3 && args[0] == "gen")
            {
                var list = new Generator(Path.GetFullPath(args[1])).All(args[2]);
                Console.WriteLine($"{list.Count} 条件を作った: {args[1]}");
                foreach (var c in list) Console.WriteLine($"  {c.Name}: {c.Desc}");
                return 0;
            }
            if (args.Length >= 3 && args[0] == "gen2")
            {
                var list = new Generator(Path.GetFullPath(args[1])).Round2(args[2]);
                Console.WriteLine($"{list.Count} 条件を作った: {args[1]}");
                return 0;
            }
            if (args.Length >= 3 && args[0] == "gen3")
            {
                // gen3 <フォルダ> <前の回の vehicle.txt> 名前=リストのフルパス …
                var real = args.Skip(3).Select(a => a.Split(new[] { '=' }, 2)).Select(p => new KeyValuePair<string, string>(p[0], p[1]));
                var list = new Generator(Path.GetFullPath(args[1])).Round3(args[2], real);
                Console.WriteLine($"{list.Count} 条件を作った: {args[1]}");
                foreach (var c in list) Console.WriteLine($"  {c.Name}({c.Count:#,0}): {c.Desc}");
                return 0;
            }
            if (args.Length >= 3 && args[0] == "gen7")
            {
                // gen7 <フォルダ> <前の回の vehicle.txt>
                var list = new Generator(Path.GetFullPath(args[1])).Round7(args[2]);
                Console.WriteLine($"{list.Count} 条件を作った: {args[1]}");
                foreach (var c in list) Console.WriteLine($"  {c.Name}: {c.Desc}");
                return 0;
            }
            if (args.Length >= 3 && args[0] == "gen6")
            {
                // gen6 <フォルダ> <前の回の vehicle.txt>
                var list = new Generator(Path.GetFullPath(args[1])).Round6(args[2]);
                Console.WriteLine($"{list.Count} 条件を作った: {args[1]}");
                foreach (var c in list) Console.WriteLine($"  {c.Name}: {c.Desc}");
                return 0;
            }
            if (args.Length >= 3 && args[0] == "gen5")
            {
                // gen5 <フォルダ> <前の回の vehicle.txt>
                var list = new Generator(Path.GetFullPath(args[1])).Round5(args[2]);
                Console.WriteLine($"{list.Count} 条件を作った: {args[1]}");
                return 0;
            }
            if (args.Length >= 3 && args[0] == "gen4")
            {
                // gen4 <フォルダ> <前の回の vehicle.txt>
                var list = new Generator(Path.GetFullPath(args[1])).Round4(args[2]);
                Console.WriteLine($"{list.Count} 条件を作った: {args[1]}");
                foreach (var c in list) Console.WriteLine($"  {c.Name}: {c.Desc}");
                return 0;
            }
            if (args.Length >= 2 && args[0] == "run") return Run(args);
            if (args.Length >= 2 && args[0] == "fit") { Fit(Path.GetFullPath(args[1]), args.Length >= 3 ? args[2] : null); return 0; }
            Console.WriteLine("MemProbe gen <フォルダ> <車両ファイル>        試しのデータを作る(車両は写して ATS を外す)");
            Console.WriteLine("MemProbe run <フォルダ> --bve <BveTs.exe> [--reps 2] [--only 名前,名前]   BVE で 1 つずつ開いて測り、results.csv に足す");
            Console.WriteLine("MemProbe fit <フォルダ> [出力.md]             1 個あたりの量を出す");
            return 1;
        }

        private static string Opt(string[] args, string name, string def = null)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : def;
        }

        private static List<Cond> Conditions(string root) =>
            File.ReadAllLines(Path.Combine(root, "conditions.txt"), Encoding.UTF8).Where(l => l.Length > 0).Select(Cond.Parse).ToList();

        // ------------------------------------------------------------------
        // run: 基準を最初・途中・最後に挟み、各条件を reps 回(2 回目は逆の順)測る
        // ------------------------------------------------------------------
        private static int Run(string[] args)
        {
            string root = Path.GetFullPath(args[1]);
            string bve = Opt(args, "--bve");
            int reps = int.Parse(Opt(args, "--reps", "2"), CultureInfo.InvariantCulture);
            var only = Opt(args, "--only")?.Split(',').ToList();
            if (bve == null || !File.Exists(bve)) { Console.WriteLine("--bve で BveTs.exe を指定してください"); return 1; }
            var conds = Conditions(root).Where(c => c.Name != "base" && (only == null || only.Contains(c.Name))).ToList();
            var order = new List<string> { "base" };
            for (int rep = 0; rep < reps; rep++)
            {
                var seq = rep % 2 == 0 ? conds : Enumerable.Reverse(conds).ToList();
                for (int i = 0; i < seq.Count; i++)
                {
                    order.Add(seq[i].Name);
                    if ((i + 1) % 8 == 0) order.Add("base");
                }
                order.Add("base");
            }
            string csv = Path.Combine(root, "results.csv");
            if (!File.Exists(csv)) File.WriteAllText(csv, "time,cond,ok,private_end,private_peak,working_end,gpu_dedicated,gpu_shared,load_sec,note\r\n", new UTF8Encoding(false));
            Console.WriteLine($"{order.Count} 回測る(1 回 20〜40 秒)");
            int n = 0;
            foreach (var name in order)
            {
                n++;
                string scenario = Path.Combine(root, name, "scenario.txt");
                Console.Write($"[{n}/{order.Count}] {DateTime.Now:HH:mm:ss} {name} … ");
                var r = Measure.Run(bve, scenario, 240, s => Console.WriteLine(s));
                string note = (r.Note ?? "").Replace(",", "、").Replace("\r", " ").Replace("\n", " ");
                File.AppendAllText(csv, string.Join(",", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), name, r.Ok ? "1" : "0",
                    r.PrivateEnd, r.PrivatePeak, r.WorkingEnd, r.GpuDedicatedEnd, r.GpuSharedEnd,
                    r.LoadSeconds.ToString("0.0", CultureInfo.InvariantCulture), note) + "\r\n", new UTF8Encoding(false));
                Console.WriteLine(r.Ok ? $"{MB(r.PrivateEnd)}(GPU 専用 {MB(r.GpuDedicatedEnd)})" : "失敗: " + r.Note);
                // 最初の基準が読めなければ、試しのデータの作りが BVE に合っていないので止める
                if (n == 1 && !r.Ok) { Console.WriteLine("基準が読めなかったので止めた"); return 2; }
                if (r.Note != null && r.Note.Contains("すでに起動")) { Console.WriteLine("BVE が起動していたので止めた"); return 3; }
            }
            return 0;
        }

        // ------------------------------------------------------------------
        // fit: 条件ごとの平均と基準との差から、1 個あたりの量を出す
        // ------------------------------------------------------------------
        private sealed class Row { public string Cond; public bool Ok; public long Priv, Gpu, GpuShared; }

        private static void Fit(string root, string outMd)
        {
            var conds = Conditions(root).ToDictionary(c => c.Name);
            var rows = File.ReadAllLines(Path.Combine(root, "results.csv"), Encoding.UTF8).Skip(1).Where(l => l.Length > 0).Select(l =>
            {
                var c = l.Split(',');
                return new Row { Cond = c[1], Ok = c[2] == "1", Priv = long.Parse(c[3]), Gpu = long.Parse(c[6]), GpuShared = long.Parse(c[7]) };
            }).Where(r => r.Ok).ToList();
            var mean = rows.GroupBy(r => r.Cond).ToDictionary(g => g.Key, g => (priv: g.Average(r => (double)r.Priv), gpu: g.Average(r => (double)r.Gpu), n: g.Count(),
                spread: g.Max(r => (double)r.Priv) - g.Min(r => (double)r.Priv)));
            var sb = new StringBuilder();
            if (!mean.TryGetValue("base", out var b)) { Console.WriteLine("基準の結果がない"); return; }
            sb.AppendLine($"基準: プライベートメモリー {MB(b.priv)}({b.n} 回、ばらつき {MB(b.spread)})、GPU 専用 {MB(b.gpu)}");
            sb.AppendLine();
            sb.AppendLine("| 条件 | 回数 | 基準との差 | GPU 専用の差 | 1 個あたり | 1 単位あたり | 内容 |");
            sb.AppendLine("|---|---:|---:|---:|---:|---:|---|");
            foreach (var c in conds.Values.Where(c => c.Name != "base"))
            {
                if (!mean.TryGetValue(c.Name, out var m)) { sb.AppendLine($"| {c.Name} | 0 | | | | | {c.Desc}(測れていない) |"); continue; }
                double d = m.priv - b.priv, dg = m.gpu - b.gpu;
                double per = c.Count > 0 ? d / c.Count : 0, perUnit = c.Count > 0 && c.Unit > 0 ? d / c.Count / c.Unit : 0;
                sb.AppendLine($"| {c.Name} | {m.n} | {MB(d)} | {MB(dg)} | {Bytes(per)} | {perUnit:0.00} B | {c.Desc}(ばらつき {MB(m.spread)}) |");
            }
            sb.AppendLine();
            // 置く数・文の数は、数を変えた条件どうしの傾き(1 個あたり)
            foreach (var g in new[] { "put", "stmt", "snd3d" })
            {
                var pts = conds.Values.Where(c => c.Group == g && mean.ContainsKey(c.Name)).Select(c => (x: (double)c.Count, y: mean[c.Name].priv - b.priv)).OrderBy(p => p.x).ToList();
                if (pts.Count < 2) continue;
                double mx = pts.Average(p => p.x), my = pts.Average(p => p.y);
                double slope = pts.Sum(p => (p.x - mx) * (p.y - my)) / pts.Sum(p => (p.x - mx) * (p.x - mx));
                sb.AppendLine($"- {g}: 1 個あたり {Bytes(slope)}(数を変えた {pts.Count} 条件の傾き)");
            }
            string text = sb.ToString();
            Console.WriteLine(text);
            if (outMd != null) File.WriteAllText(outMd, text, new UTF8Encoding(false));
        }

        private static string MB(double b) => (b / 1048576.0).ToString("+#,0.0;-#,0.0;0.0", CultureInfo.InvariantCulture) + " MB";
        private static string MB(long b) => (b / 1048576.0).ToString("#,0.0", CultureInfo.InvariantCulture) + " MB";
        private static string Bytes(double b) => Math.Abs(b) >= 1048576 ? MB(b) : Math.Abs(b) >= 1024 ? (b / 1024).ToString("#,0.0", CultureInfo.InvariantCulture) + " KB" : b.ToString("#,0", CultureInfo.InvariantCulture) + " B";
    }
}
