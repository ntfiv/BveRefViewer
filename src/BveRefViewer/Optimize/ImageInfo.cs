using System;
using System.IO;
using System.Text;

namespace BveRefViewer
{
    /// <summary>画像ファイルの大きさと形式(ファイルの先頭だけを読んで調べる。画素は読まない)。</summary>
    internal sealed class ImageInfo
    {
        public string Format;      // "PNG" "BMP" "JPG" "DDS-DXT1" など
        public int Width, Height;
        public int MipLevels = 1;  // DDS のときファイルに入っている段数
        public bool Compressed;    // DXT など(画素あたりのバイト数が小さい)
        public double BytesPerPixel = 4;
        public string Error;

        public static ImageInfo Read(string path)
        {
            var info = new ImageInfo();
            try
            {
                byte[] h = new byte[256];
                int n;
                using (var fs = File.OpenRead(path)) n = fs.Read(h, 0, h.Length);
                if (n >= 24 && h[0] == 0x89 && h[1] == 'P' && h[2] == 'N' && h[3] == 'G')
                {
                    info.Format = "PNG";
                    info.Width = BE32(h, 16); info.Height = BE32(h, 20);
                }
                else if (n >= 26 && h[0] == 'B' && h[1] == 'M')
                {
                    info.Format = "BMP";
                    info.Width = BitConverter.ToInt32(h, 18); info.Height = Math.Abs(BitConverter.ToInt32(h, 22));
                }
                else if (n >= 128 && h[0] == 'D' && h[1] == 'D' && h[2] == 'S' && h[3] == ' ')
                {
                    info.Height = BitConverter.ToInt32(h, 12); info.Width = BitConverter.ToInt32(h, 16);
                    int mips = BitConverter.ToInt32(h, 28);
                    info.MipLevels = Math.Max(1, mips);
                    string four = Encoding.ASCII.GetString(h, 84, 4);
                    uint pfFlags = BitConverter.ToUInt32(h, 80);
                    if ((pfFlags & 4) != 0)
                    {
                        info.Format = "DDS-" + four.TrimEnd('\0');
                        info.Compressed = true;
                        info.BytesPerPixel = four == "DXT1" ? 0.5 : 1.0;
                    }
                    else
                    {
                        int bits = BitConverter.ToInt32(h, 88);
                        info.Format = "DDS-RGB" + bits;
                        info.BytesPerPixel = Math.Max(1, bits / 8);
                    }
                }
                else if (n >= 4 && h[0] == 0xFF && h[1] == 0xD8)
                {
                    info.Format = "JPG";
                    ReadJpegSize(path, info);
                }
                else if (n >= 10 && h[0] == 'G' && h[1] == 'I' && h[2] == 'F')
                {
                    info.Format = "GIF";
                    info.Width = BitConverter.ToUInt16(h, 6); info.Height = BitConverter.ToUInt16(h, 8);
                }
                else if (Path.GetExtension(path).Equals(".tga", StringComparison.OrdinalIgnoreCase) && n >= 18)
                {
                    info.Format = "TGA";
                    info.Width = BitConverter.ToUInt16(h, 12); info.Height = BitConverter.ToUInt16(h, 14);
                }
                else info.Error = "画像の形式が分かりません";
            }
            catch (Exception ex) { info.Error = ex.Message; }
            return info;
        }

        private static int BE32(byte[] b, int o) => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];

        private static void ReadJpegSize(string path, ImageInfo info)
        {
            using (var fs = File.OpenRead(path))
            using (var br = new BinaryReader(fs))
            {
                fs.Position = 2;
                while (fs.Position < fs.Length - 8)
                {
                    if (br.ReadByte() != 0xFF) continue;
                    byte marker = br.ReadByte();
                    while (marker == 0xFF) marker = br.ReadByte();
                    if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
                    int len = (br.ReadByte() << 8) | br.ReadByte();
                    if (marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC)
                    {
                        br.ReadByte();
                        info.Height = (br.ReadByte() << 8) | br.ReadByte();
                        info.Width = (br.ReadByte() << 8) | br.ReadByte();
                        return;
                    }
                    fs.Position += len - 2;
                }
            }
        }

        public static bool IsPow2(int v) => v > 0 && (v & (v - 1)) == 0;
        public static int CeilPow2(int v) { int p = 1; while (p < v) p <<= 1; return p; }

        /// <summary>
        /// 読み込んだあとのメモリーの見積もり(バイト)。DDS 以外は 32 ビット(4 バイト/画素)に展開され、
        /// 縮小版(ミップマップ)が作られる(+1/3)とみなす。padPow2 なら縦横を 2 のべき乗に切り上げて計算する
        /// (D3DX の既定の読み込みではそうなる。BVE がどう読むかは未確認なので両方出す)。
        /// </summary>
        public long EstimateBytes(bool padPow2)
        {
            if (Width <= 0 || Height <= 0) return 0;
            long w = Width, h = Height;
            if (padPow2 && !Compressed) { w = CeilPow2(Width); h = CeilPow2(Height); }
            double baseBytes = w * h * BytesPerPixel;
            bool mips = !Compressed || MipLevels > 1;
            return (long)(mips ? baseBytes * 4 / 3 : baseBytes);
        }
    }
}
