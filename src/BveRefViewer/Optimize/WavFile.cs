using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BveRefViewer
{
    /// <summary>WAV(RIFF)の読み書きと、サンプリング周波数・ビット数・チャンネル数の変換。</summary>
    internal sealed class WavFile
    {
        public int Channels, SampleRate, Bits;
        public bool Float;
        public long DataBytes;
        /// <summary>音のデータ以外のチャンク(smpl のループ位置など)。書き出すときにそのまま残す。</summary>
        public readonly List<(string id, byte[] data)> OtherChunks = new List<(string, byte[])>();
        /// <summary>[チャンネル][サンプル] -1〜1。</summary>
        public float[][] Samples;
        public string Error;

        /// <summary>ヘッダーだけ読む(Samples は null のまま)。</summary>
        public static WavFile ReadHeader(string path) => ReadCore(path, false);
        public static WavFile ReadAll(string path) => ReadCore(path, true);

        private static WavFile ReadCore(string path, bool samples)
        {
            var w = new WavFile();
            try
            {
                using (var fs = File.OpenRead(path))
                using (var br = new BinaryReader(fs))
                {
                    if (fs.Length < 12 || Encoding.ASCII.GetString(br.ReadBytes(4)) != "RIFF") { w.Error = "RIFF ではない"; return w; }
                    br.ReadInt32();
                    if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "WAVE") { w.Error = "WAVE ではない"; return w; }
                    int fmtTag = 0, blockAlign = 0;
                    bool haveFmt = false;
                    while (fs.Position + 8 <= fs.Length)
                    {
                        string id = Encoding.ASCII.GetString(br.ReadBytes(4));
                        uint size = br.ReadUInt32();
                        long next = fs.Position + size + (size & 1);
                        if (id == "fmt ")
                        {
                            fmtTag = br.ReadUInt16();
                            w.Channels = br.ReadUInt16();
                            w.SampleRate = br.ReadInt32();
                            br.ReadInt32();
                            blockAlign = br.ReadUInt16();
                            w.Bits = br.ReadUInt16();
                            if (fmtTag == 0xFFFE && size >= 40)
                            {
                                br.ReadUInt16(); br.ReadUInt16(); br.ReadUInt32();
                                fmtTag = br.ReadUInt16(); // サブフォーマットの GUID の先頭
                            }
                            w.Float = fmtTag == 3;
                            haveFmt = true;
                        }
                        else if (id == "data")
                        {
                            long len = Math.Min(size, fs.Length - fs.Position);
                            w.DataBytes = len;
                            if (samples)
                            {
                                if (!haveFmt) { w.Error = "fmt が data より後ろ"; return w; }
                                if (fmtTag != 1 && fmtTag != 3) { w.Error = $"形式 {fmtTag} は未対応"; return w; }
                                w.Samples = Decode(br.ReadBytes((int)len), w.Channels, w.Bits, w.Float, blockAlign);
                            }
                        }
                        else if (samples)
                        {
                            w.OtherChunks.Add((id, br.ReadBytes((int)Math.Min(size, fs.Length - fs.Position))));
                        }
                        if (next > fs.Length) break;
                        fs.Position = next;
                    }
                    if (!haveFmt) w.Error = "fmt がない";
                }
            }
            catch (Exception ex) { w.Error = ex.Message; }
            return w;
        }

        private static float[][] Decode(byte[] d, int ch, int bits, bool isFloat, int blockAlign)
        {
            int bps = bits / 8;
            if (blockAlign <= 0) blockAlign = bps * ch;
            int n = d.Length / blockAlign;
            var s = new float[ch][];
            for (int c = 0; c < ch; c++) s[c] = new float[n];
            for (int i = 0; i < n; i++)
            {
                int o = i * blockAlign;
                for (int c = 0; c < ch; c++, o += bps)
                {
                    float v;
                    if (isFloat && bits == 32) v = BitConverter.ToSingle(d, o);
                    else if (isFloat && bits == 64) v = (float)BitConverter.ToDouble(d, o);
                    else if (bits == 8) v = (d[o] - 128) / 128f;
                    else if (bits == 16) v = BitConverter.ToInt16(d, o) / 32768f;
                    else if (bits == 24) v = ((d[o] | (d[o + 1] << 8) | ((sbyte)d[o + 2] << 16))) / 8388608f;
                    else v = BitConverter.ToInt32(d, o) / 2147483648f;
                    s[c][i] = v;
                }
            }
            return s;
        }

        /// <summary>16 ビット PCM で書き出す(TPDF ディザー付き)。smpl チャンクのループ位置は ratio 倍する。</summary>
        public void Write16(string path, double positionRatio)
        {
            int ch = Samples.Length, n = Samples[0].Length;
            var rnd = new Random(12345);
            var data = new byte[(long)n * ch * 2];
            int o = 0;
            for (int i = 0; i < n; i++)
                for (int c = 0; c < ch; c++)
                {
                    double dither = (rnd.NextDouble() - rnd.NextDouble()) / 32768.0;
                    double v = Samples[c][i] + dither;
                    int iv = (int)Math.Round(v * 32767.0);
                    if (iv > 32767) iv = 32767; else if (iv < -32768) iv = -32768;
                    data[o++] = (byte)iv; data[o++] = (byte)(iv >> 8);
                }
            using (var fs = File.Create(path))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(0);
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16);
                bw.Write((ushort)1); bw.Write((ushort)ch); bw.Write(SampleRate);
                bw.Write(SampleRate * ch * 2); bw.Write((ushort)(ch * 2)); bw.Write((ushort)16);
                foreach (var (id, payload) in OtherChunks)
                {
                    if (id == "fact") continue; // PCM には不要
                    byte[] p = id == "smpl" ? ScaleSmpl(payload, positionRatio) : payload;
                    bw.Write(Encoding.ASCII.GetBytes(id)); bw.Write(p.Length); bw.Write(p);
                    if ((p.Length & 1) != 0) bw.Write((byte)0);
                }
                bw.Write(Encoding.ASCII.GetBytes("data")); bw.Write(data.Length); bw.Write(data);
                if ((data.Length & 1) != 0) bw.Write((byte)0);
                long riff = fs.Length - 8;
                fs.Position = 4; bw.Write((int)riff);
            }
        }

        /// <summary>smpl チャンク(ループの開始・終了位置をサンプル数で持つ)を周波数の比に合わせて直す。</summary>
        private byte[] ScaleSmpl(byte[] p, double ratio)
        {
            var b = (byte[])p.Clone();
            if (b.Length < 36) return b;
            // サンプル周期(ナノ秒)
            BitConverter.GetBytes((uint)Math.Round(1e9 / SampleRate)).CopyTo(b, 8);
            int loops = BitConverter.ToInt32(b, 28);
            for (int i = 0; i < loops && 36 + i * 24 + 24 <= b.Length; i++)
            {
                int o = 36 + i * 24;
                uint st = BitConverter.ToUInt32(b, o + 8), en = BitConverter.ToUInt32(b, o + 12);
                BitConverter.GetBytes((uint)Math.Round(st * ratio)).CopyTo(b, o + 8);
                BitConverter.GetBytes((uint)Math.Round(en * ratio)).CopyTo(b, o + 12);
            }
            return b;
        }

        /// <summary>左右がほぼ同じ(差が -60dB 未満)ステレオか。</summary>
        public bool IsDualMono()
        {
            if (Samples.Length != 2) return false;
            double diff = 0, sig = 0;
            var l = Samples[0]; var r = Samples[1];
            for (int i = 0; i < l.Length; i++)
            {
                double d = l[i] - r[i];
                diff += d * d; sig += l[i] * l[i] + r[i] * r[i];
            }
            if (sig == 0) return true;
            return diff / (sig / 2) < 1e-6;
        }

        public void ToMono()
        {
            if (Samples.Length < 2) return;
            int n = Samples[0].Length;
            var m = new float[n];
            for (int i = 0; i < n; i++)
            {
                double s = 0;
                for (int c = 0; c < Samples.Length; c++) s += Samples[c][i];
                m[i] = (float)(s / Samples.Length);
            }
            Samples = new[] { m };
            Channels = 1;
        }

        /// <summary>
        /// 先頭と末尾がどちらも無音でない(ループして鳴らす音の可能性が高い)。
        /// このときは周波数を変えるときに端を折り返してつなぎ、ループのつなぎ目でプツッと鳴らないようにする。
        /// </summary>
        public bool LooksLooped()
        {
            foreach (var ch in Samples)
            {
                if (ch.Length < 2) return false;
                if (Math.Abs(ch[0]) > 1e-3f && Math.Abs(ch[ch.Length - 1]) > 1e-3f) return true;
            }
            return false;
        }

        /// <summary>窓付き sinc(カイザー窓、片側 32 タップ)で周波数を変える。circular なら端を折り返す(ループ音)。</summary>
        public void Resample(int newRate, bool circular)
        {
            if (newRate == SampleRate) return;
            double ratio = (double)newRate / SampleRate;
            double cutoff = Math.Min(1.0, ratio) * 0.95; // 元の周波数に対するナイキストの割合
            const int half = 32;
            const double beta = 8.6;
            double i0b = BesselI0(beta);
            // 小数位置ごとに係数を作ると重いので、1/512 刻みの表を引く
            const int phases = 512;
            var table = new float[phases + 1][];
            for (int p = 0; p <= phases; p++)
            {
                double frac = (double)p / phases;
                var t = new float[2 * half];
                double sum = 0;
                for (int k = -half + 1; k <= half; k++)
                {
                    double x = k - frac;
                    double sinc = x == 0 ? 1 : Math.Sin(Math.PI * x * cutoff) / (Math.PI * x * cutoff);
                    double wpos = x / half;
                    double win = Math.Abs(wpos) >= 1 ? 0 : BesselI0(beta * Math.Sqrt(1 - wpos * wpos)) / i0b;
                    double v = sinc * win * cutoff;
                    t[k + half - 1] = (float)v; sum += v;
                }
                for (int k = 0; k < t.Length; k++) t[k] = (float)(t[k] / sum); // 直流の利得を 1 に
                table[p] = t;
            }
            int n = Samples[0].Length;
            int m = (int)Math.Round(n * ratio);
            for (int c = 0; c < Samples.Length; c++)
            {
                var src = Samples[c];
                var dst = new float[m];
                for (int j = 0; j < m; j++)
                {
                    double pos = j / ratio;
                    int i0 = (int)Math.Floor(pos);
                    double frac = pos - i0;
                    var t = table[(int)Math.Round(frac * phases)];
                    double acc = 0;
                    for (int k = -half + 1; k <= half; k++)
                    {
                        int idx = i0 + k;
                        if (idx < 0 || idx >= n)
                        {
                            if (!circular) continue;
                            idx = ((idx % n) + n) % n;
                        }
                        acc += src[idx] * t[k + half - 1];
                    }
                    dst[j] = (float)acc;
                }
                Samples[c] = dst;
            }
            SampleRate = newRate;
        }

        private static double BesselI0(double x)
        {
            double sum = 1, term = 1, q = x * x / 4;
            for (int k = 1; k < 50; k++) { term *= q / (k * k); sum += term; if (term < 1e-12 * sum) break; }
            return sum;
        }
    }
}
