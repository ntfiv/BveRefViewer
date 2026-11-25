using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace BveRefViewer
{
    /// <summary>
    /// BVEのテキストファイルを読み込んだ結果(全行を持つ。プレビュー・設定ファイル・書き換えの案内など、行を何度も見る用途)。
    /// 参照の解析のように先頭から1回読むだけなら、行を持たない BveText.OpenLines を使う。
    /// </summary>
    internal sealed class BveTextFile
    {
        public string[] Lines;
        /// <summary>実際に使った文字コード名(表示用)。</summary>
        public string EncodingName;
        /// <summary>ヘッダーの種類部分("Vehicle"、"Vehicle Sound"など)。ヘッダーが無ければnull。</summary>
        public string HeaderType;
        /// <summary>ヘッダーのバージョン("2.00"など)。</summary>
        public string HeaderVersion;
        /// <summary>1行目がヘッダー行かどうか(参照の解析では読み飛ばす)。</summary>
        public bool FirstLineIsHeader;
        /// <summary>BVE本体の形式("BveTs ～"のヘッダー)かどうか。</summary>
        public bool IsBveTs;
        /// <summary>ヘッダーの文字コード指定が、ファイルの実際の文字コードと違うときの警告文。合っていればnull。</summary>
        public string EncodingWarning;
        /// <summary>読むのに使った文字コード(書き戻すときに同じものを使う)。</summary>
        public Encoding Encoding;
        /// <summary>BOM 付きだったか。</summary>
        public bool HasBom;
        /// <summary>改行が CR+LF だったか(書き戻すときに同じものを使う)。</summary>
        public bool CrLf;
    }

    /// <summary>
    /// 行を1行ずつ読むテキストファイル(参照の解析用)。全行を持たないので、大きなファイルでもメモリが増えない。
    /// 文字コード・ヘッダーの判定は BveText.Read と同じ。Lines は1回だけ列挙できる。使い終わったら Dispose する。
    /// </summary>
    internal sealed class BveTextLines : IDisposable
    {
        public string EncodingName;
        public string HeaderType;
        public string HeaderVersion;
        public bool FirstLineIsHeader;
        public bool IsBveTs;
        public string EncodingWarning;
        public Encoding Encoding;
        public bool HasBom;

        internal Stream Stream;
        internal int Offset;
        internal CancellationToken Token;

        /// <summary>
        /// 行(1行目から)。改行は CR+LF・LF・CR のどれでも区切り、BveText.Read の Lines と同じ並びになる
        /// (最後が改行で終わるファイルでは、最後に空の行が1つ付く)。
        /// </summary>
        public IEnumerable<string> Lines
        {
            get
            {
                if (Stream == null) throw new ObjectDisposedException(nameof(BveTextLines));
                return BveText.SplitLines(Stream, Offset, Encoding, Token);
            }
        }

        /// <summary>
        /// 小さなファイル(メモリの上に読んであるもの)なら、本文全体を1つの文字列で返す(改行は「\n」にそろえ、
        /// 先頭の BOM の文字は外す。Lines を「\n」でつないだものと同じ)。大きなファイルはnull(Lines で1行ずつ読む)。
        /// </summary>
        public string WholeTextOrNull()
        {
            if (!(Stream is MemoryStream ms) || !ms.TryGetBuffer(out var seg)) return null;
            string text = Encoding.GetString(seg.Array, seg.Offset + Offset, seg.Count - Offset).Replace("\r\n", "\n").Replace('\r', '\n');
            return text.Length > 0 && text[0] == '﻿' ? text.Substring(1) : text;
        }

        public void Dispose()
        {
            Stream?.Dispose();
            Stream = null;
        }
    }

    /// <summary>
    /// BVEのテキストファイルの読み込み(文字コードの判定とヘッダーの解析)。
    /// 文字コードは、BOM → ヘッダー末尾の「:UTF-8」などの指定 → UTF-8として正しく読めるか →
    /// それ以外はShift_JIS、の順で決める。ヘッダーの指定(UTF-8・Shift_JIS)が中身と食い違うときは、
    /// 中身の文字コードで読み、EncodingWarning に警告文を入れる。
    /// </summary>
    internal static class BveText
    {
        // 例: "BveTs Vehicle Sound 3.00", "BveTs Scenario 2.00:UTF-8", "KTY Sound List 1.00 : shift_jis"
        // csvの表は "BveTs Vehicle Performance Table 1.00,,,,," のように後ろに「,」が続くことがある
        private static readonly Regex HeaderRegex = new Regex(
            @"^\s*(?<name>[A-Za-z][A-Za-z0-9 _\-]*?)\s+(?<ver>\d+\.\d+)\s*(:\s*(?<enc>[A-Za-z0-9_\-]+))?[\s,]*$",
            RegexOptions.Compiled);

        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

        /// <summary>
        /// ファイルを読む・中身を調べるときの1回分の大きさ。文字の配列(最大でこの2倍のバイト)が大きなオブジェクト用の
        /// 領域(85,000 バイト以上)に入らない大きさにする(小さなファイルを何千と読むとき、そこに置くと回収が重い)。
        /// </summary>
        private const int ChunkBytes = 32 * 1024;

        /// <summary>読む・調べる1回分の配列: ファイルの残りが小さければその大きさ(小さなファイルで大きな配列を作らない)。</summary>
        private static byte[] ChunkFor(Stream s, long from) => new byte[(int)Math.Max(1, Math.Min(ChunkBytes, s.Length - from))];

        /// <summary>この大きさまでのファイルは、まとめて読んでから調べる(ファイルを開いて読む回数を減らすため)。</summary>
        private const int SmallFileBytes = 1024 * 1024;

        public static BveTextFile Read(string path, int maxBytes = 4 * 1024 * 1024) => ReadCore(path, maxBytes, false);

        private static BveTextFile ReadCore(string path, int maxBytes, bool headerOnly)
        {
            byte[] bytes;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int len = (int)Math.Min(fs.Length, maxBytes);
                bytes = new byte[len];
                int read = 0;
                while (read < len)
                {
                    int n = fs.Read(bytes, read, len - read);
                    if (n <= 0) break;
                    read += n;
                }
                // 途中までしか読まなかったときは、末尾で切れたUTF-8の1文字を捨てる
                // (そのままだとUTF-8として読めずShift_JISと誤判定してしまう)
                if (len < fs.Length) bytes = TrimPartialUtf8(bytes);
            }
            if (headerOnly) IoStats.AddHeader(); else IoStats.AddText(bytes.Length);
            return Decode(bytes);
        }

        private static byte[] TrimPartialUtf8(byte[] bytes)
        {
            int len = bytes.Length;
            int i = len - 1;
            // 末尾の継続バイト(10xxxxxx)をさかのぼって、文字の先頭バイトを探す
            while (i >= 0 && len - i <= 4 && (bytes[i] & 0xC0) == 0x80) i--;
            if (i < 0 || bytes[i] < 0xC0) return bytes; // ASCIIで終わっている/UTF-8ではない
            int need = bytes[i] >= 0xF0 ? 4 : bytes[i] >= 0xE0 ? 3 : 2;
            if (i + need <= len) return bytes; // 最後の文字は欠けていない
            Array.Resize(ref bytes, i);
            return bytes;
        }

        public static BveTextFile Decode(byte[] bytes)
        {
            Detection d;
            using (var ms = new MemoryStream(bytes, false)) d = Detect(ms);
            string text = d.Encoding.GetString(bytes, d.Offset, bytes.Length - d.Offset);
            var result = new BveTextFile
            {
                Lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'),
                EncodingName = d.EncodingName,
                EncodingWarning = d.Warning,
                Encoding = d.Encoding,
                HasBom = d.Offset > 0,
                CrLf = HasCrLf(text),
            };
            if (result.Lines.Length > 0 && result.Lines[0].Length > 0 && result.Lines[0][0] == '﻿')
                result.Lines[0] = result.Lines[0].Substring(1);
            ApplyHeader(d.Header, out result.FirstLineIsHeader, out result.HeaderType, out result.HeaderVersion, out result.IsBveTs);
            return result;
        }

        /// <summary>
        /// 解析用に、行を1行ずつ読めるように開く(全行を持たない)。ファイル全体を読むが、メモリはファイルの大きさによらずほぼ一定。
        /// 文字コードの判定のために、Shift_JIS か UTF-8 かが分からないファイルは中身を1回なめる(文字列は作らない)。
        /// </summary>
        public static BveTextLines OpenLines(string path, CancellationToken token = default)
        {
            // 読むときは自前の配列に直接読むので、FileStream の中のバッファは使わない(大きさ1 = バッファなし)
            Stream s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.SequentialScan);
            try
            {
                // 小さなファイルは一度に読んでメモリの上で調べる(ファイルを2回読まないように)
                if (s.Length <= SmallFileBytes)
                {
                    var bytes = new byte[s.Length];
                    int read = 0;
                    while (read < bytes.Length)
                    {
                        int n = s.Read(bytes, read, bytes.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    s.Dispose();
                    s = new MemoryStream(bytes, 0, read, false, true); // 最後の true: 行に分けるとき中の配列を直接使う
                    IoStats.AddText(read);
                }
                else
                {
                    IoStats.AddText(0); // 読んだバイト数は、少しずつ読むところで数える
                }
                var d = Detect(s, token);
                var r = new BveTextLines
                {
                    EncodingName = d.EncodingName,
                    EncodingWarning = d.Warning,
                    Encoding = d.Encoding,
                    HasBom = d.Offset > 0,
                    Stream = s,
                    Offset = d.Offset,
                    Token = token,
                };
                ApplyHeader(d.Header, out r.FirstLineIsHeader, out r.HeaderType, out r.HeaderVersion, out r.IsBveTs);
                return r;
            }
            catch
            {
                s.Dispose();
                throw;
            }
        }

        private static void ApplyHeader(Match hm, out bool isHeader, out string type, out string version, out bool isBveTs)
        {
            isHeader = false; type = null; version = null; isBveTs = false;
            if (!hm.Success) return;
            isHeader = true;
            type = hm.Groups["name"].Value.Trim();
            version = hm.Groups["ver"].Value;
            // "BveTs Vehicle Sound" → "Vehicle Sound"。
            // BveTs以外のヘッダー(プラグイン独自形式など)はそのまま残す。
            if (type.StartsWith("BveTs ", StringComparison.OrdinalIgnoreCase))
            {
                type = type.Substring(6).Trim();
                isBveTs = true;
            }
        }

        /// <summary>文字コードの判定結果。</summary>
        private sealed class Detection
        {
            public Encoding Encoding;
            public string EncodingName;
            public string Warning;
            /// <summary>BOM の長さ(本文の始まり)。</summary>
            public int Offset;
            public Match Header;
        }

        /// <summary>
        /// 文字コードを決める(Read と OpenLines の共通)。中身を調べる必要があるときは、ストリームを
        /// 少しずつ読んで調べる(文字列は作らない)。終わったら位置はどこでもよい(読むときに戻す)。
        /// </summary>
        private static Detection Detect(Stream s, CancellationToken token = default)
        {
            var prefix = new byte[Math.Min(s.Length, 260)];
            s.Position = 0;
            int got = 0;
            while (got < prefix.Length)
            {
                int n = s.Read(prefix, got, prefix.Length - got);
                if (n <= 0) break;
                got += n;
            }
            if (got < prefix.Length) Array.Resize(ref prefix, got);

            var d = new Detection();
            Encoding enc = null;
            string encName = null;

            // 1. BOM
            if (prefix.Length >= 3 && prefix[0] == 0xEF && prefix[1] == 0xBB && prefix[2] == 0xBF)
            {
                enc = Encoding.UTF8; encName = "UTF-8 (BOM)"; d.Offset = 3;
            }
            else if (prefix.Length >= 2 && prefix[0] == 0xFF && prefix[1] == 0xFE)
            {
                enc = Encoding.Unicode; encName = "UTF-16LE (BOM)"; d.Offset = 2;
            }
            else if (prefix.Length >= 2 && prefix[0] == 0xFE && prefix[1] == 0xFF)
            {
                enc = Encoding.BigEndianUnicode; encName = "UTF-16BE (BOM)"; d.Offset = 2;
            }

            // 2. ヘッダーの文字コード指定(1行目はASCIIのはずなのでLatin1で仮読みして調べる)
            string firstLineRaw = ReadFirstLineAscii(prefix, d.Offset);
            var hm = HeaderRegex.Match(firstLineRaw);
            d.Header = hm;
            Encoding declared = null;
            string declaredName = null;
            if (hm.Success && hm.Groups["enc"].Success)
            {
                try
                {
                    declaredName = hm.Groups["enc"].Value;
                    declared = Encoding.GetEncoding(declaredName);
                }
                catch (ArgumentException)
                {
                    // 不明な文字コード名は無視して自動判定に回す
                    declared = null;
                }
            }

            // ヘッダーの指定と実際の文字コードが違うときは警告する(BVEでは文字化けし、日本語のファイル名も見つからなくなる)。
            // 調べるのは UTF-8 と Shift_JIS だけ(BVEのデータで使われるのはほぼこの2つで、ほかは確実に見分けられないため)。
            // BOM付きのファイルは BOM の文字コードで正しく読まれる(公式の内房線にも「BOM付きUTF-8でヘッダーは shift_jis」の
            // ファイルがあり、BVEで正しく表示される)ので警告しない。指定の違いは文字コードの表示にだけ書く。
            if (enc != null && declared != null && declared.CodePage != enc.CodePage)
                encName += $"。ヘッダーは {declaredName}";
            if (enc == null && declared != null && (declared.CodePage == 65001 || declared.CodePage == 932))
            {
                int actual = GuessUtf8OrSjis(s, d.Offset, token);
                if (actual != 0 && actual != declared.CodePage)
                {
                    string actualName = actual == 65001 ? "UTF-8" : "Shift_JIS";
                    d.Warning = $"文字コードの指定が実際と違います(ヘッダーは {declaredName}、ファイルは {actualName})";
                    // 中身は実際の文字コードで読む(プレビューやパスの解析で文字化けしないように)
                    enc = Encoding.GetEncoding(actual);
                    encName = actualName + $" (自動判定。ヘッダーは {declaredName})";
                }
            }
            if (enc == null && declared != null)
            {
                enc = declared;
                encName = declaredName + " (ヘッダー指定)";
            }
            if (enc == null)
            {
                // 3. UTF-8として正しく読めればUTF-8、ダメならShift_JIS
                var (ascii, utf8) = ScanUtf8(s, d.Offset, token);
                if (utf8)
                {
                    encName = ascii ? "ASCII" : "UTF-8 (自動判定)";
                    enc = new UTF8Encoding(false);
                }
                else
                {
                    enc = Encoding.GetEncoding(932);
                    encName = "Shift_JIS (自動判定)";
                }
            }
            d.Encoding = enc;
            d.EncodingName = encName;
            return d;
        }

        /// <summary>
        /// 本文(offset から最後まで)が ASCII だけか、UTF-8 として正しいかを、少しずつ読んで調べる(文字列は作らない)。
        /// </summary>
        private static (bool ascii, bool utf8) ScanUtf8(Stream s, int offset, CancellationToken token)
        {
            s.Position = offset;
            var dec = StrictUtf8.GetDecoder();
            var buf = ChunkFor(s, offset);
            // 検証は GetChars で行う(GetCharCount は、読む区切りをまたぐ文字の途中状態を持ち越さず、
            // 区切りの次のバイトを不正と誤判定するため)。文字そのものは捨てる
            var chars = new char[StrictUtf8.GetMaxCharCount(buf.Length)];
            bool ascii = true;
            try
            {
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    if (!(s is MemoryStream)) IoStats.AddBytes(n);
                    token.ThrowIfCancellationRequested();
                    if (ascii) for (int i = 0; i < n; i++) if (buf[i] >= 0x80) { ascii = false; break; }
                    if (!ascii) dec.GetChars(buf, 0, n, chars, 0, false); // 正しくなければ例外
                }
                dec.GetChars(buf, 0, 0, chars, 0, true); // 最後の文字が途中で切れていないか
                return (ascii, true);
            }
            catch (DecoderFallbackException)
            {
                return (false, false);
            }
        }

        /// <summary>本文が厳密な Shift_JIS として読めるか(少しずつ読んで調べる)。</summary>
        private static bool ScanSjis(Stream s, int offset, CancellationToken token)
        {
            s.Position = offset;
            var dec = StrictSjis.GetDecoder();
            var buf = ChunkFor(s, offset);
            var chars = new char[StrictSjis.GetMaxCharCount(buf.Length)];
            try
            {
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    if (!(s is MemoryStream)) IoStats.AddBytes(n);
                    token.ThrowIfCancellationRequested();
                    dec.GetChars(buf, 0, n, chars, 0, false); // ScanUtf8 と同じく GetChars で検証する
                }
                dec.GetChars(buf, 0, 0, chars, 0, true);
                return true;
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
        }

        /// <summary>
        /// ストリームの offset から、文字コード enc で1行ずつ返す。
        /// 「\r\n」「\r」「\n」をどれも1つの区切りとし、最後の区切りの後ろも1行として返す
        /// (「Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')」と同じ並び)。1行目の先頭の BOM の文字は外す。
        /// </summary>
        internal static IEnumerable<string> SplitLines(Stream s, int offset, Encoding enc, CancellationToken token)
        {
            // 小さなファイル(メモリの上に読んであるもの)は、全体を文字列にして分ける(Read と同じ方法。速い)
            if (s is MemoryStream ms && ms.TryGetBuffer(out var seg))
            {
                token.ThrowIfCancellationRequested();
                string text = enc.GetString(seg.Array, seg.Offset + offset, seg.Count - offset);
                var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                if (lines[0].Length > 0 && lines[0][0] == '﻿') lines[0] = lines[0].Substring(1);
                return lines;
            }
            return SplitLinesStreaming(s, offset, enc, token);
        }

        /// <summary>大きなファイル: 少しずつ読んで文字にし、改行までの範囲をまとめて1行にする(1文字ずつは足さない)。</summary>
        private static IEnumerable<string> SplitLinesStreaming(Stream s, int offset, Encoding enc, CancellationToken token)
        {
            s.Position = offset;
            var dec = enc.GetDecoder();
            var bytes = ChunkFor(s, offset);
            var chars = new char[enc.GetMaxCharCount(bytes.Length) + 2];
            var sb = new StringBuilder();   // 読む区切りをまたぐ行の、前の部分
            bool first = true, pendingCr = false;
            int lineCount = 0;
            while (true)
            {
                int n = s.Read(bytes, 0, bytes.Length);
                if (!(s is MemoryStream)) IoStats.AddBytes(n);
                int count = dec.GetChars(bytes, 0, n, chars, 0, n == 0);
                int i = 0;
                if (pendingCr && count > 0)
                {
                    pendingCr = false;
                    if (chars[0] == '\n') i = 1; // 「\r\n」が読む区切りをまたいだ
                }
                while (i < count)
                {
                    int j = i;
                    while (j < count && chars[j] != '\r' && chars[j] != '\n') j++;
                    if (j == count)
                    {
                        sb.Append(chars, i, count - i); // 改行が次の読み込みにある
                        break;
                    }
                    string line;
                    if (sb.Length == 0) line = new string(chars, i, j - i);
                    else { line = sb.Append(chars, i, j - i).ToString(); sb.Clear(); }
                    yield return FirstLine(line, ref first);
                    if ((++lineCount & 4095) == 0) token.ThrowIfCancellationRequested();
                    if (chars[j] == '\r')
                    {
                        if (j + 1 < count) { if (chars[j + 1] == '\n') j++; }
                        else pendingCr = true; // 次の読み込みの最初が「\n」なら一緒に区切る
                    }
                    i = j + 1;
                }
                if (n == 0) break;
            }
            string last = sb.ToString();
            yield return FirstLine(last, ref first);
        }

        /// <summary>1行目の先頭の BOM の文字を外す。</summary>
        private static string FirstLine(string line, ref bool first)
        {
            if (!first) return line;
            first = false;
            return line.Length > 0 && line[0] == '﻿' ? line.Substring(1) : line;
        }

        /// <summary>
        /// 先頭だけ読んでヘッダーを調べる(種類判定用、ファイル全体は読まない)。
        /// </summary>
        public static BveTextFile ReadHeaderOnly(string path, int maxBytes = 512)
        {
            try
            {
                return ReadCore(path, maxBytes, true);
            }
            catch (Exception)
            {
                // 読めないファイル(使用中・パスが長すぎる等)は「ヘッダー無し」として扱う
                return null;
            }
        }

        private static string ReadFirstLineAscii(byte[] bytes, int offset)
        {
            var sb = new StringBuilder();
            for (int i = offset; i < bytes.Length && i < offset + 256; i++)
            {
                byte b = bytes[i];
                if (b == '\r' || b == '\n') break;
                sb.Append(b < 0x80 ? (char)b : '?');
            }
            return sb.ToString();
        }

        /// <summary>改行が CR+LF か(改行が無いファイルも、Windows の標準の CR+LF とみなす)。</summary>
        private static bool HasCrLf(string text)
        {
            int lf = text.IndexOf('\n');
            return lf < 0 || (lf > 0 && text[lf - 1] == '\r');
        }

        private static readonly Encoding StrictSjis =
            Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

        /// <summary>
        /// 実際の文字コードを UTF-8(65001)か Shift_JIS(932)かで推定する。ASCII だけ(どちらでも同じ)や、
        /// どちらとしても読めないときは 0(判定しない)。
        /// </summary>
        private static int GuessUtf8OrSjis(Stream s, int offset, CancellationToken token)
        {
            var (ascii, utf8) = ScanUtf8(s, offset, token);
            if (ascii) return 0;
            if (utf8) return 65001;
            if (ScanSjis(s, offset, token)) return 932;
            return 0;
        }
    }
}
