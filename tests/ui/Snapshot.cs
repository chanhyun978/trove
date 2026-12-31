using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Trove
{
    /// <summary>지어낸 데이터로 창을 그려 PNG로 남긴다. 화면에 창을 띄우지 않는다. 사용법: Trove.exe [출력 폴더]</summary>
    static class Snapshot
    {
        const double Scale = 1.5;

        sealed class FakeMode : IMode
        {
            public ModeId Id { get; set; }
            public string Title { get; set; }
            public string Hint { get; set; }
            public void Opened() { }
            public Task<ResultPage> Search(string query, CancellationToken ct) { return Task.FromResult(new ResultPage()); }
            public Task<Outcome> Activate(Row row, bool alternate) { return Task.FromResult(Outcome.Ignored); }
            public Task<Outcome> Copy(Row row) { return Task.FromResult(Outcome.Ignored); }
            public Outcome Step(Row row, int direction) { return Outcome.Ignored; }
            public Outcome Back() { return Outcome.Ignored; }
            public Outcome Remove(Row row) { return Outcome.Ignored; }
        }

        [STAThread]
        static void Main(string[] args)
        {
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            string output = Path.GetFullPath(args.Length > 0 ? args[0] : ".");
            Directory.CreateDirectory(output);
            foreach (bool dark in new[] { false, true })
            {
                string suffix = dark ? "-dark.png" : ".png";
                Render(Path.Combine(output, "clipboard" + suffix), dark, ModeId.Clipboard, "", Clips(), 0);
                Render(Path.Combine(output, "clipboard-image" + suffix), dark, ModeId.Clipboard, "", Clips(), 2);
                Render(Path.Combine(output, "files" + suffix), dark, ModeId.Files, "보고서", Files(), 1);
                Render(Path.Combine(output, "folders" + suffix), dark, ModeId.Folders, "", Folders(), 0);
            }
            RenderViewer(Path.Combine(output, "viewer.png"));
            ImageThread.Stop();
        }

        static ResultPage Clips()
        {
            const string Code = "def total(items):\n    \"\"\"장바구니 합계\"\"\"\n    return sum(i.price * i.count for i in items)\n\n\nprint(total(cart))";
            var texts = new[]
            {
                Code, "내일 오후 3시 회의실 B에서 봐요", "https://example.com/docs/getting-started", "docker compose up -d --build",
                "서울특별시 중구 세종대로 110", "SELECT id, name FROM users WHERE active = 1 ORDER BY name", "감사합니다. 확인 후 회신드리겠습니다.", "#0B756C",
            };
            var rows = texts.Select((t, i) => new Row
            {
                Title = new MarkedText(t).Preview(200),
                Glyph = "\uE8E4",
                Meta = i == 0 ? "방금" : i * 7 + "분 전",
                LoadPreview = () => new Preview { Text = t, Info = t.Length + "자 · " + (t.Count(c => c == '\n') + 1) + "줄" },
            }).ToList();
            var picture = Picture();
            rows.Insert(2, new Row
            {
                Title = new MarkedText("이미지 1600×900"),
                IsPicture = true,
                Icon = picture,
                Meta = "10분 전",
                LoadPreview = () => new Preview { Info = "이미지 1600×900" },
                LoadLargePicture = () => picture,
            });
            return new ResultPage { Rows = rows, Status = "기록 128개" };
        }

        static ImageSource Picture()
        {
            var drawing = new DrawingVisual();
            using (var g = drawing.RenderOpen())
            {
                g.DrawRectangle(new LinearGradientBrush(Color.FromRgb(20, 90, 110), Color.FromRgb(240, 170, 110), 90), null, new Rect(0, 0, 1600, 900));
                g.DrawEllipse(Brushes.LightYellow, null, new Point(1150, 420), 110, 110);
                g.DrawGeometry(new SolidColorBrush(Color.FromRgb(18, 50, 60)), null, Geometry.Parse("M0,900 L0,640 L420,380 L760,700 L1050,520 L1600,760 L1600,900 Z"));
            }
            var bitmap = new RenderTargetBitmap(1600, 900, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(drawing);
            bitmap.Freeze();
            return bitmap;
        }

        static ResultPage Files()
        {
            var rows = new[] { "보고서", "보고서 초안.docx", "분기 보고서.xlsx", "2026 보고서 최종.pdf", "보고서 그림.png" }.Select((n, i) => new Row
            {
                Title = new MarkedText(n, Enumerable.Range(n.IndexOf("보고서"), 3).ToArray()),
                Detail = new MarkedText(@"C:\Users\me\Documents\업무"),
                Meta = i == 0 ? "12월 3일" : (i * 1.4).ToString("0.0") + " MB  12월 " + (20 + i) + "일",
                Icon = ShellIcons.For(n, i == 0),
            }).ToList();
            return new ResultPage { Rows = rows, Status = "전체 5개" };
        }

        static ResultPage Folders()
        {
            var rows = new[] { "docs", "src", "tests", "README.md", "build.ps1" }
                .Select((n, i) => new Row { Title = new MarkedText(n), Icon = ShellIcons.For(n, i < 3) }).ToList();
            return new ResultPage { Rows = rows, Status = "항목 5개", Location = @"C:\Users\me\code\trove" };
        }

        static void Render(string path, bool dark, ModeId mode, string query, ResultPage page, int selected)
        {
            var modes = new IMode[]
            {
                new FakeMode { Id = ModeId.Clipboard, Title = "클립보드", Hint = new ClipboardMode(null, null).Hint },
                new FakeMode { Id = ModeId.Files, Title = "파일", Hint = new FilesMode(null, null, null).Hint },
                new FakeMode { Id = ModeId.Folders, Title = "폴더", Hint = new FoldersMode(null, null, null).Hint },
            };
            var popup = new Popup(modes, new[] { "Win+V", "Win+F", "Win+Z" }, null, e => Console.Error.WriteLine(e));
            var window = popup.Window;
            Theme.Apply(window.Resources, dark);
            Call(popup, "Select", ((ModeTab[])typeof(Popup).GetField("tabs", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(popup))[(int)mode]);
            Pump();
            Call(popup, "SetQuery", query);
            Call(popup, "Show", page, selected);

            // 창을 띄우지 않으려고 내용만 떼어 같은 자원과 글꼴 아래에서 그린다.
            var content = (UIElement)window.Content;
            window.Content = null;
            var host = new Border { Child = content, Width = window.Width, Height = window.Height, Resources = window.Resources, UseLayoutRounding = true };
            host.SetResourceReference(Border.BackgroundProperty, "Surface");
            host.SetResourceReference(TextElement.ForegroundProperty, "Text");
            TextElement.SetFontFamily(host, window.FontFamily);
            TextElement.SetFontSize(host, window.FontSize);
            var size = new Size(host.Width, host.Height);
            for (int i = 0; i < 2; i++)
            {
                host.Measure(size);
                host.Arrange(new Rect(size));
                host.UpdateLayout();
                Pump();
            }
            Save(host, size, path);
        }

        /// <summary>크게 띄운 이미지를 밝은 배경과 어두운 배경에 걸쳐 그린다.</summary>
        static void RenderViewer(string path)
        {
            var viewer = new ImageViewer(null, e => Console.Error.WriteLine(e));
            var canvas = (Canvas)Field(viewer, "canvas").GetValue(viewer);
            var halves = new LinearGradientBrush { EndPoint = new Point(1, 0) };
            halves.GradientStops.Add(new GradientStop(Color.FromRgb(250, 250, 250), 0.5));
            halves.GradientStops.Add(new GradientStop(Color.FromRgb(24, 26, 27), 0.5));
            var host = new Border { Child = canvas, Background = halves };
            var size = new Size(900, 580);
            host.Measure(size);
            host.Arrange(new Rect(size));
            Field(viewer, "bitmap").SetValue(viewer, Picture());
            ((Image)Field(viewer, "image").GetValue(viewer)).Source = Picture();
            Call(viewer, "Fit");
            host.UpdateLayout();
            Save(host, size, path);
        }

        static FieldInfo Field(object target, string name)
        {
            return target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        }

        static void Save(Visual host, Size size, string path)
        {
            var bitmap = new RenderTargetBitmap((int)(size.Width * Scale), (int)(size.Height * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
            bitmap.Render(host);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(path)) encoder.Save(file);
            Console.WriteLine(path);
        }

        static void Call(object target, string method, params object[] args)
        {
            target.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(target, args);
        }

        static void Pump()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
        }
    }
}
