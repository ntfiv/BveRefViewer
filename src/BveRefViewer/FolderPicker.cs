using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BveRefViewer
{
    /// <summary>
    /// フォルダを選ぶ画面。ファイルを開く画面と同じ形(アドレス欄・お気に入り・パスの貼り付けが使える)で、フォルダだけを選ぶ。
    /// .NET Framework の FolderBrowserDialog は古い木の形の画面なので、Windows の IFileOpenDialog を直接使う。
    /// 使えないとき(ごく古い Windows など)は FolderBrowserDialog にする。
    /// </summary>
    internal static class FolderPicker
    {
        /// <summary>選んだフォルダ。キャンセルなら null。initialFolder があれば、そこを開いた状態で始める。</summary>
        public static string Show(IWin32Window owner, string title, string initialFolder = null)
        {
            try
            {
                return ShowFileDialog(owner, title, initialFolder);
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidCastException || ex is NotSupportedException)
            {
                using (var dlg = new FolderBrowserDialog { Description = title, ShowNewFolderButton = true })
                {
                    if (initialFolder != null && Directory.Exists(initialFolder)) dlg.SelectedPath = initialFolder;
                    return dlg.ShowDialog(owner) == DialogResult.OK ? dlg.SelectedPath : null;
                }
            }
        }

        private const uint FOS_NOCHANGEDIR = 0x8, FOS_PICKFOLDERS = 0x20, FOS_FORCEFILESYSTEM = 0x40, FOS_PATHMUSTEXIST = 0x800;
        private const int ERROR_CANCELLED = unchecked((int)0x800704C7);
        private const uint SIGDN_FILESYSPATH = 0x80058000;

        private static string ShowFileDialog(IWin32Window owner, string title, string initialFolder)
        {
            var dlg = (IFileOpenDialog)new FileOpenDialogCom();
            try
            {
                dlg.GetOptions(out uint options);
                dlg.SetOptions(options | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_NOCHANGEDIR);
                if (!string.IsNullOrEmpty(title)) dlg.SetTitle(title);
                if (initialFolder != null && Directory.Exists(initialFolder))
                {
                    var iid = typeof(IShellItem).GUID;
                    if (SHCreateItemFromParsingName(initialFolder, IntPtr.Zero, ref iid, out var folder) == 0)
                    {
                        dlg.SetFolder(folder);
                        Marshal.ReleaseComObject(folder);
                    }
                }
                int hr = dlg.Show(owner?.Handle ?? IntPtr.Zero);
                if (hr == ERROR_CANCELLED) return null;
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                dlg.GetResult(out var item);
                try
                {
                    item.GetDisplayName(SIGDN_FILESYSPATH, out IntPtr p);
                    try { return Marshal.PtrToStringUni(p); }
                    finally { Marshal.FreeCoTaskMem(p); }
                }
                finally { Marshal.ReleaseComObject(item); }
            }
            finally
            {
                Marshal.ReleaseComObject(dlg);
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr bindCtx, ref Guid riid, out IShellItem item);

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class FileOpenDialogCom { }

        // IModalWindow → IFileDialog → IFileOpenDialog の順に、メソッドを Windows の定義と同じ並びで書く(並びが違うと別のメソッドが呼ばれる)
        [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint count, IntPtr filterSpec);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
            void AddPlace(IShellItem item, int place);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string ext);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
            void GetResults(out IntPtr items);
            void GetSelectedItems(out IntPtr items);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr bindCtx, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint sigdn, out IntPtr name);
            void GetAttributes(uint mask, out uint attributes);
            void Compare(IShellItem other, uint hint, out int order);
        }
    }
}
