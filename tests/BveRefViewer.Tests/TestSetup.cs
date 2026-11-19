using System.Runtime.CompilerServices;
using System.Text;

namespace BveRefViewer.Tests
{
    internal static class TestSetup
    {
        /// <summary>
        /// .NET 8 では Shift_JIS などのコードページは明示的に登録しないと使えない
        /// (本体の .NET Framework 4.8 では最初から使える)。テスト全体で1回だけ登録する。
        /// </summary>
        [ModuleInitializer]
        internal static void Init()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }
    }
}
