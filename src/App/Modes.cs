using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace Trove
{
    public enum ModeId { Clipboard, Files, Folders }

    public interface IMode
    {
        ModeId Id { get; }
        string Title { get; }
        /// <summary>"키 설명"을 " · "로 이은 글.</summary>
        string Hint { get; }
        void Opened();
        Task<ResultPage> Search(string query, CancellationToken ct);
        Task<Outcome> Activate(Row row, bool alternate);
        /// <summary>붙여넣지 않고 클립보드에만 올린다. 파일과 폴더는 경로를 올린다.</summary>
        Task<Outcome> Copy(Row row);
        /// <param name="row">목록이 비어 있으면 null.</param>
        Outcome Step(Row row, int direction);
        Outcome Back();
        Outcome Remove(Row row);
    }

    public enum OutcomeKind { Ignored, Refresh, ClearQuery, Page, SwitchMode, Close, CloseAndPaste, Error }

    public sealed class Outcome
    {
        public static readonly Outcome Ignored = new Outcome { Kind = OutcomeKind.Ignored };
        public static readonly Outcome Refresh = new Outcome { Kind = OutcomeKind.Refresh };
        public static readonly Outcome ClearQuery = new Outcome { Kind = OutcomeKind.ClearQuery };
        public static readonly Outcome Close = new Outcome { Kind = OutcomeKind.Close };
        public static readonly Outcome CloseAndPaste = new Outcome { Kind = OutcomeKind.CloseAndPaste };
        public static Outcome Page(int direction) { return new Outcome { Kind = OutcomeKind.Page, Direction = direction }; }
        /// <summary>검색어를 비우고 다른 모드로 바꾼다.</summary>
        public static Outcome SwitchTo(ModeId mode) { return new Outcome { Kind = OutcomeKind.SwitchMode, Mode = mode }; }
        public static readonly Outcome CopyFailed = Error("다른 프로그램이 클립보드를 쓰고 있어 복사하지 못했습니다.");
        public static Outcome Error(string message) { return new Outcome { Kind = OutcomeKind.Error, Message = message }; }

        public OutcomeKind Kind { get; private set; }
        public int Direction { get; private set; }
        public ModeId Mode { get; private set; }
        public string Message { get; private set; }

        Outcome() { }
    }

    public sealed class ResultPage
    {
        public IReadOnlyList<Row> Rows = new Row[0];
        public int Selected;
        public string Status = "";
        /// <summary>null이면 경로 줄을 숨긴다.</summary>
        public string Location;
        /// <summary>null이 아니면 Status 대신 경고로 보여준다.</summary>
        public string Notice;
        public string EmptyText = "맞는 항목이 없습니다";
    }

    public sealed class Preview
    {
        public string Text = "";
        public string Info = "";
    }

    public sealed class Row
    {
        public MarkedText Title { get; set; }
        public MarkedText Detail { get; set; }
        public string Meta { get; set; }
        public ImageSource Icon { get; set; }
        /// <summary>셸 아이콘이 없는 항목에 쓰는 Segoe Fluent Icons 글자.</summary>
        public string Glyph { get; set; }
        public bool IsPicture { get; set; }
        public Func<ImageSource> LoadPicture { get; set; }
        /// <summary>null이면 미리보기를 띄우지 않는다. 고른 행에서만 부른다.</summary>
        public Func<Preview> LoadPreview { get; set; }
        public object Item { get; set; }

        /// <summary>화면에 보이는 행만, 비동기 바인딩으로 UI 스레드 밖에서 읽는다.</summary>
        public ImageSource Picture { get { return LoadPicture == null ? null : LoadPicture(); } }

        /// <summary>미리보기 칸에 맞는 큰 그림. 목록의 썸네일과 따로 읽는다.</summary>
        public Func<ImageSource> LoadLargePicture { get; set; }
        /// <summary>창 전체로 볼 때 쓰는 그림. null이면 크게 볼 수 없다.</summary>
        public Func<ImageSource> LoadFullPicture { get; set; }
        public ImageSource FullPicture { get { return LoadFullPicture == null ? null : LoadFullPicture(); } }
        public ImageSource PreviewPicture { get { return LoadLargePicture == null ? null : LoadLargePicture(); } }

        public override string ToString() { return Title.Text; }

        /// <summary>제목은 마지막 이름, 설명은 상위 폴더.</summary>
        public static Row ForPath(MarkedText path, bool isFolder)
        {
            int nameStart = FolderPath.NameStart(path.Text);
            return new Row
            {
                Title = path.Slice(nameStart, path.Text.Length - nameStart),
                Detail = nameStart == 0 ? null : path.Slice(0, FolderPath.Parent(path.Text).Length),
                Icon = ShellIcons.For(path.Text, isFolder),
            };
        }
    }

    public static class Format
    {
        static readonly string[] Units = { "B", "KB", "MB", "GB", "TB", "PB" };

        public static string Count(long n) { return n.ToString("N0"); }

        public static string Size(long bytes)
        {
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < Units.Length - 1) { value /= 1024; unit++; }
            return value.ToString(unit == 0 || value >= 100 ? "0" : "0.0") + " " + Units[unit];
        }

        public static string Ago(DateTime utc, DateTime nowUtc)
        {
            var age = nowUtc - utc;
            if (age < TimeSpan.FromMinutes(1)) return "방금";
            if (age < TimeSpan.FromHours(1)) return (int)age.TotalMinutes + "분 전";
            if (age < TimeSpan.FromDays(1)) return (int)age.TotalHours + "시간 전";
            if (age < TimeSpan.FromDays(7)) return (int)age.TotalDays + "일 전";
            return Date(utc, nowUtc);
        }

        public static string Date(DateTime utc, DateTime nowUtc)
        {
            var local = utc.ToLocalTime();
            return local.ToString(local.Year == nowUtc.ToLocalTime().Year ? "M월 d일" : "yyyy. M. d.");
        }
    }
}
