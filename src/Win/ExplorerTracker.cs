using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Trove
{
    /// <summary>탐색기 창에 새로 나타난 폴더를 1초마다 알린다. 셸 COM이 멈춰도 이 스레드만 멈춘다.</summary>
    public sealed class ExplorerTracker : IDisposable
    {
        const string FrequentFolders = "shell:::{3936E9E4-D92C-4EEE-A85A-BC16D5EA0819}";
        static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly FolderRanking ranking;
        readonly Action<Exception> failed;

        public ExplorerTracker(FolderRanking ranking, Action<Exception> failed)
        {
            this.ranking = ranking;
            this.failed = failed;
            var thread = new Thread(Loop) { Name = "Trove.Explorer", IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        void Loop()
        {
            // Trove를 켤 때 이미 열려 있던 창은 새 방문이 아니다.
            HashSet<Tuple<int, string>> known = null;
            string lastError = null;
            do
            {
                try
                {
                    if (known == null && ranking.IsEmpty) Seed();
                    var open = OpenFolders();
                    if (known != null)
                        foreach (var entry in open.Where(e => !known.Contains(e))) ranking.Visit(entry.Item2, DateTime.UtcNow);
                    known = open;
                    lastError = null;
                }
                catch (Exception e)
                {
                    // 탐색기가 다시 시작하는 동안 매초 실패한다. 같은 오류는 한 번만 남긴다.
                    if (e.Message != lastError) failed(e);
                    lastError = e.Message;
                }
            }
            while (!stop.WaitOne(Interval));
        }

        void Seed()
        {
            var now = DateTime.UtcNow;
            var paths = FrequentPaths();
            // 점수가 모두 같으므로 마지막 방문 시각으로 Windows의 순서를 지킨다.
            for (int i = 0; i < paths.Count; i++) ranking.Visit(paths[i], now.AddSeconds(-i));
        }

        static dynamic CreateShell()
        {
            return Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true));
        }

        public static List<string> FrequentPaths()
        {
            var paths = new List<string>();
            dynamic shell = CreateShell();
            try
            {
                dynamic folder = shell.NameSpace(FrequentFolders);
                if (folder == null) return paths;
                foreach (dynamic item in folder.Items())
                {
                    string path = item.Path;
                    if (path.Contains(@":\") || path.StartsWith(@"\\")) paths.Add(path);
                }
                return paths;
            }
            finally
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }

        /// <summary>(창, 폴더) 쌍. 탭은 창 핸들이 같고 경로가 다르다.</summary>
        public static HashSet<Tuple<int, string>> OpenFolders()
        {
            var open = new HashSet<Tuple<int, string>>();
            dynamic shell = CreateShell();
            dynamic windows = null;
            try
            {
                windows = shell.Windows();
                int count = windows.Count;
                for (int i = 0; i < count; i++)
                {
                    // 세는 사이 닫힌 창은 null이다.
                    dynamic window = windows.Item(i);
                    if (window == null) continue;
                    try
                    {
                        Uri location;
                        string url = window.LocationURL;
                        if (Uri.TryCreate(url, UriKind.Absolute, out location) && location.IsFile)
                            open.Add(Tuple.Create((int)window.HWND, FolderPath.Normalize(location.LocalPath)));
                    }
                    catch (COMException) { }
                    finally
                    {
                        Marshal.FinalReleaseComObject(window);
                    }
                }
                return open;
            }
            finally
            {
                if (windows != null) Marshal.FinalReleaseComObject(windows);
                Marshal.FinalReleaseComObject(shell);
            }
        }

        public void Dispose()
        {
            stop.Set();
        }
    }
}
