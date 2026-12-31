using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace Trove
{
    /// <summary>
    /// 클립보드 감시와 쓰기. Win32 호출은 모두 전용 스레드에서, 이미지 변환은 스레드 풀에서 한다.
    /// 자기가 쓴 내용은 감시하지 않는다.
    /// </summary>
    public sealed class ClipboardService : IDisposable
    {
        const int WmClipboardUpdate = 0x31D;
        const uint CfDib = 8, CfUnicodeText = 13, CfHdrop = 15;
        const long MaxTextBytes = 32L << 20;
        const long MaxImageBytes = 512L << 20;

        // Ditto 같은 다른 감시자가 잠깐씩 클립보드를 열어 둔다.
        static readonly int[] OpenRetryDelaysMs = { 5, 10, 20, 40, 80, 120, 160, 200, 250 };

        static readonly uint HtmlFormat = RegisterClipboardFormat(ClipContent.Html);
        static readonly uint RtfFormat = RegisterClipboardFormat(ClipContent.Rtf);
        static readonly uint PngFormat = RegisterClipboardFormat(ClipContent.Png);
        static readonly uint DropEffect = RegisterClipboardFormat("Preferred DropEffect");
        static readonly uint ExcludeFromMonitors = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
        static readonly uint ViewerIgnore = RegisterClipboardFormat("Clipboard Viewer Ignore");
        static readonly uint IncludeInHistory = RegisterClipboardFormat("CanIncludeInClipboardHistory");

        readonly MessageThread thread;
        readonly Action<ClipContent, DateTime> captured;
        readonly Action<Exception> failed;
        volatile Task pending = Task.FromResult(0);
        volatile bool paused;
        uint lastSequence;

        /// <param name="captured">스레드 풀에서 복사한 순서대로 불린다.</param>
        public ClipboardService(Action<ClipContent, DateTime> captured, Action<Exception> failed)
        {
            this.captured = captured;
            this.failed = failed;
            thread = new MessageThread("Trove.Clipboard", OnMessage);
            int error = 0;
            thread.Run(() => { if (!AddClipboardFormatListener(thread.Handle)) error = Marshal.GetLastWin32Error(); }).Wait();
            if (error != 0) throw new Win32Exception(error);
        }

        public bool Paused
        {
            get { return paused; }
            set { paused = value; }
        }

        /// <summary>지금까지 알려진 복사가 모두 기록되면 끝난다. 실패하지 않는다.</summary>
        public Task WhenRecorded { get { return pending; } }

        IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == WmClipboardUpdate && !paused) pending = Capture(pending);
            return IntPtr.Zero;
        }

        async Task Capture(Task previous)
        {
            var now = DateTime.UtcNow;
            Func<ClipContent> decode = null;
            try
            {
                decode = await Read();
            }
            catch (Exception e)
            {
                failed(e);
            }
            await previous;
            if (decode == null) return;
            try
            {
                await Task.Run(() =>
                {
                    var content = decode();
                    if (content != null) captured(content, now);
                });
            }
            catch (Exception e)
            {
                failed(e);
            }
        }

        async Task<bool> Open()
        {
            foreach (int delay in OpenRetryDelaysMs)
            {
                if (OpenClipboard(thread.Handle)) return true;
                await Task.Delay(delay);
            }
            return OpenClipboard(thread.Handle);
        }

        /// <summary>원본 바이트만 복사하고 바로 닫는다. 무거운 변환은 돌려준 함수가 한다.</summary>
        async Task<Func<ClipContent>> Read()
        {
            uint sequence = GetClipboardSequenceNumber();
            if (sequence == lastSequence || GetClipboardOwner() == thread.Handle) return null;
            if (!await Open()) throw new IOException("다른 프로그램이 클립보드를 놓지 않아 기록하지 못했습니다.");
            try
            {
                lastSequence = GetClipboardSequenceNumber();
                if (GetClipboardOwner() == thread.Handle || IsPrivate()) return null;

                var files = ReadFiles();
                if (files.Length > 0) return () => ClipContent.OfFiles(files);

                string text = ReadText();
                if (text.Length > 0)
                {
                    var rich = new Dictionary<string, byte[]>();
                    AddRich(rich, ClipContent.Html, HtmlFormat);
                    AddRich(rich, ClipContent.Rtf, RtfFormat);
                    return () => ClipContent.OfText(text, rich);
                }

                var raw = ReadBytes(PngFormat, MaxImageBytes);
                var png = raw == null ? null : PngData.Parse(raw);
                if (png != null) return () => ClipContent.OfImage(png.Bytes, png.Width, png.Height);

                var dib = ReadBytes(CfDib, MaxImageBytes);
                if (dib != null) return () =>
                {
                    var converted = PngData.Parse(ClipboardImage.DibToPng(dib));
                    return ClipContent.OfImage(converted.Bytes, converted.Width, converted.Height);
                };
                return null;
            }
            finally
            {
                CloseClipboard();
            }
        }

        static bool IsPrivate()
        {
            if (IsClipboardFormatAvailable(ExcludeFromMonitors) || IsClipboardFormatAvailable(ViewerIgnore)) return true;
            if (!IsClipboardFormatAvailable(IncludeInHistory)) return false;
            var flag = ReadBytes(IncludeInHistory, 1024);
            return flag == null || flag.Length < 4 || BitConverter.ToInt32(flag, 0) == 0;
        }

        static string[] ReadFiles()
        {
            IntPtr drop = IsClipboardFormatAvailable(CfHdrop) ? GetClipboardData(CfHdrop) : IntPtr.Zero;
            if (drop == IntPtr.Zero) return new string[0];
            var files = new string[DragQueryFile(drop, uint.MaxValue, null, 0)];
            for (uint i = 0; i < files.Length; i++)
            {
                var path = new StringBuilder((int)DragQueryFile(drop, i, null, 0) + 1);
                DragQueryFile(drop, i, path, (uint)path.Capacity);
                files[i] = path.ToString();
            }
            return files;
        }

        static string ReadText()
        {
            var bytes = ReadBytes(CfUnicodeText, MaxTextBytes);
            if (bytes == null) return "";
            string text = Encoding.Unicode.GetString(bytes);
            int end = text.IndexOf('\0');
            return end < 0 ? text : text.Substring(0, end);
        }

        static void AddRich(Dictionary<string, byte[]> rich, string name, uint format)
        {
            var bytes = ReadBytes(format, MaxTextBytes);
            if (bytes == null) return;
            int end = Array.IndexOf(bytes, (byte)0);
            if (end >= 0) Array.Resize(ref bytes, end);
            if (bytes.Length > 0) rich[name] = bytes;
        }

        /// <summary>형식이 없거나, 지연 렌더링이 실패했거나, 너무 크면 null.</summary>
        static byte[] ReadBytes(uint format, long limit)
        {
            if (!IsClipboardFormatAvailable(format)) return null;
            IntPtr memory = GetClipboardData(format);
            if (memory == IntPtr.Zero) return null;
            long size = GlobalSize(memory).ToInt64();
            if (size == 0 || size > limit) return null;
            IntPtr p = GlobalLock(memory);
            if (p == IntPtr.Zero) return null;
            try
            {
                var bytes = new byte[size];
                Marshal.Copy(p, bytes, 0, bytes.Length);
                return bytes;
            }
            finally
            {
                GlobalUnlock(memory);
            }
        }

        /// <summary>재시도 끝에도 클립보드를 열거나 채우지 못하면 false.</summary>
        public async Task<bool> Write(ClipContent content)
        {
            var formats = await Task.Run(() => Encode(content));
            return await thread.Run(async () =>
            {
                if (!await Open()) return false;
                try
                {
                    if (!EmptyClipboard()) return false;
                    bool all = true;
                    foreach (var format in formats) all &= Put(format.Key, format.Value);
                    return all;
                }
                finally
                {
                    CloseClipboard();
                }
            });
        }

        static List<KeyValuePair<uint, byte[]>> Encode(ClipContent content)
        {
            var formats = new List<KeyValuePair<uint, byte[]>>();
            Action<uint, byte[]> add = (format, bytes) => formats.Add(new KeyValuePair<uint, byte[]>(format, bytes));
            byte[] data;
            switch (content.Kind)
            {
                case ClipKind.Text:
                    add(CfUnicodeText, Encoding.Unicode.GetBytes(content.Text + "\0"));
                    if (content.Formats.TryGetValue(ClipContent.Html, out data)) add(HtmlFormat, Terminated(data));
                    if (content.Formats.TryGetValue(ClipContent.Rtf, out data)) add(RtfFormat, Terminated(data));
                    break;
                case ClipKind.Image:
                    data = content.Formats[ClipContent.Png];
                    add(PngFormat, data);
                    add(CfDib, ClipboardImage.PngToDib(data));
                    break;
                case ClipKind.Files:
                    add(CfHdrop, DropFiles(content.FilePaths));
                    add(DropEffect, BitConverter.GetBytes(1));
                    break;
            }
            return formats;
        }

        static byte[] Terminated(byte[] data)
        {
            var copy = new byte[data.Length + 1];
            Buffer.BlockCopy(data, 0, copy, 0, data.Length);
            return copy;
        }

        // DROPFILES { DWORD pFiles; POINT pt; BOOL fNC; BOOL fWide; } 뒤에 NUL로 구분한 경로, 끝에 NUL 하나 더.
        static byte[] DropFiles(string[] paths)
        {
            const int HeaderSize = 20;
            var names = Encoding.Unicode.GetBytes(string.Join("\0", paths) + "\0\0");
            var data = new byte[HeaderSize + names.Length];
            data[0] = HeaderSize;
            data[16] = 1;
            Buffer.BlockCopy(names, 0, data, HeaderSize, names.Length);
            return data;
        }

        static bool Put(uint format, byte[] bytes)
        {
            const uint Moveable = 2;
            IntPtr memory = GlobalAlloc(Moveable, new UIntPtr((uint)bytes.Length));
            if (memory == IntPtr.Zero) return false;
            Marshal.Copy(bytes, 0, GlobalLock(memory), bytes.Length);
            GlobalUnlock(memory);
            // 성공하면 메모리는 시스템 소유가 된다.
            if (SetClipboardData(format, memory) != IntPtr.Zero) return true;
            GlobalFree(memory);
            return false;
        }

        public void Dispose()
        {
            thread.Run(() => { RemoveClipboardFormatListener(thread.Handle); }).Wait();
            thread.Dispose();
        }

        [DllImport("user32", SetLastError = true)] static extern bool AddClipboardFormatListener(IntPtr window);
        [DllImport("user32")] static extern bool RemoveClipboardFormatListener(IntPtr window);
        [DllImport("user32")] static extern bool OpenClipboard(IntPtr window);
        [DllImport("user32")] static extern bool CloseClipboard();
        [DllImport("user32")] static extern bool EmptyClipboard();
        [DllImport("user32")] static extern IntPtr GetClipboardData(uint format);
        [DllImport("user32")] static extern IntPtr SetClipboardData(uint format, IntPtr memory);
        [DllImport("user32")] static extern bool IsClipboardFormatAvailable(uint format);
        [DllImport("user32")] static extern IntPtr GetClipboardOwner();
        [DllImport("user32")] static extern uint GetClipboardSequenceNumber();
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
        [DllImport("shell32", CharSet = CharSet.Unicode)] static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder path, uint size);
        [DllImport("kernel32")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);
        [DllImport("kernel32")] static extern IntPtr GlobalFree(IntPtr memory);
        [DllImport("kernel32")] static extern IntPtr GlobalLock(IntPtr memory);
        [DllImport("kernel32")] static extern bool GlobalUnlock(IntPtr memory);
        [DllImport("kernel32")] static extern IntPtr GlobalSize(IntPtr memory);
    }
}
