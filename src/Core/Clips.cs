using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Trove
{
    public enum ClipKind { Text, Image, Files }

    public sealed class ClipContent
    {
        public const string Html = "HTML Format";
        public const string Rtf = "Rich Text Format";
        public const string Png = "PNG";

        public ClipKind Kind { get; private set; }
        public string Text { get; private set; }
        public IDictionary<string, byte[]> Formats { get; private set; }
        public string Key { get; private set; }

        ClipContent(ClipKind kind, string text, IDictionary<string, byte[]> formats, byte[] primary)
        {
            Kind = kind;
            Text = text;
            Formats = formats;
            using (var sha = SHA256.Create())
                Key = kind + ":" + BitConverter.ToString(sha.ComputeHash(primary)).Replace("-", "");
        }

        /// <param name="rich">Html, Rtf 원본. 없으면 빈 사전.</param>
        public static ClipContent OfText(string text, IDictionary<string, byte[]> rich)
        {
            return new ClipContent(ClipKind.Text, text, rich, Encoding.Unicode.GetBytes(text));
        }

        public static ClipContent OfImage(byte[] png, int width, int height)
        {
            var formats = new Dictionary<string, byte[]> { { Png, png } };
            return new ClipContent(ClipKind.Image, "이미지 " + width + "×" + height, formats, png);
        }

        public static ClipContent OfFiles(IEnumerable<string> paths)
        {
            string text = string.Join("\n", paths);
            return new ClipContent(ClipKind.Files, text, new Dictionary<string, byte[]>(), Encoding.Unicode.GetBytes(text));
        }

        internal static ClipContent Stored(ClipKind kind, string text, IDictionary<string, byte[]> formats)
        {
            return new ClipContent(kind, text, formats, kind == ClipKind.Image ? formats[Png] : Encoding.Unicode.GetBytes(text));
        }

        public string[] FilePaths { get { return Text.Split('\n'); } }
    }

    public sealed class Clip
    {
        public long Id { get; private set; }
        public ClipKind Kind { get; private set; }
        public string Text { get; private set; }
        public DateTime LastUsedUtc { get; private set; }

        public Clip(long id, ClipKind kind, string text, DateTime lastUsedUtc)
        {
            Id = id;
            Kind = kind;
            Text = text;
            LastUsedUtc = lastUsedUtc;
        }
    }

    /// <summary>최근 사용 순 기록. 같은 Key는 항상 한 항목이다. 여러 스레드에서 불러도 된다.</summary>
    public sealed class ClipHistory
    {
        public const int MaxClips = 5000;
        public const int MaxImages = 200;

        readonly object gate = new object();
        readonly Database db;
        volatile ReadOnlyCollection<Clip> items;

        public ClipHistory(Database db)
        {
            this.db = db;
            var loaded = new List<Clip>();
            db.Query("SELECT id, kind, text, used FROM clips ORDER BY used DESC", r =>
            {
                loaded.Add(new Clip(r.Int(0), (ClipKind)r.Int(1), r.Text(2), new DateTime(r.Int(3), DateTimeKind.Utc)));
            });
            items = loaded.AsReadOnly();
        }

        /// <summary>변하지 않는 스냅샷. 최근 사용한 것이 앞이다.</summary>
        public IReadOnlyList<Clip> Items { get { return items; } }

        public Clip Record(ClipContent content, DateTime now)
        {
            lock (gate)
            {
                // used가 유일한 정렬 기준이라 시계가 뒤로 가도 맨 위가 가장 커야 한다.
                if (items.Count > 0 && now <= items[0].LastUsedUtc) now = items[0].LastUsedUtc.AddTicks(1);

                Clip clip = null;
                List<Clip> kept = null;
                db.InTransaction(() =>
                {
                    long id = 0;
                    db.Query("SELECT id FROM clips WHERE key=?", r => { id = r.Int(0); }, content.Key);
                    if (id == 0)
                    {
                        db.Run("INSERT INTO clips(key, kind, text, used) VALUES(?,?,?,?)", content.Key, (int)content.Kind, content.Text, now.Ticks);
                        id = db.LastInsertId();
                        SaveFormats(id, content);
                    }
                    else
                    {
                        db.Run("UPDATE clips SET used=? WHERE id=?", now.Ticks, id);
                        // 이미지는 Key가 같으면 PNG도 같다. 텍스트는 서식이 달라졌을 수 있다.
                        if (content.Kind == ClipKind.Text)
                        {
                            db.Run("DELETE FROM clip_formats WHERE clip_id=?", id);
                            SaveFormats(id, content);
                        }
                    }

                    clip = new Clip(id, content.Kind, content.Text, now);
                    kept = new List<Clip>(items.Count + 1) { clip };
                    int images = clip.Kind == ClipKind.Image ? 1 : 0;
                    foreach (var old in items)
                    {
                        if (old.Id == id) continue;
                        bool isImage = old.Kind == ClipKind.Image;
                        if (kept.Count >= MaxClips || (isImage && images >= MaxImages))
                        {
                            db.Run("DELETE FROM clips WHERE id=?", old.Id);
                            continue;
                        }
                        if (isImage) images++;
                        kept.Add(old);
                    }
                });
                items = kept.AsReadOnly();
                return clip;
            }
        }

        void SaveFormats(long id, ClipContent content)
        {
            foreach (var format in content.Formats)
                db.Run("INSERT INTO clip_formats(clip_id, name, data) VALUES(?,?,?)", id, format.Key, format.Value);
        }

        /// <summary>그사이 지워진 항목이면 null.</summary>
        public ClipContent Load(long id)
        {
            var clip = items.FirstOrDefault(c => c.Id == id);
            if (clip == null) return null;
            var formats = new Dictionary<string, byte[]>();
            db.Query("SELECT name, data FROM clip_formats WHERE clip_id=?", r => { formats[r.Text(0)] = r.Blob(1); }, id);
            if (clip.Kind == ClipKind.Image && !formats.ContainsKey(ClipContent.Png)) return null;
            return ClipContent.Stored(clip.Kind, clip.Text, formats);
        }

        public void Delete(long id)
        {
            lock (gate)
            {
                db.Run("DELETE FROM clips WHERE id=?", id);
                items = items.Where(c => c.Id != id).ToList().AsReadOnly();
            }
        }
    }
}
