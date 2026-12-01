using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// BVE6 のメモリーの見積もり(MemoryModel)。係数は tools\MemProbe の実測(RESULTS.md)。
    /// 試しのデータで測った値(.x 1 個あたり。画像 1 枚を 1 つのマテリアルで使う板)に近いことを確かめる。
    /// </summary>
    public class MemoryModelTests
    {
        private static ImageInfo Img(int w, int h, double bpp = 4, bool compressed = false) =>
            new ImageInfo { Width = w, Height = h, BytesPerPixel = bpp, Compressed = compressed };

        /// <summary>板 1 枚(頂点 4・画像のある枠 1)の .x と、その画像。</summary>
        private static double Board(ImageInfo img, bool nearStart) =>
            MemoryModel.Mesh(4, 1, nearStart) + MemoryModel.Texture(img, nearStart);

        [Fact]
        public void Png512_NearStart()
        {
            // 実測: 512² PNG の板 32 枚を始まりの近くに置くと +86.4 MB(1 枚 2.7 MB)
            Assert.InRange(Board(Img(512, 512), true) / 1048576.0, 2.5, 3.0);
        }

        [Fact]
        public void Png512_ListedOnly()
        {
            // 実測: リストに書くだけなら +44.6 MB(1 枚 1.39 MB)
            Assert.InRange(Board(Img(512, 512), false) / 1048576.0, 1.25, 1.55);
        }

        [Fact]
        public void Png128_NearStart_ListedOnly()
        {
            // 実測(5 回目): 128² PNG の板 1,000 個。始まりの近く 305 KB、書くだけ・遠く 146 KB
            Assert.InRange(Board(Img(128, 128), true) / 1024.0, 230, 320);
            Assert.InRange(Board(Img(128, 128), false) / 1024.0, 130, 160);
        }

        [Fact]
        public void NonPowerOfTwo_IsCountedAsNextPowerOfTwo()
        {
            // 1000x1000 は 1024x1024 と同じだけ使っていた
            Assert.Equal(MemoryModel.Texture(Img(1024, 1024), true), MemoryModel.Texture(Img(1000, 1000), true));
        }

        [Fact]
        public void Dds_NearStart()
        {
            // 実測: DXT1 1024² の板 32 枚 +45.1 MB(1 枚 1.41 MB)、DXT5 512² 32 枚 +23.2 MB(1 枚 0.73 MB)
            Assert.InRange(Board(Img(1024, 1024, 0.5, true), true) / 1048576.0, 1.25, 1.6);
            Assert.InRange(Board(Img(512, 512, 1, true), true) / 1048576.0, 0.6, 0.85);
        }

        [Fact]
        public void TexturedMaterials_AreCountedPerSlot()
        {
            // 実測(4 回目): マテリアル 4 つ(4 つとも同じ 16² の画像)の .x 1,000 個を書くだけで 1 個 137 KB、
            // 画像の無いマテリアル 4 つなら 17 KB
            var tiny = Img(16, 16, 0.5, true);
            double four = MemoryModel.Mesh(16, 4, false) + 4 * MemoryModel.Texture(tiny, false);
            Assert.InRange(four / 1024.0, 125, 150);
            Assert.InRange(MemoryModel.Mesh(16, 0, false) / 1024.0, 12, 20);
        }

        [Fact]
        public void Mesh_Vertices()
        {
            // 実測: 頂点 10,000 の .x 16 個を置くと +34.1 MB(1 個 2.13 MB)、書くだけなら +27.5 MB(1 個 1.72 MB)
            Assert.InRange(MemoryModel.Mesh(10000, 0, true) / 1048576.0, 1.9, 2.35);
            Assert.InRange(MemoryModel.Mesh(10000, 0, false) / 1048576.0, 1.5, 1.9);
        }

        [Fact]
        public void Map_StatementsAndPlacements()
        {
            // 実測: 何もしない文 100,000 個で 31 MB、置く文 20,000 個で 13.5 MB(文の分を含む)
            Assert.InRange(MemoryModel.Map(100000, 0, 0, 0) / 1048576.0, 25, 35);
            Assert.InRange(MemoryModel.Map(20000, 20000, 0, 0) / 1048576.0, 11, 16);
            // 実測(6 回目): Repeater で 1,000,000 個置くと +155 MB
            Assert.InRange(MemoryModel.Map(0, 0, 1000000, 0) / 1048576.0, 130, 165);
        }
    }
}
