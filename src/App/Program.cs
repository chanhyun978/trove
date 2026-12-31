using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Trove
{
    static class Program
    {
        const string DataDirOption = "--data-dir";
        const string Name = "Trove";
        const int LargeText = 100 * 1000;
        static readonly int[] HotkeyKeys = { 'V', 'F', 'Z' };
        static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(3);

        [STAThread]
        static int Main(string[] args)
        {
            // 하드웨어 렌더링은 그래픽 드라이버를 통째로 올려 메모리를 수십 MB 더 쓴다. 이 창에는 필요 없다.
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            int option = Array.IndexOf(args, DataDirOption);
            bool custom = option >= 0 && option + 1 < args.Length;
            string dataDir = Path.GetFullPath(custom ? args[option + 1]
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name)).TrimEnd('\\');

            bool first;
            using (new Mutex(true, MutexName(dataDir), out first))
            {
                if (!first) return 0;
                Directory.CreateDirectory(dataDir);
                var log = new Log(Path.Combine(dataDir, "trove.log"));
                AppDomain.CurrentDomain.UnhandledException += (s, e) => log.Write(e.ExceptionObject);
                TaskScheduler.UnobservedTaskException += (s, e) => { log.Write(e.Exception); e.SetObserved(); };
                try
                {
                    string command = "\"" + Assembly.GetExecutingAssembly().Location + "\"" + (custom ? " " + DataDirOption + " \"" + dataDir + "\"" : "");
                    Run(dataDir, new Autostart(command), log);
                    return 0;
                }
                catch (Exception e)
                {
                    log.Write(e);
                    MessageBox.Show("Trove를 시작하지 못했습니다.\n\n" + e.Message, Name, MessageBoxButton.OK, MessageBoxImage.Error);
                    return 1;
                }
            }
        }

        static string MutexName(string dataDir)
        {
            using (var sha = SHA256.Create())
                return @"Local\Trove-" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(dataDir.ToUpperInvariant()))).Replace("-", "");
        }

        static void Run(string dataDir, Autostart autostart, Log log)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) => { log.Write(e.Exception); e.Handled = true; };

            using (var db = new Database(Path.Combine(dataDir, "trove.db")))
            using (var everything = new EverythingClient())
            {
                var history = new ClipHistory(db);
                var ranking = new FolderRanking(db);
                ClipboardMode clips = null;
                using (var trimmer = new MemoryTrimmer(() => { if (clips != null) clips.ReleasePictures(); }))
                using (var clipboard = new ClipboardService((content, now) =>
                {
                    history.Record(content, now);
                    if (content.Kind == ClipKind.Image || content.Text.Length > LargeText) trimmer.Request();
                }, log.Write))
                using (new ExplorerTracker(ranking, log.Write))
                {
                    // ModeId 순서이고 HotkeyKeys와 짝이 맞는다.
                    clips = new ClipboardMode(history, clipboard);
                    var folders = new FoldersMode(ranking, everything, clips.CopyText);
                    var modes = new IMode[] { clips, new FilesMode(everything, folders, clips.CopyText), folders };
                    var shortcuts = HotkeyKeys.Select(k => "Win+" + (char)k).ToArray();
                    var popup = new Popup(modes, shortcuts, clips.CopyText, log.Write);
                    popup.Closed += trimmer.Request;
                    popup.Prepare();
                    trimmer.Request();

                    using (var tray = new Tray(modes, shortcuts, popup.Toggle, autostart, paused => clipboard.Paused = paused, app.Shutdown))
                    using (new KeyboardHook(HotkeyKeys, key => app.Dispatcher.BeginInvoke(new Action(() => popup.Toggle((ModeId)Array.IndexOf(HotkeyKeys, key))))))
                    {
                        popup.PasteFailed += () => tray.Notify("이전 창으로 돌아가지 못해 붙여넣지 않았습니다. 클립보드에는 올려 두었습니다.");
                        app.Run();
                    }
                    clipboard.WhenRecorded.Wait(ExitWait);
                }
                ImageThread.Stop();
            }
        }
    }

    public sealed class Log
    {
        readonly string path;
        readonly object gate = new object();

        public Log(string path)
        {
            this.path = path;
        }

        public void Write(object error)
        {
            lock (gate)
            {
                try { File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + error + Environment.NewLine); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
