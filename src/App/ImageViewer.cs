using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Trove
{
    /// <summary>
    /// 이미지만 테두리 없이 크게 띄운다. 휠로 크기를 바꾸고, 끌어서 옮기고, 클릭하면 닫는다.
    /// 창은 작업 영역을 덮지만 투명해서, 이미지 밖은 뒤가 보이고 클릭도 뒤로 지나간다.
    /// 활성화되지 않는 창이라 키보드는 계속 주인 창이 받는다.
    /// </summary>
    public sealed class ImageViewer
    {
        const double ZoomStep = 1.2, MaxZoom = 16, MaxInitialZoom = 2;
        const double InitialShare = 0.8, KeepVisible = 60;
        const double ClickSlack = 4;
        static readonly TimeSpan SharpenAfter = TimeSpan.FromMilliseconds(150);

        readonly Window owner;
        readonly Canvas canvas = new Canvas { ClipToBounds = true };
        readonly Image image = new Image { Stretch = Stretch.Fill };
        readonly MatrixTransform placement = new MatrixTransform();
        readonly DispatcherTimer sharpen;
        readonly Action<Exception> failed;

        // 숨긴 창도 화면 크기의 버퍼를 계속 쥐므로 열 때마다 만들고 닫으면 없앤다.
        Window window;
        Row row;
        BitmapSource bitmap;
        // zoom은 이미지 1px이 화면 몇 px인지다. x, y는 이미지 왼쪽 위의 자리(DIP)다.
        double zoom, fitZoom, x, y;
        bool adjusted;
        Point pressedAt, draggedTo;
        bool dragging;

        /// <summary>이미지를 클릭해 닫으려 한다.</summary>
        public event Action Dismissed;

        public ImageViewer(Window owner, Action<Exception> failed)
        {
            this.owner = owner;
            this.failed = failed;
            image.RenderTransform = placement;
            AutomationProperties.SetAutomationId(image, "FullPicture");
            canvas.Children.Add(image);

            sharpen = new DispatcherTimer { Interval = SharpenAfter };
            sharpen.Tick += (s, e) => { sharpen.Stop(); RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality); };

            canvas.SizeChanged += (s, e) => { if (bitmap != null && !adjusted) Fit(); };
            canvas.MouseWheel += (s, e) => { e.Handled = true; Zoom(e); };
            canvas.MouseLeftButtonDown += OnPressed;
            canvas.MouseMove += OnMoved;
            canvas.MouseLeftButtonUp += OnReleased;
        }

        public bool IsOpen { get { return window != null; } }

        /// <summary>이미 열려 있으면 이미지만 바꾼다.</summary>
        public async void Show(Row next)
        {
            if (row == next) return;
            row = next;
            Clear();
            if (window == null) Open();
            try
            {
                var loaded = (BitmapSource)await Task.Run(() => next.LoadFullPicture());
                if (row != next) return;
                if (loaded == null)
                {
                    Hide();
                    return;
                }
                bitmap = loaded;
                image.Source = loaded;
                Fit();
            }
            catch (Exception e)
            {
                failed(e);
                if (row == next) Hide();
            }
        }

        void Open()
        {
            IntPtr ownerHandle = new WindowInteropHelper(owner).Handle;
            window = new Window
            {
                Title = "Trove 이미지",
                Content = canvas,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = null,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                WindowStartupLocation = WindowStartupLocation.Manual,
                UseLayoutRounding = true,
            };
            IntPtr handle = new WindowInteropHelper(window) { Owner = ownerHandle }.EnsureHandle();
            WindowPlacement.StyleOverlay(handle);
            HwndSource.FromHwnd(handle).AddHook(StayInactive);
            WindowPlacement.CoverWorkAreaOf(ownerHandle, handle);
            window.Show();
            // 숨은 창은 DPI가 바뀌었다는 알림을 보인 뒤에야 받기도 한다.
            WindowPlacement.CoverWorkAreaOf(ownerHandle, handle);
        }

        public void Hide()
        {
            if (window == null) return;
            canvas.ReleaseMouseCapture();
            var closing = window;
            window = null;
            row = null;
            Clear();
            sharpen.Stop();
            closing.Content = null;
            closing.Close();
        }

        void Clear()
        {
            bitmap = null;
            image.Source = null;
            adjusted = false;
        }

        // 활성화되면 주인 창이 비활성화되어 함께 닫힌다.
        static IntPtr StayInactive(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            const int WmMouseActivate = 0x21, NoActivate = 3;
            if (msg != WmMouseActivate) return IntPtr.Zero;
            handled = true;
            return new IntPtr(NoActivate);
        }

        void Fit()
        {
            double scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            image.Width = bitmap.PixelWidth / scale;
            image.Height = bitmap.PixelHeight / scale;
            fitZoom = Math.Min(MaxInitialZoom, InitialShare * Math.Min(canvas.ActualWidth / image.Width, canvas.ActualHeight / image.Height));
            zoom = fitZoom;
            x = (canvas.ActualWidth - image.Width * zoom) / 2;
            y = (canvas.ActualHeight - image.Height * zoom) / 2;
            Place();
        }

        public void Zoom(MouseWheelEventArgs e)
        {
            if (bitmap == null) return;
            adjusted = true;
            var at = e.GetPosition(canvas);
            double smallest = Math.Min(fitZoom, 1) / 2;
            double next = Math.Max(smallest, Math.Min(MaxZoom, zoom * Math.Pow(ZoomStep, e.Delta / (double)Mouse.MouseWheelDeltaForOneLine)));
            // 커서 아래의 점이 제자리에 있게 한다.
            x = at.X - (at.X - x) * next / zoom;
            y = at.Y - (at.Y - y) * next / zoom;
            zoom = next;
            Place();
        }

        void Place()
        {
            x = Inside(x, image.Width * zoom, canvas.ActualWidth);
            y = Inside(y, image.Height * zoom, canvas.ActualHeight);
            // 소프트웨어 렌더링이라 움직이는 동안은 빠른 보간을 쓰고, 멈추면 선명하게 다시 그린다.
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.LowQuality);
            sharpen.Stop();
            sharpen.Start();
            placement.Matrix = new Matrix(zoom, 0, 0, zoom, x, y);
        }

        /// <summary>어디로 끌어도 다시 잡을 수 있게 일부는 화면 안에 남긴다.</summary>
        static double Inside(double at, double size, double area)
        {
            double visible = Math.Min(KeepVisible, size);
            return Math.Max(visible - size, Math.Min(area - visible, at));
        }

        void OnPressed(object sender, MouseButtonEventArgs e)
        {
            pressedAt = draggedTo = e.GetPosition(canvas);
            dragging = false;
            canvas.CaptureMouse();
        }

        void OnMoved(object sender, MouseEventArgs e)
        {
            if (!canvas.IsMouseCaptured || bitmap == null) return;
            var at = e.GetPosition(canvas);
            if (!dragging && (at - pressedAt).Length < ClickSlack) return;
            dragging = adjusted = true;
            x += at.X - draggedTo.X;
            y += at.Y - draggedTo.Y;
            draggedTo = at;
            Place();
        }

        void OnReleased(object sender, MouseButtonEventArgs e)
        {
            if (!canvas.IsMouseCaptured) return;
            canvas.ReleaseMouseCapture();
            if (!dragging && Dismissed != null) Dismissed();
        }
    }
}
