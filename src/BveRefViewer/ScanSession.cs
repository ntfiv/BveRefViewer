using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace BveRefViewer
{
    /// <summary>
    /// 1回の調べる操作(公開用にまとめるときの、複数の車両・シナリオの調査など)の間だけ使うキャッシュ。
    /// ファイルから分かること(ヘッダー・DLL の情報・.x のテクスチャ・ファイルに書かれた参照)だけを持ち、
    /// 参照ツリー(RefNode)は持たない。同じファイルを別の車両・シナリオから読んでも、ツリー・参照元・行番号・
    /// 相対パスの解決は、それぞれの調査で作り直す(キャッシュから返すのは「ファイルに何が書いてあるか」だけ)。
    /// 古い内容を使わないよう、取り出すたびにファイルの大きさと更新日時を確かめ、違えば読み直す。
    /// 操作が終わったら捨てる(長く持ち続ける全体のキャッシュにはしない)。
    /// </summary>
    internal sealed class ScanSession
    {
        private struct Stamp
        {
            public long Length;
            public long Time;
        }

        private sealed class Entry
        {
            public Stamp Stamp;
            public object Value;
        }

        // 「種類\nフルパス」 → 値
        private readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private readonly object gate = new object();

        /// <summary>キャッシュから返した回数・読んで作った回数(測定用)。</summary>
        public int Hits, Misses;

        private static bool TryStamp(string path, out Stamp s)
        {
            s = default;
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists) return false;
                s = new Stamp { Length = fi.Length, Time = fi.LastWriteTimeUtc.Ticks };
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// path について kind の値を返す。キャッシュにあって、ファイルの大きさ・更新日時が同じならそれを返し、
        /// 無ければ make で作って覚える。ファイルが無い・調べられないときは覚えずに make の結果を返す。
        /// </summary>
        public T Get<T>(string kind, string path, Func<T> make) where T : class
        {
            string key = kind + "\n" + path;
            if (!TryStamp(path, out var now))
            {
                Interlocked.Increment(ref Misses);
                return make();
            }
            lock (gate)
            {
                if (entries.TryGetValue(key, out var e) && e.Stamp.Length == now.Length && e.Stamp.Time == now.Time)
                {
                    Hits++;
                    return (T)e.Value;
                }
            }
            var value = make();
            lock (gate)
            {
                Misses++;
                if (value != null) entries[key] = new Entry { Stamp = now, Value = value };
            }
            return value;
        }

        /// <summary>覚えているものを捨てる。</summary>
        public void Clear()
        {
            lock (gate) entries.Clear();
        }
    }

    /// <summary>テキストのファイルに書かれていた参照(どこから読まれても同じもの)。調査ごとに、これから参照ツリーを作る。</summary>
    internal sealed class ParsedText
    {
        public string EncodingName, HeaderType, HeaderVersion, EncodingWarning;
        public readonly List<Emission> Emissions = new List<Emission>();

        /// <summary>参照1つ(フォルダの指定か、ファイルの指定)。パスはまだ解決していない(書かれたまま)。</summary>
        internal struct Emission
        {
            public bool Folder;
            public string Raw, Key, Section;
            public int Line;
            public bool PathKey;
        }
    }

    /// <summary>
    /// ファイルを開いた回数・読んだバイト数(測定用。プロセス全体で数える)。
    /// </summary>
    internal static class IoStats
    {
        public static long TextOpens, TextBytes, HeaderReads, PeReads, PeBytes;

        public static void AddText(long bytes) { Interlocked.Increment(ref TextOpens); Interlocked.Add(ref TextBytes, bytes); }
        public static void AddBytes(long bytes) => Interlocked.Add(ref TextBytes, bytes);
        public static void AddHeader() => Interlocked.Increment(ref HeaderReads);
        public static void AddPe(long bytes) { Interlocked.Increment(ref PeReads); Interlocked.Add(ref PeBytes, bytes); }

        public static string Describe(ScanSession session = null)
            => $"テキストを開いた回数 {TextOpens:#,0}(読んだ {TextBytes / 1024.0 / 1024.0:F1} MB)、ヘッダーだけ読んだ回数 {HeaderReads:#,0}、" +
               $"DLL を読んだ回数 {PeReads:#,0}({PeBytes / 1024.0 / 1024.0:F1} MB)" +
               (session != null ? $"、キャッシュから返した {session.Hits:#,0} 回・読んで作った {session.Misses:#,0} 回" : "");
    }
}
