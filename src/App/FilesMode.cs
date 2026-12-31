using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Trove
{
    public sealed class FilesMode : IMode
    {
        const int MaxResults = 200;
        static readonly object StartEverything = new object();

        readonly EverythingClient everything;
        readonly FoldersMode folders;
        readonly Func<string, Task<bool>> copy;

        public FilesMode(EverythingClient everything, FoldersMode folders, Func<string, Task<bool>> copy)
        {
            this.copy = copy;
            this.folders = folders;
            this.everything = everything;
        }

        public ModeId Id { get { return ModeId.Files; } }
        public string Title { get { return "파일"; } }
        public string Hint { get { return "Enter 들어가기·열기 · Ctrl+Enter 탐색기 · Space 이미지 · Ctrl+Y 경로 복사 · Ctrl+[ 명령"; } }

        public void Opened() { }

        public async Task<ResultPage> Search(string query, CancellationToken ct)
        {
            if (!everything.IsRunning)
                return new ResultPage
                {
                    Rows = new[]
                    {
                        new Row
                        {
                            Title = new MarkedText("Everything이 실행 중이 아닙니다"),
                            Detail = new MarkedText("Enter를 누르면 시작"),
                            Glyph = "\uE7BA",
                            Item = StartEverything,
                        },
                    },
                };
            if (query.Trim().Length == 0) return new ResultPage { EmptyText = "찾을 파일 이름을 입력하세요" };

            FoundFiles found;
            try
            {
                found = await everything.Search(query, MaxResults, ct);
            }
            catch (IOException e)
            {
                return new ResultPage { Notice = e.Message };
            }
            var now = DateTime.UtcNow;
            return await Task.Run(() => new ResultPage
            {
                Rows = found.Files.Select(f => ToRow(f, now)).ToList(),
                Status = found.Total > found.Files.Count
                    ? "전체 " + Format.Count(found.Total) + "개 중 " + Format.Count(found.Files.Count) + "개"
                    : "전체 " + Format.Count(found.Total) + "개",
                EmptyText = "맞는 파일이 없습니다",
            }, ct);
        }

        static Row ToRow(FoundFile file, DateTime now)
        {
            string date = file.ModifiedUtc.HasValue ? Format.Date(file.ModifiedUtc.Value, now) : null;
            string size = file.IsFolder || file.Size < 0 ? null : Format.Size(file.Size);
            var row = new Row
            {
                Title = file.Name,
                Detail = file.Folder.Text.Length == 0 ? null : file.Folder,
                Meta = string.Join("  ", new[] { size, date }.Where(s => s != null)),
                Icon = ShellIcons.For(file.Path, file.IsFolder),
                Item = file,
            };
            if (!file.IsFolder) PictureFiles.AddPreview(row, file.Path, row.Meta.Replace("  ", " · "));
            return row;
        }

        public async Task<Outcome> Activate(Row row, bool alternate)
        {
            if (row.Item == StartEverything)
                return await everything.Start() ? Outcome.Refresh : Outcome.Error("Everything을 시작하지 못했습니다. 설치되어 있는지 확인하세요.");

            var file = (FoundFile)row.Item;
            if (!alternate)
            {
                string folder = file.IsFolder ? file.Path : await Shell.LinkedFolder(file.Path);
                if (folder != null) return folders.OpenAt(folder);
            }
            string error = await (file.IsFolder ? Shell.OpenFolder(file.Path)
                : alternate ? Shell.Reveal(file.Path)
                : Shell.OpenFile(file.Path));
            return error == null ? Outcome.Close : Outcome.Error(error);
        }

        public async Task<Outcome> Copy(Row row)
        {
            if (row.Item == StartEverything) return Outcome.Ignored;
            return await copy(((FoundFile)row.Item).Path) ? Outcome.Close : Outcome.CopyFailed;
        }

        public Outcome Step(Row row, int direction) { return Outcome.Page(direction); }
        public Outcome Back() { return Outcome.Ignored; }
        public Outcome Remove(Row row) { return Outcome.Ignored; }
    }
}
