using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Trove.Tests
{
    static class ClipTests
    {
        static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        static ClipContent Text(string text) { return ClipContent.OfText(text, new Dictionary<string, byte[]>()); }
        static ClipContent Image(int seed) { return ClipContent.OfImage(BitConverter.GetBytes(seed), 640, 480); }
        static string[] Texts(ClipHistory h) { return h.Items.Select(c => c.Text).ToArray(); }

        [Test]
        public static void RecordAgainMovesToTopWithoutDuplicate()
        {
            using (var dir = new TempFolder())
            using (var db = new Database(dir.File("t.db")))
            {
                var history = new ClipHistory(db);
                long first = history.Record(Text("a"), T0).Id;
                history.Record(Text("b"), T0.AddMinutes(1));
                history.Record(Text("c"), T0.AddMinutes(2));

                var again = history.Record(history.Load(first), T0.AddMinutes(3));

                Check.Equal(first, again.Id);
                Check.Equal(T0.AddMinutes(3), again.LastUsedUtc);
                Check.Sequence(new[] { "a", "c", "b" }, Texts(history));
            }
        }

        [Test]
        public static void SameTextInDifferentKindsIsNotTheSameClip()
        {
            using (var dir = new TempFolder())
            using (var db = new Database(dir.File("t.db")))
            {
                var history = new ClipHistory(db);
                history.Record(Text(@"C:\a"), T0);
                history.Record(ClipContent.OfFiles(new[] { @"C:\a" }), T0);
                Check.Sequence(new[] { ClipKind.Files, ClipKind.Text }, history.Items.Select(c => c.Kind));
            }
        }

        [Test]
        public static void SurvivesReopen()
        {
            using (var dir = new TempFolder())
            {
                string path = dir.File("한글 이름.db");
                var html = Encoding.UTF8.GetBytes("<b>안녕</b>");
                using (var db = new Database(path))
                {
                    var history = new ClipHistory(db);
                    history.Record(ClipContent.OfText("안녕\n😀", new Dictionary<string, byte[]> { { ClipContent.Html, html } }), T0);
                    history.Record(Image(7), T0);
                    history.Record(ClipContent.OfFiles(new[] { @"C:\가.txt", @"C:\나.txt" }), T0);
                    history.Record(Text("removed"), T0);
                    history.Delete(history.Items[0].Id);
                    history.Record(history.Load(history.Items[2].Id), T0);
                }
                using (var db = new Database(path))
                {
                    var history = new ClipHistory(db);
                    Check.Sequence(new[] { ClipKind.Text, ClipKind.Files, ClipKind.Image }, history.Items.Select(c => c.Kind));
                    var text = history.Load(history.Items[0].Id);
                    Check.Equal("안녕\n😀", text.Text);
                    Check.Sequence(html, text.Formats[ClipContent.Html]);
                    Check.Sequence(new[] { @"C:\가.txt", @"C:\나.txt" }, history.Load(history.Items[1].Id).FilePaths);
                    Check.Sequence(BitConverter.GetBytes(7), history.Load(history.Items[2].Id).Formats[ClipContent.Png]);
                }
            }
        }

        [Test]
        public static void LoadOfDeletedClipIsNull()
        {
            using (var dir = new TempFolder())
            using (var db = new Database(dir.File("t.db")))
            {
                var history = new ClipHistory(db);
                long id = history.Record(Text("a"), T0).Id;
                Check.Equal("a", history.Load(id).Text);
                history.Delete(id);
                Check.Equal(null, history.Load(id));
            }
        }

        [Test]
        public static void KeepsNewest5000Clips()
        {
            using (var dir = new TempFolder())
            {
                using (var db = new Database(dir.File("t.db")))
                {
                    var history = new ClipHistory(db);
                    for (int i = 0; i < 5002; i++) history.Record(Text("clip " + i), T0.AddSeconds(i));
                    Check.Equal(5000, history.Items.Count);
                    Check.Equal("clip 5001", history.Items[0].Text);
                    Check.Equal("clip 2", history.Items[4999].Text);
                }
                using (var db = new Database(dir.File("t.db")))
                    Check.Equal(5000, new ClipHistory(db).Items.Count);
            }
        }

        [Test]
        public static void KeepsNewest200Images()
        {
            using (var dir = new TempFolder())
            using (var db = new Database(dir.File("t.db")))
            {
                var history = new ClipHistory(db);
                history.Record(Text("old text"), T0);
                long oldest = history.Record(Image(0), T0.AddSeconds(1)).Id;
                long second = history.Record(Image(1), T0.AddSeconds(2)).Id;
                for (int i = 2; i < 201; i++) history.Record(Image(i), T0.AddSeconds(i + 1));

                Check.Equal(200, history.Items.Count(c => c.Kind == ClipKind.Image));
                Check.Equal(null, history.Load(oldest));
                Check.Equal(second, history.Items[199].Id);
                Check.Equal("old text", history.Items[200].Text);
                long blobs = -1;
                db.Query("SELECT count(*) FROM clip_formats", r => blobs = r.Int(0));
                Check.Equal(200L, blobs);
            }
        }

        [Test]
        public static void PngIgnoresAllocationPadding()
        {
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
            var parsed = PngData.Parse(png.Concat(new byte[] { 1, 2, 3 }).ToArray());
            Check.Sequence(png, parsed.Bytes);
            Check.Equal(1, parsed.Width);
            Check.Equal(1, parsed.Height);
            Check.Equal(null, PngData.Parse(png.Take(png.Length - 4).ToArray()));
            Check.Equal(null, PngData.Parse(new byte[100]));
        }
    }
}
