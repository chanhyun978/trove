using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Trove
{
    public sealed class FoundFile
    {
        public MarkedText Name { get; internal set; }
        public MarkedText Folder { get; internal set; }
        public bool IsFolder { get; internal set; }
        /// <summary>Everything이 색인하지 않으면 -1.</summary>
        public long Size { get; internal set; }
        public DateTime? ModifiedUtc { get; internal set; }

        public string Path
        {
            get { return Folder.Text.Length == 0 ? Name.Text : System.IO.Path.Combine(Folder.Text, Name.Text); }
        }
    }

    public sealed class FoundFiles
    {
        public IReadOnlyList<FoundFile> Files { get; internal set; }
        public long Total { get; internal set; }
    }

    /// <summary>실행 중인 Everything 1.4에 WM_COPYDATA로 묻는다.</summary>
    public sealed class EverythingClient : IDisposable
    {
        const int WmCopyData = 0x4A, WmUser = 0x400;
        const int IsDatabaseLoaded = 401;
        const int CopyDataQuery2 = 18;
        const int SortByName = 1;
        const int RequestSize = 0x10, RequestModified = 0x40, RequestMarkedName = 0x2000, RequestMarkedPath = 0x4000;
        const int Requested = RequestSize | RequestModified | RequestMarkedName | RequestMarkedPath;
        const int ReplyHeaderSize = 20, ReplyItemSize = 8;
        const int FolderFlags = 1 | 2;
        const uint AbortIfHung = 2;
        const int TimeoutMs = 5000;
        static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(10);

        readonly MessageThread thread;
        readonly ConcurrentDictionary<int, TaskCompletionSource<FoundFiles>> waiting = new ConcurrentDictionary<int, TaskCompletionSource<FoundFiles>>();
        int lastId;

        public EverythingClient()
        {
            thread = new MessageThread("Trove.Everything", OnMessage);
        }

        static IntPtr Window { get { return FindWindow("EVERYTHING_TASKBAR_NOTIFICATION", null); } }

        public bool IsRunning { get { return Window != IntPtr.Zero; } }

        /// <summary>설치되어 있지 않으면 false. 시작하면 질의를 받을 수 있을 때까지 기다린다.</summary>
        public async Task<bool> Start()
        {
            if (!IsRunning)
            {
                string exe = InstalledPath();
                if (exe == null) return false;
                using (Process.Start(new ProcessStartInfo(exe, "-startup") { UseShellExecute = true })) { }
            }
            var clock = Stopwatch.StartNew();
            while (!IsRunning && clock.Elapsed < StartTimeout) await Task.Delay(100);
            return IsRunning;
        }

        static string InstalledPath()
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
            using (var key = machine.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Everything"))
            {
                var folder = key == null ? null : key.GetValue("InstallLocation") as string;
                if (string.IsNullOrEmpty(folder)) continue;
                string exe = Path.Combine(folder, "Everything.exe");
                if (File.Exists(exe)) return exe;
            }
            string standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Everything\Everything.exe");
            return File.Exists(standard) ? standard : null;
        }

        /// <exception cref="IOException">Everything이 꺼졌거나, 색인 중이거나, 답하지 않는다.</exception>
        public async Task<FoundFiles> Search(string query, int max, CancellationToken ct)
        {
            int id = Interlocked.Increment(ref lastId);
            var reply = new TaskCompletionSource<FoundFiles>();
            waiting[id] = reply;
            try
            {
                using (ct.Register(() => reply.TrySetCanceled()))
                {
                    var sent = thread.Run(() => Send(id, query, max));
                    if (await Task.WhenAny(sent, reply.Task) == sent) await sent;
                    if (await Task.WhenAny(reply.Task, Task.Delay(TimeoutMs)) != reply.Task)
                        throw new IOException("Everything이 응답하지 않습니다.");
                    return await reply.Task;
                }
            }
            finally
            {
                waiting.TryRemove(id, out reply);
            }
        }

        // QUERY2W { reply_hwnd, reply_msg, flags, offset, max, request_flags, sort } 뒤에 NUL로 끝나는 검색어.
        void Send(int id, string query, int max)
        {
            if (!waiting.ContainsKey(id)) return;
            IntPtr window = Window;
            IntPtr loaded, accepted;
            if (window == IntPtr.Zero || SendMessageTimeout(window, WmUser, new IntPtr(IsDatabaseLoaded), IntPtr.Zero, AbortIfHung, TimeoutMs, out loaded) == IntPtr.Zero)
                throw new IOException("Everything이 응답하지 않습니다.");
            if (loaded == IntPtr.Zero) throw new IOException("Everything이 색인을 만드는 중입니다. 잠시 뒤 다시 검색하세요.");

            var header = new[] { thread.Handle.ToInt32(), id, 0, 0, max, Requested, SortByName };
            var text = Encoding.Unicode.GetBytes(query + "\0");
            int headerSize = header.Length * 4;
            var message = new byte[headerSize + text.Length];
            Buffer.BlockCopy(header, 0, message, 0, headerSize);
            Buffer.BlockCopy(text, 0, message, headerSize, text.Length);

            var pin = GCHandle.Alloc(message, GCHandleType.Pinned);
            try
            {
                var data = new CopyData { Id = new IntPtr(CopyDataQuery2), Size = message.Length, Data = pin.AddrOfPinnedObject() };
                if (SendMessageTimeout(window, WmCopyData, thread.Handle, ref data, AbortIfHung, TimeoutMs, out accepted) == IntPtr.Zero || accepted == IntPtr.Zero)
                    throw new IOException("Everything이 검색을 받지 않았습니다.");
            }
            finally
            {
                pin.Free();
            }
        }

        IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg != WmCopyData) return IntPtr.Zero;
            var data = (CopyData)Marshal.PtrToStructure(l, typeof(CopyData));
            TaskCompletionSource<FoundFiles> reply;
            if (!waiting.TryGetValue(data.Id.ToInt32(), out reply)) return IntPtr.Zero;
            handled = true;
            var bytes = new byte[data.Size];
            Marshal.Copy(data.Data, bytes, 0, bytes.Length);
            // Everything은 이 메시지가 끝날 때까지 멈춰 있으므로 해석은 밖에서 한다.
            Task.Run(() =>
            {
                try { reply.TrySetResult(Parse(bytes)); }
                catch (Exception e) { reply.TrySetException(e); }
            });
            return new IntPtr(1);
        }

        // LIST2 { total, count, offset, request_flags, sort }, 항목 { flags, data_offset }.
        // 항목 데이터는 요청 플래그의 비트 순서대로 놓인다.
        static FoundFiles Parse(byte[] reply)
        {
            var files = new FoundFile[BitConverter.ToInt32(reply, 4)];
            for (int i = 0; i < files.Length; i++)
            {
                int item = ReplyHeaderSize + i * ReplyItemSize;
                int at = BitConverter.ToInt32(reply, item + 4);
                long size = BitConverter.ToInt64(reply, at);
                long modified = BitConverter.ToInt64(reply, at + 8);
                at += 16;
                files[i] = new FoundFile
                {
                    IsFolder = (BitConverter.ToInt32(reply, item) & FolderFlags) != 0,
                    Size = size,
                    ModifiedUtc = modified > 0 ? DateTime.FromFileTimeUtc(modified) : (DateTime?)null,
                    Name = ReadMarked(reply, ref at),
                    Folder = ReadMarked(reply, ref at),
                };
            }
            return new FoundFiles { Files = files, Total = BitConverter.ToUInt32(reply, 0) };
        }

        // 맞은 부분은 *로 둘러싸여 온다. 파일 이름에는 *를 쓸 수 없다.
        static MarkedText ReadMarked(byte[] reply, ref int at)
        {
            int length = BitConverter.ToInt32(reply, at) * 2;
            string marked = Encoding.Unicode.GetString(reply, at + 4, length);
            at += 4 + length + 2;
            var text = new StringBuilder(marked.Length);
            var positions = new List<int>();
            bool inside = false;
            foreach (char c in marked)
            {
                if (c == '*') { inside = !inside; continue; }
                if (inside) positions.Add(text.Length);
                text.Append(c);
            }
            return new MarkedText(text.ToString(), positions.ToArray());
        }

        public void Dispose()
        {
            thread.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct CopyData
        {
            public IntPtr Id;
            public int Size;
            public IntPtr Data;
        }

        [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string className, string title);
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr window, int msg, IntPtr w, IntPtr l, uint flags, int timeout, out IntPtr result);
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr window, int msg, IntPtr w, ref CopyData l, uint flags, int timeout, out IntPtr result);
    }
}
