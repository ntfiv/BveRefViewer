using System;
using System.Linq;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// DcPackData: 同梱データ DcTrainPack.dat の読み込み。
    /// この .dat は BveDcTrainPack の実リポジトリ(全コミット)から tools/DcPackData で生成したもので、
    /// ここでの期待値(コミット数・最新版・境目の日付・必須項目)は生成元リポジトリ側の事実と突き合わせている。
    /// データを作り直したら、まずこのテストが落ちて気づけるようにするのが目的。
    /// </summary>
    public class DcPackDataTests
    {
        private static DcPackData Data => DcPackData.Instance;

        [Fact]
        public void DataLoads()
        {
            Assert.NotNull(Data);
        }

        [Fact]
        public void CommitCount_108()
        {
            Assert.Equal(108, Data.Commits.Count);
        }

        [Fact]
        public void Latest_IsA82a7b2_2025_07_07()
        {
            Assert.Equal("a82a7b2", Data.Latest.Id);
            Assert.Equal("2025-07-07", Data.Latest.Date);
        }

        [Fact]
        public void LatestBrake_KnowsMainSystems()
        {
            var brake = Data.BrakeAt(Data.Latest.Index);
            Assert.NotNull(brake);
            Assert.Contains("DE", brake.Systems);
            Assert.Contains("C26", brake.Systems);
        }

        [Fact]
        public void Latest_C26_RequiresPistonAreaAndShoeFriction()
        {
            var brake = Data.BrakeAt(Data.Latest.Index);
            Assert.True(brake.Required.TryGetValue("C26", out var req));
            Assert.Contains("PistonArea", req);
            Assert.Contains("ShoeFriction", req);
        }

        [Fact]
        public void BeforeBoundary20240930_C26_DoesNotRequirePistonArea()
        {
            // 2024-09-30 の境目(PistonArea・ShoeFriction 必須化)の1つ前のコミットでは、まだ必須ではない
            int idx = Data.Commits.FindIndex(c => c.Date == "2024-09-30");
            Assert.True(idx > 0, "2024-09-30 のコミットがデータに無い");
            var brake = Data.BrakeAt(idx - 1);
            bool requires = brake != null && brake.Required.TryGetValue("C26", out var req) && req.Contains("PistonArea");
            Assert.False(requires);
        }

        [Fact]
        public void RequiredSince_PistonArea_StartsAt20240930()
        {
            // 2024-09-30 の必須化(PistonArea・ShoeFriction)が境目であることの固定
            Assert.Equal("bf1717a(2024-09-30)", Data.RequiredSince("C26", "PistonArea"));
            Assert.Equal("bf1717a(2024-09-30)", Data.RequiredSince("C26", "ShoeFriction"));
        }

        [Fact]
        public void RequiredSince_BcVolume_StartsAtUnification()
        {
            // 一本化(2024-09-07)時点ですでに必須だった項目は、その版が返る
            Assert.Equal("69d6c40(2024-09-07)", Data.RequiredSince("C26", "BcVolume"));
        }

        [Fact]
        public void RequiredSince_UnknownKey_IsNull()
        {
            Assert.Null(Data.RequiredSince("C26", "NoSuchKey"));
        }

        [Fact]
        public void Renames_HasDmf15HsaFolder()
        {
            Assert.Contains(Data.Renames, r => r.from.Contains("Dmf15Hsa_Dw10_2995_810"));
        }
    }
}
