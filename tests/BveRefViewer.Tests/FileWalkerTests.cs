using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// FileWalker: フォルダの中のファイルを1つずつ列挙する。以前の作り(フォルダごとに配列を作る)と同じ並びになること、
    /// 消えたフォルダ・キャンセル。MatchPattern の打ち切りも確かめる。
    /// </summary>
    public class FileWalkerTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "bveref-walk-" + Guid.NewGuid().ToString("N"));
        private static bool OnWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        public FileWalkerTests()
        {
            if (!OnWindows) return;
            foreach (var d in new[] { "", "b", "a", "a\\z", "c" }) Directory.CreateDirectory(Path.Combine(dir, d));
            foreach (var f in new[] { "1.txt", "2.txt", "a\\a1.txt", "a\\z\\z1.txt", "b\\b1.txt", "c\\c1.txt" })
                File.WriteAllText(Path.Combine(dir, f), "");
        }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }

        /// <summary>以前の作り(フォルダごとに GetFiles・GetDirectories で配列を作り、スタックでたどる)。</summary>
        private static string[] OldWay(string root, bool ascending)
        {
            var list = new System.Collections.Generic.List<string>();
            var stack = new System.Collections.Generic.Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string cur = stack.Pop();
                list.AddRange(Directory.GetFiles(cur));
                var ds = Directory.GetDirectories(cur);
                foreach (var s in ascending ? ds.OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase).ToArray() : ds) stack.Push(s);
            }
            return list.ToArray();
        }

        [Fact]
        public void SameOrderAsOldWay()
        {
            if (!OnWindows) return;
            Assert.Equal(OldWay(dir, false), FileWalker.EnumerateFiles(dir).ToArray());
            Assert.Equal(OldWay(dir, true), FileWalker.EnumerateFiles(dir, default, ascendingSubfolders: true).ToArray());
            // 名前順にたどると: 直下 → a → a\z → b → c
            Assert.Equal(new[] { "1.txt", "2.txt", "a1.txt", "z1.txt", "b1.txt", "c1.txt" },
                FileWalker.EnumerateFiles(dir, default, true).Select(Path.GetFileName));
        }

        [Fact]
        public void FileInfos_SameAsNames_WithSize()
        {
            if (!OnWindows) return;
            File.WriteAllText(Path.Combine(dir, "a", "sized.txt"), "12345");
            foreach (bool asc in new[] { false, true })
                Assert.Equal(FileWalker.EnumerateFiles(dir, default, asc).ToArray(),
                             FileWalker.EnumerateFileInfos(dir, default, asc).Select(f => f.FullName).ToArray());
            Assert.Equal(5, FileWalker.EnumerateFileInfos(dir).Single(f => f.Name == "sized.txt").Length);
        }

        /// <summary>ジャンクションを作る(管理者の権限は要らない)。</summary>
        private static void Junction(string link, string target)
        {
            var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
            p.WaitForExit();
            Assert.True(Directory.Exists(link), "ジャンクションを作れませんでした");
        }

        [Fact]
        public void Junction_ToAncestor_IsNotFollowed()
        {
            if (!OnWindows) return;
            // a\loop → 一番上のフォルダ: たどると輪になる
            Junction(Path.Combine(dir, "a", "loop"), dir);
            var names = FileWalker.EnumerateFiles(dir).Select(f => f.Substring(dir.Length + 1)).ToList();
            Assert.Equal(6, names.Count); // 作ったファイルが1回ずつ
            Assert.DoesNotContain(names, n => n.Contains("loop"));
            Assert.Equal(names, FileWalker.EnumerateFileInfos(dir).Select(f => f.FullName.Substring(dir.Length + 1)).ToList());
        }

        [Fact]
        public void Junction_LoopThroughAnotherLink_IsNotFollowed()
        {
            if (!OnWindows) return;
            // c\shared → 外のフォルダ X(普通の共有の置き方。たどる)。X の中の back → 一番上のフォルダ(輪になる)
            string x = dir + "-X";
            Directory.CreateDirectory(x);
            try
            {
                File.WriteAllText(Path.Combine(x, "x1.txt"), "");
                Junction(Path.Combine(dir, "c", "shared"), x);
                Junction(Path.Combine(x, "back"), dir);
                var names = FileWalker.EnumerateFiles(dir).Select(Path.GetFileName).ToList();
                Assert.Equal(7, names.Count);             // 6 個 + 共有のフォルダの x1.txt
                Assert.Single(names, n => n == "x1.txt"); // ジャンクションの先の普通のファイルは、これまでどおり拾う
            }
            finally
            {
                try { Directory.Delete(Path.Combine(x, "back")); } catch (Exception) { }
                try { Directory.Delete(x, true); } catch (Exception) { }
            }
        }

        [Fact]
        public void RealPath_ResolvesJunction()
        {
            if (!OnWindows) return;
            string link = Path.Combine(dir, "b", "toA");
            Junction(link, Path.Combine(dir, "a"));
            Assert.Equal(Path.GetFullPath(Path.Combine(dir, "a")).TrimEnd('\\'), FileWalker.RealPath(link).TrimEnd('\\'), ignoreCase: true);
        }

        [Fact]
        public void MissingFolder_YieldsNothing()
        {
            Assert.Empty(FileWalker.EnumerateFiles(Path.Combine(dir, "no_such_folder")));
            Assert.Empty(FileWalker.Safe(() => Directory.EnumerateFiles(Path.Combine(dir, "no_such_folder"))));
        }

        [Fact]
        public void Cancel_Stops()
        {
            if (!OnWindows) return;
            var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() => FileWalker.EnumerateFiles(dir, cts.Token).ToList());
        }

        [Fact]
        public void MatchPattern_ReportsTruncation()
        {
            if (!OnWindows) return;
            string t = Path.Combine(dir, "Train");
            Directory.CreateDirectory(t);
            for (int i = 0; i < 5; i++) File.WriteAllText(Path.Combine(t, $"r_{i}.txt"), "");
            var three = RefScanner.MatchPattern(dir, "Train\\r_*.txt", 3, out bool cut);
            Assert.True(cut);
            Assert.Equal(new[] { "Train\\r_0.txt", "Train\\r_1.txt", "Train\\r_2.txt" }, three); // 名前順の最初の3つ
            var all = RefScanner.MatchPattern(dir, "Train\\r_*.txt", 5, out bool cut2);
            Assert.False(cut2);
            Assert.Equal(5, all.Count);
        }
    }
}
