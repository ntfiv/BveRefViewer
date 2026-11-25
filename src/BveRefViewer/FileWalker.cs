using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace BveRefViewer
{
    /// <summary>
    /// フォルダの中のファイルを、配列にまとめずに1つずつ列挙する(大量のファイルがあるフォルダでもメモリが増えない)。
    /// アクセスできない・途中で消えたフォルダは飛ばす(Directory.EnumerateFiles の AllDirectories は、
    /// 途中のフォルダで例外が出ると全体が止まるため、自分で1フォルダずつたどる)。
    /// </summary>
    internal static class FileWalker
    {
        /// <summary>
        /// dir の下(サブフォルダも)のファイル。1つのフォルダの中は、ファイル → サブフォルダの順。
        /// ascendingSubfolders: true ならサブフォルダを名前順にたどる。false なら一覧に出た順の逆
        /// (以前の作りと同じ並び。画面の一覧などの並びを変えないため)。
        /// サブフォルダの名前だけは1フォルダ分を覚えておく(たどる順を決めるため)。ファイルの名前は持たない。
        /// </summary>
        public static IEnumerable<string> EnumerateFiles(string dir, CancellationToken token = default, bool ascendingSubfolders = false)
        {
            var stack = new Stack<string>();
            stack.Push(dir);
            int n = 0;
            while (stack.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                string cur = stack.Pop();
                foreach (var f in Safe(() => Directory.EnumerateFiles(cur)))
                {
                    if ((++n & 255) == 0) token.ThrowIfCancellationRequested();
                    yield return f;
                }
                var subs = new List<string>(Safe(() => Directory.EnumerateDirectories(cur)));
                if (ascendingSubfolders)
                {
                    subs.Sort(StringComparer.OrdinalIgnoreCase);
                    for (int i = subs.Count - 1; i >= 0; i--) stack.Push(subs[i]); // 名前の若い順に取り出す
                }
                else
                {
                    foreach (var s in subs) stack.Push(s);
                }
            }
        }

        /// <summary>
        /// EnumerateFiles と同じ並びで、大きさ・更新日時の入ったファイルの情報を返す。情報はフォルダを列挙したときに
        /// Windows から一緒に返ってくるので、1つずつ問い合わせ直さない(大量のファイルの大きさを出すときに速い)。
        /// </summary>
        public static IEnumerable<FileInfo> EnumerateFileInfos(string dir, CancellationToken token = default, bool ascendingSubfolders = false)
        {
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(dir));
            int n = 0;
            while (stack.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var cur = stack.Pop();
                foreach (var f in SafeInfo(() => cur.EnumerateFiles()))
                {
                    if ((++n & 255) == 0) token.ThrowIfCancellationRequested();
                    yield return f;
                }
                var subs = new List<DirectoryInfo>(SafeInfo(() => cur.EnumerateDirectories()));
                if (ascendingSubfolders)
                {
                    subs.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.FullName, b.FullName));
                    for (int i = subs.Count - 1; i >= 0; i--) stack.Push(subs[i]);
                }
                else
                {
                    foreach (var s in subs) stack.Push(s);
                }
            }
        }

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
