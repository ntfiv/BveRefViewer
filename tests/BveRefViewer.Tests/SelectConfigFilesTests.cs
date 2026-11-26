using System;
using System.IO;
using System.Linq;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// RefScanner.SelectConfigFiles: ATSプラグイン DLL と名前が対応する設定ファイルの選び方。
    /// 期待値は docs/DETAILS.md の表(仕様)から取っている。
    /// </summary>
    public class SelectConfigFilesTests
    {
        private static string[] Names(string dllBase, params string[] files)
            => RefScanner.SelectConfigFiles(dllBase, files).Select(Path.GetFileName).ToArray();

        [Fact]
        public void SameName_AndCompanion()
        {
            // Sample.dll → Sample.ini と Sample_～.ini。関係ないファイルは付けない
            var r = Names("Sample", "/x/Sample.ini", "/x/Sample_a.ini", "/x/Other.ini");
            Assert.Equal(new[] { "Sample.ini", "Sample_a.ini" }, r);
        }

        [Fact]
        public void ExactNameWins_ShorterNameExcluded()
        {
            // Sample64.dll に Sample64.ini があるときは、短い Sample.ini は付けない
            var r = Names("Sample64", "/x/Sample.ini", "/x/Sample64.ini");
            Assert.Equal(new[] { "Sample64.ini" }, r);
        }

        [Fact]
        public void PrefixOfDllName()
        {
            // ConstSpdCtrl.dll → ConstSpd.ini(DLL名の先頭部分、3文字以上)
            var r = Names("ConstSpdCtrl", "/x/ConstSpd.ini");
            Assert.Equal(new[] { "ConstSpd.ini" }, r);
        }

        [Fact]
        public void KeiseiX64_OnlySameName()
        {
            // keisei_x64.dll には keisei_x64.txt だけ(keisei.txt は付けない)
            var r = Names("keisei_x64", "/x/keisei_x64.txt", "/x/keisei.txt");
            Assert.Equal(new[] { "keisei_x64.txt" }, r);
        }

        [Fact]
        public void PrefixRule_CurrentBehaviour()
        {
            // 現在の仕様の記録: 「先頭3文字以上の前方一致」なので、AtsPlugin.dll にも Ats.ini が付く。
            // 誤って付ける側に倒れた仕様であることを自覚するためのテストで、条件を厳しくしたら
            // このテストの期待値を変える(レビュー指摘: 前方一致の誤爆)。
            var r = Names("AtsPlugin", "/x/Ats.ini");
            Assert.Equal(new[] { "Ats.ini" }, r);
        }

        [Theory]
        [InlineData("ats.ini", true)]
        [InlineData("ATS_Setting.INI", true)]
        [InlineData("atsp.ini", true)]
        [InlineData("ats.txt", false)]
        [InlineData("myats.ini", true)]
        [InlineData("at.ini", true)]
        [InlineData("config.ini", true)]
        [InlineData("PluginConfig.INI", true)]
        [InlineData("TimsConfigX.ini", true)]
        [InlineData("config.txt", false)]
        [InlineData("conf.ini", true)]
        [InlineData("Desktop.ini", false)]
        public void FolderSettingsIni_IsSettingsFileOfTheFolder(string name, bool expected)
        {
            // *.ini(desktop.ini を除く)は、DLL と名前が対応していなくても、同じフォルダのプラグインの設定ファイルとして拾う
            Assert.Equal(expected, RefScanner.IsFolderSettingsIni(Path.Combine("x", name)));
        }

        [Fact]
        public void FolderSettingsIni_AttachedUnderDll()
        {
            // 車両の Ats = Ats\Plugin.dll。同じフォルダの ini はすべて付き(名前が対応しない other.ini も)、desktop.ini と other.txt は付かない
            if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) return;
            string dir = Path.Combine(Path.GetTempPath(), "bveref-cfgini-" + Guid.NewGuid().ToString("N"));
            try
            {
                string ats = Path.Combine(dir, "Ats");
                Directory.CreateDirectory(ats);
                // 中身は PE として読めればよい(関数が無い警告は出るが、設定ファイルは探す)
                File.Copy(typeof(Assert).Assembly.Location, Path.Combine(ats, "Plugin.dll"));
                File.WriteAllText(Path.Combine(ats, "PluginConfig.ini"), "[a]\n");
                File.WriteAllText(Path.Combine(ats, "ATS.ini"), "[a]\n");
                File.WriteAllText(Path.Combine(ats, "other.ini"), "[a]\n");
                File.WriteAllText(Path.Combine(ats, "desktop.ini"), "[a]\n");
                File.WriteAllText(Path.Combine(ats, "other.txt"), "a\n");
                string veh = Path.Combine(dir, "vehicle.txt");
                File.WriteAllText(veh, "BveTs Vehicle 2.00\nAts32 = Ats\\Plugin.dll\n");

                var root = new RefScanner().ScanRoot(veh);
                var dll = root.Children.Single(c => c.Kind == FileKind.AtsPlugin);
                var names = dll.Children.Select(c => Path.GetFileName(c.FullPath)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
                Assert.Equal(new[] { "ATS.ini", "other.ini", "PluginConfig.ini" }, names);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
        }
    }
}
