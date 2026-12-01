using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace BveRefViewer
{
    /// <summary>画像ファイル(PNG・BMP・JPG・GIF)と Rgba の読み書き・縮小(System.Drawing を使う)。</summary>
    internal static class TextureImage
    {
        public static Rgba Load(string path)
        {
            using (var src = new Bitmap(path))
            {
                var img = new Rgba { W = src.Width, H = src.Height, Px = new byte[src.Width * src.Height * 4] };
                var bd = src.LockBits(new Rectangle(0, 0, src.Width, src.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                for (int y = 0; y < img.H; y++)
                    Marshal.Copy(bd.Scan0 + y * bd.Stride, img.Px, y * img.W * 4, img.W * 4);
                src.UnlockBits(bd);
                return img;
            }
        }

        private static Bitmap ToBitmap(Rgba img)
        {
            var bmp = new Bitmap(img.W, img.H, PixelFormat.Format32bppArgb);
            var bd = bmp.LockBits(new Rectangle(0, 0, img.W, img.H), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            for (int y = 0; y < img.H; y++) Marshal.Copy(img.Px, y * img.W * 4, bd.Scan0 + y * bd.Stride, img.W * 4);
            bmp.UnlockBits(bd);
            return bmp;
        }

        /// <summary>縮小・拡大(高品質のバイキュービック)。透明部分の縁が黒ずまないよう、乗算済みアルファで計算する。</summary>
        public static Rgba Resize(Rgba img, int nw, int nh)
        {
            if (nw == img.W && nh == img.H) return img;
            using (var src = ToBitmap(img))
            using (var dst = new Bitmap(nw, nh, PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(dst))
                using (var ia = new ImageAttributes())
                {
                    ia.SetWrapMode(WrapMode.TileFlipXY); // 端の画素が外側の黒と混ざらない
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(src, new Rectangle(0, 0, nw, nh), 0, 0, img.W, img.H, GraphicsUnit.Pixel, ia);
                }
                var r = new Rgba { W = nw, H = nh, Px = new byte[nw * nh * 4] };
                var bd = dst.LockBits(new Rectangle(0, 0, nw, nh), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                for (int y = 0; y < nh; y++) Marshal.Copy(bd.Scan0 + y * bd.Stride, r.Px, y * nw * 4, nw * 4);
                dst.UnlockBits(bd);
                return r;
            }
        }

        /// <summary>元と同じ形式(PNG・BMP・JPG)で保存する(縮小だけするとき)。</summary>
        public static void Save(Rgba img, string path, string format)
        {
            using (var bmp = ToBitmap(img))
            {
                var fmt = format == "JPG" ? ImageFormat.Jpeg : format == "BMP" ? ImageFormat.Bmp : ImageFormat.Png;
                bmp.Save(path, fmt);
            }
        }
    }
}
