using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace BveRefViewer
{
    /// <summary>
    /// フォルダの中のファイルを、配列にまとめずに1つずつ列挙する(大量のファイルがあるフォルダでもメモリが増えない)。
    /// アクセスできない・途中で消えたフォルダは飛ばす(Directory.EnumerateFiles の AllDirectories は、
    /// 途中のフォルダで例外が出ると全体が止まるため、自分で1フォルダずつたどる)。
    ///
    /// ジャンクション・シンボリックリンク(再解析ポイント)のフォルダは、これまでどおりたどる(共有のフォルダを
    /// ジャンクションで置く使い方があるため)。ただし、行き先が自分の上のフォルダ(たどってきた道のどれか)なら
    /// 輪になるのでたどらない。行き先は Windows に実際のパスを問い合わせて調べる(分からなければ、これまでどおりたどる)。
    /// </summary>
    internal static class FileWalker
    {
        /// <summary>たどっているフォルダ1つ(呼び出し元に返すパスと、実際のパス・親)。</summary>
        private sealed class Frame
        {
            public string Path;
            /// <summary>リンクをたどった先の実際のパス(輪になっていないかを調べる用。最後の「\」は無し)。</summary>
            public string Real;
            public Frame Parent;
        }

        /// <summary>
        /// dir の下(サブフォルダも)のファイル。1つのフォルダの中は、ファイル → サブフォルダの順。
        /// ascendingSubfolders: true ならサブフォルダを名前順にたどる。false なら一覧に出た順の逆
        /// (以前の作りと同じ並び。画面の一覧などの並びを変えないため)。
        /// サブフォルダの名前だけは1フォルダ分を覚えておく(たどる順を決めるため)。ファイルの名前は持たない。
        /// </summary>
        public static IEnumerable<string> EnumerateFiles(string dir, CancellationToken token = default, bool ascendingSubfolders = false)
        {
            int n = 0;
            foreach (var folder in Folders(dir, token, ascendingSubfolders))
                foreach (var f in Safe(() => Directory.EnumerateFiles(folder)))
                {
                    if ((++n & 255) == 0) token.ThrowIfCancellationRequested();
                    yield return f;
                }
        }

        /// <summary>
        /// EnumerateFiles と同じ並びで、大きさ・更新日時の入ったファイルの情報を返す。情報はフォルダを列挙したときに
        /// Windows から一緒に返ってくるので、1つずつ問い合わせ直さない(大量のファイルの大きさを出すときに速い)。
        /// </summary>
        public static IEnumerable<FileInfo> EnumerateFileInfos(string dir, CancellationToken token = default, bool ascendingSubfolders = false)
        {
            int n = 0;
            foreach (var folder in Folders(dir, token, ascendingSubfolders))
                foreach (var f in SafeInfo(() => new DirectoryInfo(folder).EnumerateFiles()))
                {
                    if ((++n & 255) == 0) token.ThrowIfCancellationRequested();
                    yield return f;
                }
        }

        /// <summary>
        /// たどるフォルダを順に返す(呼び出し元がそのフォルダのファイルを読み終えてから、サブフォルダを調べる)。
        /// 返すパスは、dir の書き方に、サブフォルダの名前を順につないだもの(以前の Directory.EnumerateDirectories と同じ)。
        /// </summary>
        private static IEnumerable<string> Folders(string dir, CancellationToken token, bool ascendingSubfolders)
        {
            var stack = new Stack<Frame>();
            stack.Push(new Frame { Path = dir, Real = TrimEnd(RealPath(dir) ?? FullOrSame(dir)) });
            while (stack.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var cur = stack.Pop();
                yield return cur.Path;

                var subs = new List<Frame>();
                foreach (var d in SafeInfo(() => new DirectoryInfo(cur.Path).EnumerateDirectories()))
                {
                    var f = new Frame { Path = System.IO.Path.Combine(cur.Path, d.Name), Parent = cur };
                    bool link = (d.Attributes & FileAttributes.ReparsePoint) != 0;
                    f.Real = link ? TrimEnd(RealPath(f.Path) ?? cur.Real + "\\" + d.Name) : cur.Real + "\\" + d.Name;
                    if (link && LoopsBack(f)) continue; // 行き先がたどってきた道の上なら、輪になるのでたどらない
                    subs.Add(f);
                }
                if (ascendingSubfolders)
                {
                    subs.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
                    for (int i = subs.Count - 1; i >= 0; i--) stack.Push(subs[i]); // 名前の若い順に取り出す
                }
                else
                {
                    foreach (var s in subs) stack.Push(s);
                }
            }
        }

        /// <summary>リンクの行き先が、たどってきた道のどれか(そのものか、その上のフォルダ)か。</summary>
        private static bool LoopsBack(Frame f)
        {
            for (var p = f.Parent; p != null; p = p.Parent)
                if (string.Equals(p.Real, f.Real, StringComparison.OrdinalIgnoreCase) ||
                    p.Real.StartsWith(f.Real + "\\", StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private static string TrimEnd(string p) => p.Length > 3 ? p.TrimEnd('\\') : p;

        private static string FullOrSame(string p)
        {
            try { return System.IO.Path.GetFullPath(p); } catch (Exception) { return p; }
        }

        // ------------------------------------------------------------------
        // 実際のパス(リンクをたどった先)
        // ------------------------------------------------------------------

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder buffer, uint length, uint flags);

        /// <summary>
        /// フォルダの実際のパス(ジャンクション・シンボリックリンクをたどった先)。分からなければ null
        /// (Windows 以外・アクセスできない・行き先が無いなど)。
        /// </summary>
        internal static string RealPath(string dir)
        {
            try
            {
                const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000, OPEN_EXISTING = 3, SHARE_ALL = 7;
                using (var h = CreateFileW(dir, 0, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                {
                    if (h.IsInvalid) return null;
                    var sb = new StringBuilder(1024);
                    uint len = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
                    if (len == 0) return null;
                    if (len >= sb.Capacity)
                    {
                        sb = new StringBuilder((int)len + 1);
                        len = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
                        if (len == 0 || len >= sb.Capacity) return null;
                    }
                    string p = sb.ToString();
                    // 「\\?\C:\…」「\\?\UNC\server\share\…」の形で返る
                    if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + p.Substring(8);
                    if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p.Substring(4);
                    return p;
                }
            }
            catch (Exception)
            {
                return null; // Windows 以外(テストを .NET 8 で動かすときなど)では使えない
            }
        }

        // ------------------------------------------------------------------

        /// <summary>Safe と同じ(ファイル・フォルダの情報を返すもの用)。</summary>
        public static IEnumerable<T> SafeInfo<T>(Func<IEnumerable<T>> list)
        {
            IEnumerator<T> e;
            try { e = list().GetEnumerator(); }
            catch (Exception) { yield break; }
            using (e)
            {
                while (true)
                {
                    T cur;
                    try
                    {
                        if (!e.MoveNext()) yield break;
                        cur = e.Current;
                    }
                    catch (Exception) { yield break; }
                    yield return cur;
                }
            }
        }

        /// <summary>
        /// 1つのフォルダの中身を1つずつ返す。始めるときや途中で例外が出たら(アクセス拒否・消えたなど)、そこで終わる。
        /// </summary>
        public static IEnumerable<string> Safe(Func<IEnumerable<string>> list)
        {
            IEnumerator<string> e;
            try { e = list().GetEnumerator(); }
            catch (Exception) { yield break; }
            using (e)
            {
                while (true)
                {
                    string cur;
                    try
                    {
                        if (!e.MoveNext()) yield break;
                        cur = e.Current;
                    }
                    catch (Exception) { yield break; }
                    yield return cur;
                }
            }
        }
    }
}
