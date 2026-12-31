using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Trove
{
    public sealed class FoldersMode : IMode
    {
        // 붙어서 맞는 폴더가 잘리지 않게 떨어져 맞는 폴더와 따로 묻는다.
        const int MaxFound = 3000;
        static readonly TimeSpan FindTimeout = TimeSpan.FromSeconds(1);
        // 프로그램이 만든 폴더 수십만 개가 결과를 덮지 않게 한다. 파일 검색에서는 찾을 수 있다.
        const string WithoutMachinery = @" !path:""\node_modules\"" !path:""\AppData\"" !path:""\Windows\"" !path:""\ProgramData\"" !path:""\."" !path:""\$""";

        readonly FolderBrowser browser;
        readonly EverythingClient everything;
        readonly FolderRanking ranking;
        readonly Func<string, Task<bool>> copy;
        string startAt;

        public FoldersMode(FolderRanking ranking, EverythingClient everything, Func<string, Task<bool>> copy)
        {
            this.everything = everything;
            this.copy = copy;
            this.ranking = ranking;
            browser = new FolderBrowser(ranking);
        }

        public ModeId Id { get { return ModeId.Folders; } }
        public string Title { get { return "폴더"; } }
        public string Hint { get { return "Enter 들어가기·열기 · Ctrl+Enter 탐색기 · Ctrl+H 위로 · Space 이미지 · Ctrl+[ 명령"; } }

        public void Opened()
        {
            browser.Reset();
            if (startAt != null) browser.Enter(startAt);
            startAt = null;
        }

        /// <summary>다음에 이 모드로 바뀔 때 자주 가는 목록 대신 이 폴더를 보여준다.</summary>
        public Outcome OpenAt(string path)
        {
            startAt = path;
            return Outcome.SwitchTo(Id);
        }

        public async Task<ResultPage> Search(string query, CancellationToken ct)
        {
            bool filtered = query.Trim().Length > 0;
            var now = DateTime.UtcNow;
            var view = await Task.Run(() => browser.List(query, now, ct), ct);
            if (view.Location != null || !filtered) return await Task.Run(() => ToPage(view, filtered), ct);

            var others = await FindAnywhere(FuzzyQuery.Parse(query), ct);
            return await Task.Run(() => ToPage(ranking.Search(query, now, others), view), ct);
        }

        /// <summary>PC 전체에서 맞을 만한 폴더. Everything이 없거나 늦으면 그때까지 찾은 것만 돌려준다.</summary>
        async Task<IEnumerable<string>> FindAnywhere(FuzzyQuery query, CancellationToken ct)
        {
            var asked = new[] { query.ToFolderWildcards(false), query.ToFolderWildcards(true) }.Where(q => q != null).Distinct().ToArray();
            if (asked.Length == 0 || !everything.IsRunning) return new string[0];
            var paths = new List<string>();
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(FindTimeout);
                try
                {
                    // Everything은 같은 창에서 새 질의가 오면 앞의 질의를 버린다. 동시에 묻지 않는다.
                    foreach (string q in asked)
                        paths.AddRange((await everything.Search(q + WithoutMachinery, MaxFound, limit.Token)).Files.Select(f => f.Path));
                }
                catch (IOException) { }
                catch (OperationCanceledException) { ct.ThrowIfCancellationRequested(); }
            }
            return paths;
        }

        static ResultPage ToPage(IReadOnlyList<RankedFolder> folders, FolderView view)
        {
            int visited = folders.Count(f => f.IsVisited);
            return new ResultPage
            {
                Rows = folders.Select(f =>
                {
                    var row = ToRow(new FolderEntry(f.Path, true, f.Positions), true);
                    if (f.IsVisited) row.Meta = "자주 가는 폴더";
                    return row;
                }).ToList(),
                Status = "자주 가는 폴더 " + Format.Count(visited) + "개, 그 밖에 " + Format.Count(folders.Count - visited) + "개",
                Notice = NoticeOf(view),
            };
        }

        static ResultPage ToPage(FolderView view, bool filtered)
        {
            bool ranked = view.Location == null;
            return new ResultPage
            {
                Rows = view.Entries.Select(e => ToRow(e, ranked)).ToList(),
                Selected = view.Selected,
                Location = view.Location,
                Status = (ranked ? "자주 가는 폴더 " : "항목 ") + Format.Count(view.Entries.Count) + "개",
                Notice = NoticeOf(view),
                EmptyText = filtered ? "맞는 항목이 없습니다" : ranked ? "탐색기에서 연 폴더가 여기에 쌓입니다" : "빈 폴더입니다",
            };
        }

        static string NoticeOf(FolderView view)
        {
            switch (view.Failure)
            {
                case FolderFailure.Vanished: return "없어진 폴더라 목록에서 지웠습니다: " + view.FailedPath;
                case FolderFailure.Unreadable: return "폴더를 열 수 없습니다: " + view.FailedPath;
                default: return null;
            }
        }

        static Row ToRow(FolderEntry entry, bool ranked)
        {
            var row = Row.ForPath(new MarkedText(entry.Path, entry.Positions), entry.IsFolder);
            if (!ranked) row.Detail = null;
            if (!entry.IsFolder) PictureFiles.AddPreview(row, entry.Path, null);
            row.Item = entry;
            return row;
        }

        public async Task<Outcome> Activate(Row row, bool alternate)
        {
            var entry = (FolderEntry)row.Item;
            if (entry.IsFolder && !alternate) return Enter(entry.Path);
            string linked = alternate ? null : await Shell.LinkedFolder(entry.Path);
            if (linked != null) return Enter(linked);
            string error = await (entry.IsFolder ? Shell.OpenFolder(entry.Path)
                : alternate ? Shell.Reveal(entry.Path)
                : Shell.OpenFile(entry.Path));
            return error == null ? Outcome.Close : Outcome.Error(error);
        }

        public async Task<Outcome> Copy(Row row)
        {
            return await copy(((FolderEntry)row.Item).Path) ? Outcome.Close : Outcome.CopyFailed;
        }

        public Outcome Step(Row row, int direction)
        {
            if (direction < 0) return Back();
            if (row == null) return Outcome.Ignored;
            var entry = (FolderEntry)row.Item;
            return entry.IsFolder ? Enter(entry.Path) : Outcome.Ignored;
        }

        Outcome Enter(string path)
        {
            browser.Enter(path);
            return Outcome.ClearQuery;
        }

        public Outcome Back()
        {
            return browser.Up() ? Outcome.ClearQuery : Outcome.Ignored;
        }

        public Outcome Remove(Row row)
        {
            if (browser.Location != null) return Outcome.Ignored;
            ranking.Forget(((FolderEntry)row.Item).Path);
            return Outcome.Refresh;
        }
    }
}
