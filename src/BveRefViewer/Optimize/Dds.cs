using System;
using System.IO;

namespace BveRefViewer
{
    /// <summary>画素(BGRA、1 画素 4 バイト)。画像ファイルの読み書き・縮小は TextureImage(System.Drawing を使う)。</summary>
    internal sealed class Rgba
    {
        public int W, H;
        public byte[] Px; // B,G,R,A の順

        /// <summary>透明な画素があるか。binary は透明度が 0 か 255 付近だけ(DXT1 の 1 ビットの透明で足りる)。</summary>
        public void AlphaKind(out bool any, out bool binary)
        {
            any = false; binary = true;
            for (int i = 3; i < Px.Length; i += 4)
            {
                byte a = Px[i];
                if (a < 250) any = true;
                if (a > 8 && a < 247) { binary = false; any = true; return; }
            }
        }

        /// <summary>縦横を半分にした縮小版(ミップマップ用。2×2 の平均。色は透明度で重み付け)。</summary>
        public Rgba Half()
        {
            int nw = Math.Max(1, W / 2), nh = Math.Max(1, H / 2);
            var r = new Rgba { W = nw, H = nh, Px = new byte[nw * nh * 4] };
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                {
                    double b = 0, g = 0, rr = 0, a = 0, cnt = 0, wsum = 0;
                    for (int dy = 0; dy < 2; dy++)
                        for (int dx = 0; dx < 2; dx++)
                        {
                            int sx = Math.Min(W - 1, x * 2 + dx), sy = Math.Min(H - 1, y * 2 + dy);
                            int o = (sy * W + sx) * 4;
                            double al = Px[o + 3] / 255.0 + 1e-4;
                            b += Px[o] * al; g += Px[o + 1] * al; rr += Px[o + 2] * al; wsum += al;
                            a += Px[o + 3]; cnt++;
                        }
                    int d = (y * nw + x) * 4;
                    r.Px[d] = (byte)Math.Round(b / wsum); r.Px[d + 1] = (byte)Math.Round(g / wsum);
                    r.Px[d + 2] = (byte)Math.Round(rr / wsum); r.Px[d + 3] = (byte)Math.Round(a / cnt);
                }
            return r;
        }
    }

    /// <summary>DXT1(BC1)・DXT5(BC3)の DDS を書く。ミップマップ付き。</summary>
    internal static class DdsWriter
    {
        public enum Kind { Dxt1, Dxt1Alpha, Dxt5 }

        public static long Write(string path, Rgba top, Kind kind, bool mips)
        {
            var levels = new System.Collections.Generic.List<Rgba> { top };
            if (mips) while (levels[levels.Count - 1].W > 1 || levels[levels.Count - 1].H > 1) levels.Add(levels[levels.Count - 1].Half());
            using (var fs = File.Create(path))
            using (var bw = new BinaryWriter(fs))
            {
                int blockBytes = kind == Kind.Dxt5 ? 16 : 8;
                bw.Write(0x20534444u); // "DDS "
                bw.Write(124);
                uint flags = 0x1 | 0x2 | 0x4 | 0x1000 | 0x80000; // CAPS|HEIGHT|WIDTH|PIXELFORMAT|LINEARSIZE
                if (levels.Count > 1) flags |= 0x20000;            // MIPMAPCOUNT
                bw.Write(flags);
                bw.Write(top.H); bw.Write(top.W);
                bw.Write(Math.Max(1, (top.W + 3) / 4) * Math.Max(1, (top.H + 3) / 4) * blockBytes);
                bw.Write(0); bw.Write(levels.Count);
                for (int i = 0; i < 11; i++) bw.Write(0);
                bw.Write(32); bw.Write(0x4u); // DDPF_FOURCC
                bw.Write(kind == Kind.Dxt5 ? 0x35545844u : 0x31545844u); // "DXT5" / "DXT1"
                for (int i = 0; i < 5; i++) bw.Write(0);
                uint caps = 0x1000; if (levels.Count > 1) caps |= 0x8 | 0x400000; // TEXTURE | COMPLEX | MIPMAP
                bw.Write(caps); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
                var blk = new byte[16 * 4];
                foreach (var lv in levels)
                {
                    for (int by = 0; by < lv.H; by += 4)
                        for (int bx = 0; bx < lv.W; bx += 4)
                        {
                            for (int y = 0; y < 4; y++)
                                for (int x = 0; x < 4; x++)
                                {
                                    int sx = Math.Min(lv.W - 1, bx + x), sy = Math.Min(lv.H - 1, by + y);
                                    Buffer.BlockCopy(lv.Px, (sy * lv.W + sx) * 4, blk, (y * 4 + x) * 4, 4);
                                }
                            if (kind == Kind.Dxt5) { WriteAlphaBlock(bw, blk); WriteColorBlock(bw, blk, false, true); }
                            else WriteColorBlock(bw, blk, kind == Kind.Dxt1Alpha, false);
                        }
                }
                return fs.Length;
            }
        }

