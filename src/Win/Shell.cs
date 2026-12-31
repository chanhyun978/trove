using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Trove
{
    /// <summary>파일과 폴더 열기. 성공하면 null, 아니면 사용자에게 보일 이유를 돌려준다.</summary>
    public static class Shell
    {
        const int FileNotFound = 2, PathNotFound = 3, NoAssociation = 1155, Cancelled = 1223;
        const int AnyProcess = -1;

        public static Task<string> OpenFile(string path)
        {
            return StaThread.Run(() => Start(path, null));
        }

        public static Task<string> OpenFolder(string path)
        {
            // 끝의 역슬래시가 없으면 같은 이름의 .exe가 실행될 수 있다.
            return StaThread.Run(() => Start(path.TrimEnd('\\') + "\\", null));
        }

        /// <summary>폴더를 가리키는 바로가기면 그 폴더, 아니면 null.</summary>
        public static Task<string> LinkedFolder(string path)
        {
            if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return Task.FromResult<string>(null);
            return StaThread.Run(() =>
            {
                try
                {
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                    dynamic folder = shell.NameSpace(Path.GetDirectoryName(path));
                    dynamic item = folder == null ? null : folder.ParseName(Path.GetFileName(path));
                    if (item == null || !item.IsLink) return null;
                    string linked = item.GetLink.Path;
                    return Directory.Exists(linked) ? linked : null;
                }
                catch (COMException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
            });
        }

        static string Start(string path, string verb)
        {
            AllowSetForegroundWindow(AnyProcess);
            try
            {
                var info = new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" };
                if (verb != null) info.Verb = verb;
                using (Process.Start(info)) { }
                return null;
            }
            catch (Win32Exception e)
            {
                switch (e.NativeErrorCode)
                {
                    case Cancelled: return null;
                    case NoAssociation: return verb == null ? Start(path, "openas") : e.Message;
                    case FileNotFound:
                    case PathNotFound: return "찾을 수 없습니다: " + path;
                    default: return e.Message;
                }
            }
        }

        /// <summary>탐색기에서 항목을 선택한 상태로 보여준다.</summary>
        public static Task<string> Reveal(string path)
        {
            return StaThread.Run(() =>
            {
                AllowSetForegroundWindow(AnyProcess);
                IntPtr item;
                uint attributes;
                if (SHParseDisplayName(path, IntPtr.Zero, out item, 0, out attributes) != 0) return "찾을 수 없습니다: " + path;
                try
                {
                    int result = SHOpenFolderAndSelectItems(item, 0, null, 0);
                    return result == 0 ? null : Marshal.GetExceptionForHR(result).Message;
                }
                finally
                {
                    Marshal.FreeCoTaskMem(item);
                }
            });
        }

        [DllImport("user32")] static extern bool AllowSetForegroundWindow(int process);
        [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr item, uint query, out uint attributes);
        [DllImport("shell32")] static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr[] items, uint flags);
    }

    /// <summary>확장자별 셸 아이콘. 파일이 실제로 있는지 보지 않으므로 끊긴 네트워크 경로도 막히지 않는다.</summary>
    public static class ShellIcons
    {
        const uint AttributeDirectory = 0x10, AttributeNormal = 0x80;
        const uint Icon = 0x100, LargeIcon = 0, UseAttributes = 0x10;
        const string FolderKey = "\\";

        static readonly ConcurrentDictionary<string, ImageSource> cache = new ConcurrentDictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        public static ImageSource For(string path, bool isFolder)
        {
            int dot = path.LastIndexOf('.'), slash = path.LastIndexOf('\\');
            string key = isFolder ? FolderKey : dot > slash ? path.Substring(dot) : "";
            ImageSource icon;
            if (cache.TryGetValue(key, out icon)) return icon;
            return ImageThread.Run(() => cache.GetOrAdd(key, Load));
        }

        static ImageSource Load(string key)
        {
            var info = new FileInfoData();
            bool isFolder = key == FolderKey;
            SHGetFileInfo(isFolder ? "folder" : "file" + key, isFolder ? AttributeDirectory : AttributeNormal, ref info, Marshal.SizeOf(info), Icon | LargeIcon | UseAttributes);
            if (info.Icon == IntPtr.Zero) return null;
            try
            {
                var image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            finally
            {
                DestroyIcon(info.Icon);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileInfoData
        {
            public IntPtr Icon;
            public int Index;
            public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
        }

        [DllImport("shell32", CharSet = CharSet.Unicode)] static extern IntPtr SHGetFileInfo(string path, uint attributes, ref FileInfoData info, int size, uint flags);
        [DllImport("user32")] static extern bool DestroyIcon(IntPtr icon);
    }
}
