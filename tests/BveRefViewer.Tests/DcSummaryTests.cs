using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// 概要の「■ 気動車車両パック」欄の組み立て。
    /// 結論(今のパック・最新版)が車両の見出しにあり、最新版で足りないブレーキ項目は
    /// 「必須になった版」と「直し方(性能ファイルの値)」まで書かれることを確かめる。
    /// 状況は、2024-09-30 の必須化より前の書き方のままの C26 車両(Kiha120 の実例)。
    /// </summary>
    public class DcSummaryTests : IDisposable
    {
        private readonly string dir;
        private static readonly Encoding Sjis = Encoding.GetEncoding(932);

        public DcSummaryTests()
        {
            dir = Path.Combine(Path.GetTempPath(), "bveref-summary-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }

        [Fact]
        public void Report_VehicleMissingPistonArea_ShowsSinceAndFix()
        {
            var data = DcPackData.Instance;
            int boundary = data.Commits.FindIndex(c => c.Id == "bf1717a");
            Assert.True(boundary > 0);

            // 性能ファイル([Brake] に PistonArea・ShoeFriction がある)
            string paramsFile = Path.Combine(dir, "params.txt");
            File.WriteAllText(paramsFile, "[Brake]\nPistonArea = 0.635\nShoeFriction = 0.32, 0.01, 0.05\n", Sjis);

            var vehicle = new RefNode { FullPath = "/x/Kiha120.txt", Kind = FileKind.Vehicle, Exists = true };
            vehicle.Children.Add(new RefNode { FullPath = paramsFile, Kind = FileKind.Parameters, Exists = true });

            var dv = new DcPackVehicle { Vehicle = vehicle };
            dv.Refs.Add(new DcPackRef { PackDir = "/x/BveDcTrainPack-master", Rel = "plugin/airbrake/automaticbrakesystem.dll" });
            dv.Brakes.Add(new DcBrakeConfig
            {
                File = "/x/PluginParameters.txt", Kind = "SystemType", Value = "C26",
                Keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "CompressorRpmReductionRatio", "CompressorSupplyLiterPerMinute", "GovernorStartKiloPascal",
                    "GovernorStopKiloPascal", "MrPipeVolume", "BrakePipeVolume", "BcVolume",
                },
            });
            dv.ByCommit = Enumerable.Range(0, data.Commits.Count).Select(i =>
            {
                var ch = new DcCheck();
                if (i >= boundary) { ch.Lacks.Add("PistonArea"); ch.Lacks.Add("ShoeFriction"); }
                return ch;
            }).ToArray();
            dv.Installed = new DcCheck();
            var pack = new DcPackInstall { Dir = "/x/BveDcTrainPack-master", Found = true, HasCore = true };
            pack.Matching.Add(data.Latest.Index);
            dv.Packs.Add(pack);

            var summary = new DataSummary();
            summary.DcVehicles.Add(dv);
            string report = summary.Report();

            Assert.Contains("■ 気動車車両パック(BveDcTrainPack)   最新版: a82a7b2(2025-07-07)", report);
            Assert.Contains("今のパック ○ / 最新版 ×", report);
            Assert.Contains("ブレーキ: SystemType = C26", report);
            Assert.Contains("bf1717a(2024-09-30) から必須の項目が無い: PistonArea、ShoeFriction", report);
            Assert.Contains("直し方: 性能ファイル [Brake] の値(PistonArea = 0.635、ShoeFriction = 0.32, 0.01, 0.05)を足す(応急修復で自動)", report);
            Assert.Contains("使える版: ", report);
            Assert.Contains("入っているパック: /x/BveDcTrainPack-master → 最新版 a82a7b2(2025-07-07)", report);
        }
    }
}
