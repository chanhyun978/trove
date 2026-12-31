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
    /// 이미지만 그림자와 얇은 선을 둘러 크게 띄운다. 휠로 크기를 바꾸고, 끌어서 옮기고, 클릭하면 닫는다.
    /// 창은 작업 영역을 덮지만 투명해서, 이미지 밖은 뒤가 보이고 클릭도 뒤로 지나간다.
    /// 활성화되지 않는 창이라 키보드는 계속 주인 창이 받는다.
    /// </summary>
    public sealed class ImageViewer
    {
        const double ZoomStep = 1.2, MaxZoom = 16, MaxInitialZoom = 2;
        const double InitialShare = 0.8, KeepVisible = 60;
        const double ClickSlack = 4, CornerRadius = 8;
        static readonly TimeSpan SharpenAfter = TimeSpan.FromMilliseconds(150);

        readonly Window owner;
        readonly Canvas canvas = new Canvas { ClipToBounds = true };
        readonly Image image = new Image { Stretch = Stretch.Fill };
        readonly Outline shadow = new Outline(DrawShadow), edge = new Outline(DrawEdge) { IsHitTestVisible = false };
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
        /// <summary>열리거나 닫혔다.</summary>
        public event Action Toggled;
        /// <summary>이미지를 열 수 없어 닫았다.</summary>
        public event Action Unreadable;

        public ImageViewer(Window owner, Action<Exception> failed)
        {
            this.owner = owner;
            this.failed = failed;
            image.RenderTransform = placement;
            AutomationProperties.SetAutomationId(image, "FullPicture");
            canvas.Children.Add(shadow);
            canvas.Children.Add(image);
            canvas.Children.Add(edge);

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
                    if (Unreadable != null) Unreadable();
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
            if (Toggled != null) Toggled();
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
            if (Toggled != null) Toggled();
        }

        void Clear()
        {
            bitmap = null;
            image.Source = null;
            shadow.Around(Rect.Empty);
            edge.Around(Rect.Empty);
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
            double scale = VisualTreeHelper.GetDpi(canvas).DpiScaleX;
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
            Zoom(e.GetPosition(canvas), e.Delta / (double)Mouse.MouseWheelDeltaForOneLine);
        }

        /// <summary>화면 가운데를 기준으로 키우거나 줄인다.</summary>
        public void Zoom(double steps)
        {
            Zoom(new Point(canvas.ActualWidth / 2, canvas.ActualHeight / 2), steps);
        }

        /// <summary>처음 크기와 자리로 되돌린다.</summary>
        public void ResetZoom()
        {
            if (bitmap == null) return;
            adjusted = false;
            Fit();
        }

        void Zoom(Point at, double steps)
        {
            if (bitmap == null) return;
            adjusted = true;
            double smallest = Math.Min(fitZoom, 1) / 2;
            double next = Math.Max(smallest, Math.Min(MaxZoom, zoom * Math.Pow(ZoomStep, steps)));
            // at에 있는 점이 제자리에 있게 한다.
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
            // 변환 전 좌표로 자르므로 배율로 나눠야 모서리가 늘 같은 크기로 보인다.
            image.Clip = new RectangleGeometry(new Rect(0, 0, image.Width, image.Height), CornerRadius / zoom, CornerRadius / zoom);
            var bounds = new Rect(x, y, image.Width * zoom, image.Height * zoom);
            shadow.Around(bounds);
            edge.Around(bounds);
        }

        /// <summary>어디로 끌어도 다시 잡을 수 있게 일부는 화면 안에 남긴다.</summary>
        static double Inside(double at, double size, double area)
        {
            double visible = Math.Min(KeepVisible, size);
            return Math.Max(visible - size, Math.Min(area - visible, at));
        }

        // DropShadowEffect는 소프트웨어 렌더링에서 화면 크기의 흐림 효과를 매번 계산해 휠이 느려진다.
        // 옅은 선을 점점 넓게 겹쳐 같은 모양을 만든다.
        static void DrawShadow(DrawingContext g, Rect bounds, double pixel)
        {
            const int Layers = 36;
            const double Spread = 40, Drop = 9, Inner = 12;
            var brush = new SolidColorBrush(Color.FromArgb(2, 0, 0, 0));
            brush.Freeze();
            bounds.Offset(0, Drop);
            for (int i = 1; i <= Layers; i++)
            {
                double outer = Spread * Math.Pow(i / (double)Layers, 1.9);
                double middle = (outer - Inner) / 2;
                DrawRing(g, brush, outer + Inner, bounds, middle);
            }
        }

        // 어두운 선은 밝은 배경에서, 밝은 선은 어두운 배경에서 경계를 보여준다.
        static void DrawEdge(DrawingContext g, Rect bounds, double pixel)
        {
            DrawRing(g, new SolidColorBrush(Color.FromArgb(110, 0, 0, 0)), pixel, bounds, pixel / 2);
            DrawRing(g, new SolidColorBrush(Color.FromArgb(95, 255, 255, 255)), pixel, bounds, -pixel / 2);
        }

        static void DrawRing(DrawingContext g, Brush brush, double thickness, Rect bounds, double outset)
        {
            // 아주 작게 줄인 이미지에서 안쪽으로 뒤집히지 않게 한다.
            outset = Math.Max(outset, -Math.Min(bounds.Width, bounds.Height) / 2);
            bounds.Inflate(outset, outset);
            double radius = Math.Max(0, CornerRadius + outset);
            g.DrawRoundedRectangle(null, new Pen(brush, thickness), bounds, radius, radius);
        }

        /// <summary>이미지 둘레에 그리는 장식. 자리가 바뀔 때마다 다시 그린다.</summary>
        sealed class Outline : FrameworkElement
        {
            readonly Action<DrawingContext, Rect, double> draw;
            Rect bounds = Rect.Empty;

            public Outline(Action<DrawingContext, Rect, double> draw)
            {
                this.draw = draw;
            }

            public void Around(Rect next)
            {
                bounds = next;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext g)
            {
                if (!bounds.IsEmpty) draw(g, bounds, 1 / VisualTreeHelper.GetDpi(this).DpiScaleX);
            }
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
