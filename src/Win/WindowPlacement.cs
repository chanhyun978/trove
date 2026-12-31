using System;
using System.Runtime.InteropServices;

namespace Trove
{
    public static class WindowPlacement
    {
        const uint NearestMonitor = 2;
        const uint NoSize = 1, NoZOrder = 4, NoActivate = 0x10;
        const int ExtendedStyle = -20;
        const long ToolWindow = 0x80, NeverActivate = 0x08000000;
        const int DarkModeAttribute = 20, CornerAttribute = 33, RoundCorner = 2;

        /// <summary>커서가 있는 모니터의 가운데 위쪽에 놓는다. 크기는 96dpi 기준이다.</summary>
        public static void PlaceOnCursorMonitor(IntPtr window, double width, double height)
        {
            Point cursor;
            GetCursorPos(out cursor);
            var monitor = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            GetMonitorInfo(MonitorFromPoint(cursor, NearestMonitor), ref monitor);
            var area = monitor.Work;

            // 배율이 다른 모니터로 옮기면 창의 DPI가 바뀐다. 먼저 옮기고 바뀐 DPI로 크기를 정한다.
            SetWindowPos(window, IntPtr.Zero, area.Left, area.Top, 0, 0, NoSize | NoZOrder | NoActivate);
            double scale = GetDpiForWindow(window) / 96.0;
            int areaWidth = area.Right - area.Left, areaHeight = area.Bottom - area.Top;
            int w = Math.Min((int)(width * scale), areaWidth), h = Math.Min((int)(height * scale), areaHeight);
            int top = area.Top + Math.Min(areaHeight / 6, areaHeight - h);
            SetWindowPos(window, IntPtr.Zero, area.Left + (areaWidth - w) / 2, top, w, h, NoZOrder | NoActivate);
        }

        /// <summary>Alt+Tab에서 숨기고 Windows 11의 둥근 모서리와 그림자를 쓴다.</summary>
        public static void StylePopup(IntPtr window)
        {
            SetWindowLongPtr(window, ExtendedStyle, new IntPtr(GetWindowLongPtr(window, ExtendedStyle).ToInt64() | ToolWindow));
            int round = RoundCorner;
            DwmSetWindowAttribute(window, CornerAttribute, ref round, sizeof(int));
        }

        /// <summary>Alt+Tab에서 숨기고, 클릭해도 활성화되지 않게 한다.</summary>
        public static void StyleOverlay(IntPtr window)
        {
            SetWindowLongPtr(window, ExtendedStyle, new IntPtr(GetWindowLongPtr(window, ExtendedStyle).ToInt64() | ToolWindow | NeverActivate));
        }

        /// <summary>other가 있는 모니터의 작업 영역을 덮는다.</summary>
        public static void CoverWorkAreaOf(IntPtr other, IntPtr window)
        {
            var monitor = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            GetMonitorInfo(MonitorFromWindow(other, NearestMonitor), ref monitor);
            var area = monitor.Work;
            SetWindowPos(window, IntPtr.Zero, area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top, NoZOrder | NoActivate);
        }

        public static void SetDarkFrame(IntPtr window, bool dark)
        {
            int value = dark ? 1 : 0;
            DwmSetWindowAttribute(window, DarkModeAttribute, ref value, sizeof(int));
        }

        [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }

        [DllImport("user32")] static extern bool GetCursorPos(out Point point);
        [DllImport("user32")] static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32")] static extern IntPtr MonitorFromPoint(Point point, uint flags);
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32")] static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
        [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    }
}
