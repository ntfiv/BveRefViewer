using System;

namespace BveRefViewer
{
    /// <summary>
    /// BVE6 のメモリー(プライベートメモリー)の見積もりの係数。tools\MemProbe で BVE6 を外から測って決めた(2026-12-01、tools\MemProbe\RESULTS.md)。
    /// 1 つだけを変えた試しのデータを読ませ、増えた量を 1 個あたりに割ったもの。
    ///
    /// ストラクチャー(.x とそのテクスチャ)は 2 段で数える。
    /// - 読み込む分: ストラクチャーリストに書いた .x はすべて(置いても置かなくても)読み込まれる。
    /// - 始まりの近くに置いた分: 始まりの位置から NearStartAhead までに置いた .x は、さらに増える。遠くに置いたものは、書くだけと同じだった。
    /// テクスチャは、マテリアルの枠ごとに読み込まれる(同じ画像を 4 つのマテリアルで使えば 4 枚分。.x が違っても同じ)。
    /// </summary>
    internal static class MemoryModel
    {
        // ---- 読み込む分(ストラクチャーリストに書いた .x すべて) ----
        /// <summary>.x 1 個あたりの固定分(実測 14 KB)。</summary>
        public const double BytesPerModel = 14 * 1024;
        /// <summary>画像のあるマテリアルの枠 1 つあたり(画素の分を除く。実測 31 KB。画像の無い枠はほぼ 0)。</summary>
        public const double BytesPerTexturedMaterial = 31 * 1024;
        /// <summary>頂点 1 つあたり(実測 177 B)。</summary>
        public const double BytesPerVertex = 177;
        /// <summary>テクスチャの画素: 「形式のバイト数 × 4/3(ミップマップ)」の何倍か(DDS。実測 1.56)。</summary>
        public const double DdsTextureFactor = 1.55;
        /// <summary>同じく PNG・BMP など(32 ビットに広げたものの何倍か。実測 1.10)。</summary>
        public const double OtherTextureFactor = 1.1;

        // ---- 始まりの近くに置いたときに増える分 ----
        /// <summary>
        /// 始まりの位置(最初の駅)から先、何 m までに置いたものが増えるか(実測 約 1.7 km)。
        /// 測った BVE の描画距離の設定は 1,600 m で、ほぼ同じ長さ。描画距離の設定(とマップの DrawDistance)で変わると考えられる(確かめていない)。
        /// </summary>
        public const double NearStartAhead = 1700;
        /// <summary>始まりの位置より手前は何 m まで数えるか(測っていない。ホームの長さ程度とした)。</summary>
        public const double NearStartBehind = 200;
        public const double NearExtraBytesPerModel = 9 * 1024;
        public const double NearExtraBytesPerTexturedMaterial = 24 * 1024;
        public const double NearExtraBytesPerVertex = 42;
        public const double NearExtraDdsTextureFactor = 0.5;
        public const double NearExtraOtherTextureFactor = 1.0;

        /// <summary>ストラクチャー以外の画像(パネル・背景など)の倍率(実測は置いたストラクチャーと同じ約 2 倍)。</summary>
        public const double OtherImageFactor = 2.0;

        /// <summary>WAV: 音のデータの大きさの何倍か(実測 1.0〜1.1)。</summary>
        public const double WavFactor = 1.0;
        /// <summary>マップの文 1 つあたり(実測 190〜330 B)。</summary>
        public const double BytesPerStatement = 300;
        /// <summary>ストラクチャーを置く文 1 つあたり(文の分を除く。実測 700 B から文の分を引いたもの)。</summary>
        public const double BytesPerPut = 400;
        /// <summary>
        /// Repeater で置かれる 1 つあたり(実測 150 B。100 万個で +155 MB。始まりから遠くに置いても同じだけ使う)。
        /// 終わりの無い Repeater は、最後の駅まで置かれるとみなす(ListTrim)。
        /// </summary>
        public const double BytesPerRepeaterPlacement = 150;
        /// <summary>3D サウンドを置く文 1 つあたり(文の分を除く。実測 1.0 KB)。</summary>
        public const double BytesPerSound3DPut = 700;

        /// <summary>画像 1 枚を「形式のバイト数 × 4/3」で。DDS 以外は 2 のべき乗の大きさに広げて数える(1000×1000 は 1024×1024 として使っていた)。</summary>
        public static double RawImageBytes(ImageInfo img)
        {
            if (img == null || img.Width <= 0 || img.Height <= 0) return 0;
            long w = img.Width, h = img.Height;
            if (!img.Compressed) { w = CeilPow2(w); h = CeilPow2(h); }
            return w * h * img.BytesPerPixel * 4.0 / 3;
        }

        /// <summary>ストラクチャーのテクスチャ 1 枠分(nearStart: 始まりの近くに置いた .x のもの)。</summary>
        public static long Texture(ImageInfo img, bool nearStart)
        {
            double raw = RawImageBytes(img);
            bool dds = img != null && img.Compressed;
            double f = dds ? DdsTextureFactor : OtherTextureFactor;
            if (nearStart) f += dds ? NearExtraDdsTextureFactor : NearExtraOtherTextureFactor;
            return (long)(raw * f);
        }

        /// <summary>ストラクチャー以外の画像 1 枚(パネル・背景など)。</summary>
        public static long Image(ImageInfo img) => (long)(RawImageBytes(img) * OtherImageFactor);

        /// <summary>.x 1 個(固定分+画像のあるマテリアルの枠+頂点。画素はテクスチャの側で数える)。</summary>
        public static long Mesh(long vertices, long texturedMaterials, bool nearStart)
        {
            double b = BytesPerModel + texturedMaterials * BytesPerTexturedMaterial + vertices * BytesPerVertex;
            if (nearStart) b += NearExtraBytesPerModel + texturedMaterials * NearExtraBytesPerTexturedMaterial + vertices * NearExtraBytesPerVertex;
            return (long)b;
        }

        public static long Wav(long dataBytes) => (long)(dataBytes * WavFactor);

        public static long Map(long statements, long puts, long repeaterPlacements, long sound3DPuts) =>
            (long)(statements * BytesPerStatement + puts * BytesPerPut + repeaterPlacements * BytesPerRepeaterPlacement + sound3DPuts * BytesPerSound3DPut);

        private static long CeilPow2(long v) { long p = 1; while (p < v) p *= 2; return p; }
    }
}
