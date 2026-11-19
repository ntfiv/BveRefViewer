using System;
using System.IO;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>PeInfo: DLL の PE ヘッダー(CPU種別・.NETかどうか・エクスポート)を読む。</summary>
    public class PeInfoTests
    {
        // このテスト用アセンブリ自身の DLL は、マネージドの AnyCPU アセンブリとして読めるはず
        private static string OwnDll => typeof(PeInfoTests).Assembly.Location;

        [Fact]
        public void ManagedAssembly_ArchIsAnyCpu()
        {
            var pe = PeInfo.Read(OwnDll);
            Assert.Null(pe.Error);
            Assert.Equal("AnyCPU (.NET)", pe.Arch);
        }

        [Fact]
        public void ManagedAssembly_IsManaged()
        {
            var pe = PeInfo.Read(OwnDll);
            Assert.True(pe.IsManaged);
        }

        [Fact]
        public void ManagedAssembly_NoNativeExports()
        {
            var pe = PeInfo.Read(OwnDll);
            Assert.Empty(pe.Exports);
        }

        [Fact]
        public void NonPeFile_Error()
        {
            string p = Path.Combine(Path.GetTempPath(), "bveref-notpe-" + Guid.NewGuid().ToString("N") + ".dll");
            try
            {
                File.WriteAllText(p, "this is not a PE file");
                var pe = PeInfo.Read(p);
                Assert.NotNull(pe.Error);
            }
            finally
            {
                try { File.Delete(p); } catch (Exception) { }
            }
        }
    }
}
