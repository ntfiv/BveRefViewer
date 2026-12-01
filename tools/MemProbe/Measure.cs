using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace MemProbe
{
    /// <summary>
    /// BVE をシナリオを引数にして起動し、読み込みが落ち着くまでのメモリー・GPU メモリーを測る(試作 BveSlimProto の Measure と同じやり方)。
    /// キー入力・クリックはしない。測り終えたら閉じる(閉じなければ強制終了)。起動前から BVE が動いていたら測らない。
    /// </summary>
    internal static class Measure
    {
        public sealed class Result
        {
            public bool Ok, Relaunched;
            public string ErrorText, Note;
            public double LoadSeconds;
            public long PrivatePeak, PrivateEnd, WorkingEnd, GpuDedicatedEnd, GpuSharedEnd;
        }

        public static Result Run(string bveExe, string scenario, int timeoutSec, Action<string> log)
        {
            var r = new Result();
            if (Process.GetProcessesByName("BveTs").Length > 0) { r.Note = "BVE がすでに起動しているので測らない"; return r; }
            var psi = new ProcessStartInfo(bveExe, "\"" + scenario + "\"") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(bveExe) };
            var sw = Stopwatch.StartNew();
            var launched = DateTime.Now.AddSeconds(-1);
            var p = Process.Start(psi);
            try
            {
                long lastPriv = 0; double stableSince = -1;
                while (sw.Elapsed.TotalSeconds < timeoutSec)
                {
                    Thread.Sleep(1000);
                    p.Refresh();
                    if (p.HasExited)
                    {
                        // BveEX が入っていると、BveTs.exe が自分を起動し直してから終わる。起動し直した方を測る
                        Process next = null;
                        for (int k = 0; k < 10 && next == null; k++)
                        {
                            next = Ours(launched).FirstOrDefault(x => x.Id != p.Id && !x.HasExited);
                            if (next == null) Thread.Sleep(1000);
                        }
                        if (next == null) { r.Note = "BVE が途中で終了した"; break; }
                        r.Relaunched = true; p = next; lastPriv = 0; stableSince = -1;
                        continue;
                    }
                    long priv = p.PrivateMemorySize64;
                    GpuMemory(p.Id, out long ded, out long shr);
                    double t = sw.Elapsed.TotalSeconds;
                    r.PrivatePeak = Math.Max(r.PrivatePeak, priv);
                    r.PrivateEnd = priv; r.WorkingEnd = p.WorkingSet64; r.GpuDedicatedEnd = ded; r.GpuSharedEnd = shr;
                    bool steady = Math.Abs(priv - lastPriv) < Math.Max(2L << 20, priv / 400);
                    lastPriv = priv;
                    if (steady && t > 8) { if (stableSince < 0) stableSince = t; }
                    else stableSince = -1;
                    // 15 秒続けて増えなければ読み込み完了とみなす(BVE は読み込み後は運転画面で止まっている)
                    if (stableSince >= 0 && t - stableSince >= 15) { r.Ok = true; r.LoadSeconds = stableSince; break; }
                }
                if (!r.Ok && r.Note == null) r.Note = $"{timeoutSec} 秒たっても落ち着かなかった";
                // メモリーが落ち着いても、エラーの画面で止まっていることがある(画面の文字を読むだけ。押さない)
                foreach (var q in Ours(launched)) { var tx = DialogText(q.Id); if (tx != null) r.ErrorText = tx; }
                if (r.ErrorText != null) { r.Ok = false; r.Note = "エラーの画面: " + r.ErrorText; }
            }
            finally
            {
                foreach (var q in Ours(launched))
                {
                    if (q.HasExited) continue;
                    try { q.CloseMainWindow(); } catch { }
                    if (!q.WaitForExit(15000)) { try { q.Kill(); q.WaitForExit(10000); } catch { } }
                }
            }
            return r;
        }

        private static readonly string[] ErrorWords = { "エラー", "D3DXERR", "D3DXFERR", "再試行", "例外", "Exception", "見つかりません" };

        /// <summary>そのプロセスの窓の中の文字(UI Automation)。エラーらしい言葉があれば返す。</summary>
        private static string DialogText(int pid)
        {
            try
            {
                var cond = new System.Windows.Automation.PropertyCondition(System.Windows.Automation.AutomationElement.ProcessIdProperty, pid);
                var wins = System.Windows.Automation.AutomationElement.RootElement.FindAll(System.Windows.Automation.TreeScope.Children, cond);
                var texts = new List<string>();
                foreach (System.Windows.Automation.AutomationElement w in wins)
                    foreach (System.Windows.Automation.AutomationElement e in w.FindAll(System.Windows.Automation.TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition))
                    {
                        string n = e.Current.Name;
                        if (!string.IsNullOrWhiteSpace(n) && !texts.Contains(n.Trim())) texts.Add(n.Trim());
                        if (texts.Count > 80) break;
                    }
                var hit = texts.Where(t => ErrorWords.Any(k => t.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
                // エラーがあれば、画面の文字をすべて返す(どのファイルの何が悪いかは、一覧の項目に出ることがあるため)
                return hit.Count == 0 ? null : string.Join(" / ", texts);
            }
            catch { return null; }
        }

        /// <summary>launched より後に起動した BveTs.exe(測るために起動したもの)。</summary>
        private static IEnumerable<Process> Ours(DateTime launched)
        {
            foreach (var q in Process.GetProcessesByName("BveTs"))
            {
                DateTime st;
                try { st = q.StartTime; } catch { continue; }
                if (st >= launched) yield return q;
            }
        }

        /// <summary>そのプロセスの GPU メモリー(Windows 10 以降の「GPU Process Memory」カウンター)。</summary>
        private static void GpuMemory(int pid, out long dedicated, out long shared)
        {
            dedicated = 0; shared = 0;
            try
            {
                var cat = new PerformanceCounterCategory("GPU Process Memory");
                string prefix = "pid_" + pid + "_";
                foreach (var inst in cat.GetInstanceNames().Where(i => i.StartsWith(prefix)))
                {
                    using (var c1 = new PerformanceCounter("GPU Process Memory", "Dedicated Usage", inst, true)) dedicated += c1.RawValue;
                    using (var c2 = new PerformanceCounter("GPU Process Memory", "Shared Usage", inst, true)) shared += c2.RawValue;
                }
            }
            catch { }
        }
    }
}