        private static void WriteAlphaBlock(BinaryWriter bw, byte[] blk)
        {
            int amin = 255, amax = 0;
            for (int i = 0; i < 16; i++) { int a = blk[i * 4 + 3]; if (a < amin) amin = a; if (a > amax) amax = a; }
            bw.Write((byte)amax); bw.Write((byte)amin);
            ulong bits = 0;
            if (amax > amin)
            {
                var pal = new int[8];
                pal[0] = amax; pal[1] = amin;
                for (int i = 1; i < 7; i++) pal[i + 1] = ((7 - i) * amax + i * amin) / 7;
                for (int i = 0; i < 16; i++)
                {
                    int a = blk[i * 4 + 3], best = 0, bd = int.MaxValue;
                    for (int k = 0; k < 8; k++) { int d = Math.Abs(pal[k] - a); if (d < bd) { bd = d; best = k; } }
                    bits |= (ulong)best << (3 * i);
                }
            }
            for (int i = 0; i < 6; i++) bw.Write((byte)(bits >> (8 * i)));
        }

        private static ushort To565(double r, double g, double b)
        {
            int ri = Clamp((int)Math.Round(r * 31 / 255.0), 31), gi = Clamp((int)Math.Round(g * 63 / 255.0), 63), bi = Clamp((int)Math.Round(b * 31 / 255.0), 31);
            return (ushort)((ri << 11) | (gi << 5) | bi);
        }
        private static int Clamp(int v, int max) => v < 0 ? 0 : v > max ? max : v;
        private static void From565(ushort c, out int r, out int g, out int b)
        {
            r = (c >> 11) & 31; g = (c >> 5) & 63; b = c & 31;
            r = (r << 3) | (r >> 2); g = (g << 2) | (g >> 4); b = (b << 3) | (b >> 2);
        }

