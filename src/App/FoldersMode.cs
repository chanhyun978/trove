using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Trove
{
    public sealed class FoldersMode : IMode
    {
        readonly FolderBrowser browser;
        readonly FolderRanking ranking;
        readonly Func<string, Task<bool>> copy;
        string startAt;

        public FoldersMode(FolderRanking ranking, Func<string, Task<bool>> copy)
        {
            this.copy = copy;
            this.ranking = ranking;
            browser = new FolderBrowser(ranking);
        }

        public ModeId Id { get { return ModeId.Folders; } }
        public string Title { get { return "폴더"; } }
        public string Hint { get { return "Enter 들어가기·열기 · Ctrl+Enter 탐색기에서 열기 · Ctrl+Y 경로 복사 · Ctrl+H 위로"; } }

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

        public Task<ResultPage> Search(string query, CancellationToken ct)
        {
            return Task.Run(() => ToPage(browser.List(query, DateTime.UtcNow, ct), query.Trim().Length > 0), ct);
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
                Notice = view.Failure == FolderFailure.Vanished ? "없어진 폴더라 목록에서 지웠습니다: " + view.FailedPath
                    : view.Failure == FolderFailure.Unreadable ? "폴더를 열 수 없습니다: " + view.FailedPath
                    : null,
                EmptyText = filtered ? "맞는 항목이 없습니다" : ranked ? "탐색기에서 연 폴더가 여기에 쌓입니다" : "빈 폴더입니다",
            };
        }

        static Row ToRow(FolderEntry entry, bool ranked)
        {
            var row = Row.ForPath(new MarkedText(entry.Path, entry.Positions), entry.IsFolder);
            if (!ranked) row.Detail = null;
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
