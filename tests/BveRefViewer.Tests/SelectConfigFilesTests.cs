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
    }
}
