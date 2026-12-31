using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace Trove
{
    public sealed class ClipboardMode : IMode
    {
        const int PreviewLength = 200;
        const int CaptureWaitMs = 300;
        const int PictureWidth = 320, PictureHeight = 128;
        // 미리보기 칸(약 400×400)을 200% 배율에서도 채운다.
        const int LargePictureSize = 800;
        // 확대해서 볼 수 있게 원본 크기로 읽되, 지나치게 큰 이미지만 줄인다.
        const int FullPictureSize = 8000;
        const int MaxCachedPictures = 40;
        const int MaxPreviewLength = 1500;
        const string TextGlyph = "\uE8E4";

        readonly ClipHistory history;
        readonly ClipboardService clipboard;
        readonly ConcurrentDictionary<long, ImageSource> pictures = new ConcurrentDictionary<long, ImageSource>();

        public ClipboardMode(ClipHistory history, ClipboardService clipboard)
        {
            this.history = history;
            this.clipboard = clipboard;
        }

        public ModeId Id { get { return ModeId.Clipboard; } }
        public string Title { get { return "클립보드"; } }
        public string Hint { get { return "Enter 붙여넣기 · Ctrl+Y 복사만 · Space 이미지 · Shift+Delete 삭제 · Ctrl+[ 명령"; } }

        public void Opened() { }

        public async Task<ResultPage> Search(string query, CancellationToken ct)
        {
            // 방금 복사한 큰 이미지가 아직 변환 중일 수 있다.
            await Task.WhenAny(clipboard.WhenRecorded, Task.Delay(CaptureWaitMs, ct));
            return await Task.Run(() => Find(query, ct), ct);
        }

        ResultPage Find(string query, CancellationToken ct)
        {
            var fuzzy = FuzzyQuery.Parse(query);
            var items = history.Items;
            var hits = new List<KeyValuePair<Clip, FuzzyMatch>>();
            foreach (var clip in items)
            {
                ct.ThrowIfCancellationRequested();
                var match = fuzzy.Match(clip.Text);
                if (match != null) hits.Add(new KeyValuePair<Clip, FuzzyMatch>(clip, match));
            }

            var now = DateTime.UtcNow;
            var rows = new List<Row>(hits.Count);
            // 안정 정렬이라 점수가 같으면 최근 순서가 남는다.
            foreach (var hit in hits.OrderByDescending(h => h.Value.Score))
            {
                ct.ThrowIfCancellationRequested();
                rows.Add(ToRow(hit.Key, hit.Value.Positions, now));
            }
            return new ResultPage
            {
                Rows = rows,
                Status = fuzzy.IsEmpty ? "기록 " + Format.Count(items.Count) + "개" : Format.Count(items.Count) + "개 중 " + Format.Count(rows.Count) + "개",
                EmptyText = items.Count == 0 ? "복사한 내용이 여기에 쌓입니다" : "맞는 기록이 없습니다",
            };
        }

        Row ToRow(Clip clip, int[] positions, DateTime now)
        {
            var text = new MarkedText(clip.Text, positions);
            Row row;
            switch (clip.Kind)
            {
                case ClipKind.Files:
                    int firstEnd = clip.Text.IndexOf('\n');
                    row = Row.ForPath(firstEnd < 0 ? text : text.Slice(0, firstEnd), false);
                    if (firstEnd < 0) PictureFiles.AddPreview(row, clip.Text, null);
                    if (firstEnd >= 0)
                        row.Title = new MarkedText(row.Title.Text + " 외 " + clip.Text.Count(c => c == '\n') + "개", row.Title.Positions);
                    break;
                case ClipKind.Image:
                    row = new Row { Title = text, IsPicture = true, LoadLargePicture = () => Decode(clip.Id, LargePictureSize, LargePictureSize) };
                    row.LoadFullPicture = () => Decode(clip.Id, FullPictureSize, FullPictureSize);
                    ImageSource cached;
                    if (pictures.TryGetValue(clip.Id, out cached)) row.Icon = cached;
                    else row.LoadPicture = () => LoadPicture(clip.Id);
                    break;
                default:
                    row = new Row { Title = text.Preview(PreviewLength), Glyph = TextGlyph };
                    break;
            }
            row.Meta = Format.Ago(clip.LastUsedUtc, now);
            row.LoadPreview = () => PreviewOf(clip);
            row.Item = clip;
            return row;
        }

        static Preview PreviewOf(Clip clip)
        {
            int lines = clip.Text.Count(c => c == '\n') + 1;
            switch (clip.Kind)
            {
                case ClipKind.Image: return new Preview { Info = clip.Text };
                case ClipKind.Files: return new Preview { Text = Head(clip.Text), Info = "파일 " + Format.Count(lines) + "개" };
                default: return new Preview { Text = Head(clip.Text), Info = Format.Count(clip.Text.Length) + "자 · " + Format.Count(lines) + "줄" };
            }
        }

        static string Head(string text)
        {
            return text.Length <= MaxPreviewLength ? text : text.Substring(0, MaxPreviewLength) + "…";
        }

        /// <summary>다시 만들 수 있는 썸네일을 버린다.</summary>
        public void ReleasePictures()
        {
            pictures.Clear();
        }

        ImageSource Decode(long id, int maxWidth, int maxHeight)
        {
            var content = history.Load(id);
            return content == null ? null : ClipboardImage.Thumbnail(content.Formats[ClipContent.Png], maxWidth, maxHeight);
        }

        ImageSource LoadPicture(long id)
        {
            var picture = Decode(id, PictureWidth, PictureHeight);
            if (picture == null) return null;
            if (pictures.Count >= MaxCachedPictures) pictures.Clear();
            pictures[id] = picture;
            return picture;
        }

        /// <summary>검색어나 경로 같은 글을 클립보드에 올리고, 기록 중이면 기록한다.</summary>
        public async Task<bool> CopyText(string text)
        {
            var content = ClipContent.OfText(text, new Dictionary<string, byte[]>());
            if (!await clipboard.Write(content)) return false;
            if (!clipboard.Paused) await Task.Run(() => history.Record(content, DateTime.UtcNow));
            return true;
        }

        public Task<Outcome> Activate(Row row, bool alternate)
        {
            return alternate ? Task.FromResult(Outcome.Ignored) : Reuse(row, Outcome.CloseAndPaste);
        }

        public Task<Outcome> Copy(Row row)
        {
            return Reuse(row, Outcome.Close);
        }

        async Task<Outcome> Reuse(Row row, Outcome done)
        {
            var clip = (Clip)row.Item;
            var content = await Task.Run(() => history.Load(clip.Id));
            if (content == null) return Outcome.Error("이미 지워진 항목입니다.");
            if (!await clipboard.Write(content)) return Outcome.CopyFailed;
            await Task.Run(() => history.Record(content, DateTime.UtcNow));
            return done;
        }

        public Outcome Step(Row row, int direction) { return Outcome.Page(direction); }
        public Outcome Back() { return Outcome.Ignored; }

        public Outcome Remove(Row row)
        {
            history.Delete(((Clip)row.Item).Id);
            return Outcome.Refresh;
        }
    }
}