        /// <summary>
        /// 色のブロック。主成分の向きに並べた両端を代表色にし、最小二乗で 1 回だけ詰める。
        /// punchAlpha なら透明な画素(α&lt;128)を 3 色モードの「透明」にする(DXT1 の 1 ビットの透明)。
        /// </summary>
        private static void WriteColorBlock(BinaryWriter bw, byte[] blk, bool punchAlpha, bool forceFour)
        {
            var opaque = new bool[16];
            int nOp = 0;
            double mr = 0, mg = 0, mb = 0;
            for (int i = 0; i < 16; i++)
            {
                opaque[i] = !punchAlpha || blk[i * 4 + 3] >= 128;
                if (!opaque[i]) continue;
                nOp++; mb += blk[i * 4]; mg += blk[i * 4 + 1]; mr += blk[i * 4 + 2];
            }
            bool hasTransparent = nOp < 16;
            if (nOp == 0)
            {
                bw.Write((ushort)0); bw.Write((ushort)0xFFFF); bw.Write(0xFFFFFFFFu); // すべて透明
                return;
            }
            mr /= nOp; mg /= nOp; mb /= nOp;
            // 共分散 → べき乗法で主成分
            double crr = 0, cgg = 0, cbb = 0, crg = 0, crb = 0, cgb = 0;
            for (int i = 0; i < 16; i++)
            {
                if (!opaque[i]) continue;
                double r = blk[i * 4 + 2] - mr, g = blk[i * 4 + 1] - mg, b = blk[i * 4] - mb;
                crr += r * r; cgg += g * g; cbb += b * b; crg += r * g; crb += r * b; cgb += g * b;
            }
            double vr = 1, vg = 1, vb = 1;
            for (int it = 0; it < 8; it++)
            {
                double nr = crr * vr + crg * vg + crb * vb, ng = crg * vr + cgg * vg + cgb * vb, nb = crb * vr + cgb * vg + cbb * vb;
                double len = Math.Sqrt(nr * nr + ng * ng + nb * nb);
                if (len < 1e-9) { vr = vg = vb = 0; break; }
                vr = nr / len; vg = ng / len; vb = nb / len;
            }
            double tmin = double.MaxValue, tmax = double.MinValue;
            for (int i = 0; i < 16; i++)
            {
                if (!opaque[i]) continue;
                double t = (blk[i * 4 + 2] - mr) * vr + (blk[i * 4 + 1] - mg) * vg + (blk[i * 4] - mb) * vb;
                if (t < tmin) tmin = t; if (t > tmax) tmax = t;
            }
            ushort c0 = To565(mr + vr * tmax, mg + vg * tmax, mb + vb * tmax);
            ushort c1 = To565(mr + vr * tmin, mg + vg * tmin, mb + vb * tmin);
            bool three = hasTransparent; // 透明があれば 3 色モード(c0 <= c1)
            uint idx = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                if (three) { if (c0 > c1) { var t = c0; c0 = c1; c1 = t; } }
                else
                {
                    if (c0 < c1) { var t = c0; c0 = c1; c1 = t; }
                    if (c0 == c1) { if (c1 > 0) c1--; else c0++; }
                }
                From565(c0, out int r0, out int g0, out int b0);
                From565(c1, out int r1, out int g1, out int b1);
                var pr = new int[4]; var pg = new int[4]; var pb = new int[4];
                pr[0] = r0; pg[0] = g0; pb[0] = b0; pr[1] = r1; pg[1] = g1; pb[1] = b1;
                int nPal;
                double[] wts;
                if (three)
                {
                    pr[2] = (r0 + r1) / 2; pg[2] = (g0 + g1) / 2; pb[2] = (b0 + b1) / 2; nPal = 3;
                    wts = new[] { 1.0, 0.0, 0.5 };
                }
                else
                {
                    pr[2] = (2 * r0 + r1) / 3; pg[2] = (2 * g0 + g1) / 3; pb[2] = (2 * b0 + b1) / 3;
                    pr[3] = (r0 + 2 * r1) / 3; pg[3] = (g0 + 2 * g1) / 3; pb[3] = (b0 + 2 * b1) / 3; nPal = 4;
                    wts = new[] { 1.0, 0.0, 2.0 / 3, 1.0 / 3 };
                }
                idx = 0;
                var sel = new int[16];
                for (int i = 0; i < 16; i++)
                {
                    int best;
                    if (!opaque[i]) best = 3;
                    else
                    {
                        best = 0; int bd = int.MaxValue;
                        for (int k = 0; k < nPal; k++)
                        {
                            int dr = pr[k] - blk[i * 4 + 2], dg = pg[k] - blk[i * 4 + 1], db = pb[k] - blk[i * 4];
                            int d = dr * dr * 3 + dg * dg * 4 + db * db * 2;
                            if (d < bd) { bd = d; best = k; }
                        }
                    }
                    sel[i] = best;
                    idx |= (uint)best << (2 * i);
                }
                if (pass == 1) break;
                // 最小二乗で両端の色を詰め直す: 色 = w*c0 + (1-w)*c1
                double aa = 0, bb = 0, ab = 0;
                double ar = 0, ag = 0, abl = 0, br = 0, bg = 0, bbl = 0;
                for (int i = 0; i < 16; i++)
                {
                    if (!opaque[i]) continue;
                    double w = wts[sel[i]], u = 1 - w;
                    aa += w * w; bb += u * u; ab += w * u;
                    double r = blk[i * 4 + 2], g = blk[i * 4 + 1], b = blk[i * 4];
                    ar += w * r; ag += w * g; abl += w * b; br += u * r; bg += u * g; bbl += u * b;
                }
                double det = aa * bb - ab * ab;
                if (Math.Abs(det) < 1e-6) break;
                double inv = 1 / det;
                c0 = To565((ar * bb - br * ab) * inv, (ag * bb - bg * ab) * inv, (abl * bb - bbl * ab) * inv);
                c1 = To565((br * aa - ar * ab) * inv, (bg * aa - ag * ab) * inv, (bbl * aa - abl * ab) * inv);
            }
            bw.Write(c0); bw.Write(c1); bw.Write(idx);
        }
    }

    /// <summary>DXT1 / DXT5 の DDS を読み戻す(確かめ用。BVE が読むときと同じ結果になるとは限らない)。</summary>
    internal static class DdsReader
    {
        /// <summary>DXT1 / DXT5 の DDS の最上段を BGRA に戻す。</summary>
        public static Rgba Decode(string path) => Decode(File.ReadAllBytes(path));

        public static Rgba Decode(byte[] b)
        {
            int h = BitConverter.ToInt32(b, 12), w = BitConverter.ToInt32(b, 16);
            string four = System.Text.Encoding.ASCII.GetString(b, 84, 4);
            bool dxt5 = four == "DXT5";
            var img = new Rgba { W = w, H = h, Px = new byte[w * h * 4] };
            int o = 128;
            for (int by = 0; by < h; by += 4)
                for (int bx = 0; bx < w; bx += 4)
                {
                    var alpha = new int[16];
                    for (int i = 0; i < 16; i++) alpha[i] = 255;
                    if (dxt5)
                    {
                        int a0 = b[o], a1 = b[o + 1];
                        ulong bits = 0;
                        for (int i = 0; i < 6; i++) bits |= (ulong)b[o + 2 + i] << (8 * i);
                        var pal = new int[8]; pal[0] = a0; pal[1] = a1;
                        if (a0 > a1) for (int i = 1; i < 7; i++) pal[i + 1] = ((7 - i) * a0 + i * a1) / 7;
                        else { for (int i = 1; i < 5; i++) pal[i + 1] = ((5 - i) * a0 + i * a1) / 5; pal[6] = 0; pal[7] = 255; }
                        for (int i = 0; i < 16; i++) alpha[i] = pal[(int)((bits >> (3 * i)) & 7)];
                        o += 8;
                    }
                    ushort c0 = BitConverter.ToUInt16(b, o), c1 = BitConverter.ToUInt16(b, o + 2);
                    uint idx = BitConverter.ToUInt32(b, o + 4);
                    o += 8;
                    var cr = new int[4]; var cg = new int[4]; var cb = new int[4]; var ca = new[] { 255, 255, 255, 255 };
                    Unpack(c0, out cr[0], out cg[0], out cb[0]); Unpack(c1, out cr[1], out cg[1], out cb[1]);
                    if (c0 > c1 || dxt5)
                    {
                        cr[2] = (2 * cr[0] + cr[1]) / 3; cg[2] = (2 * cg[0] + cg[1]) / 3; cb[2] = (2 * cb[0] + cb[1]) / 3;
                        cr[3] = (cr[0] + 2 * cr[1]) / 3; cg[3] = (cg[0] + 2 * cg[1]) / 3; cb[3] = (cb[0] + 2 * cb[1]) / 3;
                    }
                    else
                    {
                        cr[2] = (cr[0] + cr[1]) / 2; cg[2] = (cg[0] + cg[1]) / 2; cb[2] = (cb[0] + cb[1]) / 2;
                        cr[3] = cg[3] = cb[3] = 0; ca[3] = 0;
                    }
                    for (int y = 0; y < 4; y++)
                        for (int x = 0; x < 4; x++)
                        {
                            int px = bx + x, py = by + y;
                            if (px >= w || py >= h) continue;
                            int k = (int)((idx >> (2 * (y * 4 + x))) & 3);
                            int d = (py * w + px) * 4;
                            img.Px[d] = (byte)cb[k]; img.Px[d + 1] = (byte)cg[k]; img.Px[d + 2] = (byte)cr[k];
                            img.Px[d + 3] = (byte)(dxt5 ? alpha[y * 4 + x] : ca[k]);
                        }
                }
            return img;
        }

        private static void Unpack(ushort c, out int r, out int g, out int b)
        {
            r = (c >> 11) & 31; g = (c >> 5) & 63; b = c & 31;
            r = (r << 3) | (r >> 2); g = (g << 2) | (g >> 4); b = (b << 3) | (b >> 2);
        }

        /// <summary>色の PSNR(透明な画素は除く)と透明度の PSNR。</summary>
        public static void Psnr(Rgba a, Rgba b, out double color, out double alpha)
        {
            double se = 0, sa = 0; long n = 0, na = 0;
            for (int i = 0; i < a.Px.Length; i += 4)
            {
                int aa = a.Px[i + 3];
                double da = aa - b.Px[i + 3]; sa += da * da; na++;
                if (aa < 128) continue;
                for (int c = 0; c < 3; c++) { double d = a.Px[i + c] - b.Px[i + c]; se += d * d; }
                n += 3;
            }
            color = n == 0 ? 99 : se == 0 ? 99 : 10 * Math.Log10(255.0 * 255 / (se / n));
            alpha = sa == 0 ? 99 : 10 * Math.Log10(255.0 * 255 / (sa / na));
        }

    }
}
