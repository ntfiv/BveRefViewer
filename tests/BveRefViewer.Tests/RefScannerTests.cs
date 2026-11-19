using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// RefScanner: Shift_JIS の車両ファイルから参照をたどる(最小の実ファイル構成)。
    /// 車両ファイルの中のパス区切りは BVE の仕様どおり「\」で書く。
    /// Windows 以外では RefScanner.Resolve が「/」を「\」に直すため、参照先は
    /// 「Panel\panel.txt」という名前のファイルとして直に作って、解決結果と一致させる。
    /// </summary>
    public class RefScannerTests : IDisposable
    {
        private readonly string dir;
        private readonly string vehicleDir;
        private readonly RefNode root;
        private static readonly Encoding Sjis = Encoding.GetEncoding(932);

        public RefScannerTests()
        {
            dir = Path.Combine(Path.GetTempPath(), "bveref-tests-" + Guid.NewGuid().ToString("N"));
            vehicleDir = Path.Combine(dir, "vehicle");
            Directory.CreateDirectory(vehicleDir);

            WriteRef("Panel", "panel.txt", "BveTs Instrument Panel 2.00\n");
            WriteRef("Sound", "sound.txt", "BveTs Vehicle Sound 2.00\n");
            string veh = Path.Combine(vehicleDir, "vehicle.txt");
            File.WriteAllText(veh,
                "BveTs Vehicle 2.00\nPanel = Panel\\panel.txt\nSound = Sound\\sound.txt\nAts = Missing\\ats.dll\n", Sjis);

            root = new RefScanner().ScanRoot(veh);
        }

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }

        /// <summary>参照先ファイルを作る。Windows ではサブフォルダの中、それ以外では「サブフォルダ名\ファイル名」のファイル。</summary>
        private void WriteRef(string sub, string file, string content)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                string subDir = Path.Combine(vehicleDir, sub);
                Directory.CreateDirectory(subDir);
                File.WriteAllText(Path.Combine(subDir, file), content, Sjis);
            }
            else
            {
                File.WriteAllText(Path.Combine(vehicleDir, sub + "\\" + file), content, Sjis);
            }
        }

        [Fact]
        public void Root_IsVehicle()
        {
            Assert.Equal(FileKind.Vehicle, root.Kind);
        }

        [Fact]
        public void PanelAndSound_Resolved()
        {
            Assert.Contains(root.Children, c => c.Kind == FileKind.Panel && c.Exists);
            Assert.Contains(root.Children, c => c.Kind == FileKind.Sound && c.Exists);
        }

        [Fact]
        public void MissingAts_FlaggedWithWarning()
        {
            var ats = root.Children.FirstOrDefault(c => c.Kind == FileKind.AtsPlugin);
            Assert.NotNull(ats);
            Assert.False(ats.Exists);
            Assert.NotEmpty(ats.Warnings);
        }

        [Fact]
        public void VehicleRoot_IsVehicleFolder()
        {
            Assert.NotNull(root.VehicleRoot);
            Assert.Equal(
                Path.GetFullPath(vehicleDir),
                Path.GetFullPath(root.VehicleRoot));
        }
    }
}
