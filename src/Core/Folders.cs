using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Trove
{
    public static class FolderPath
    {
        /// <summary>같은 폴더가 한 가지 표기만 갖게 한다. 드라이브 루트만 역슬래시로 끝난다.</summary>
        public static string Normalize(string path)
        {
            path = path.Replace('/', '\\').TrimEnd('\\');
            return path.EndsWith(":") ? path + "\\" : path;
        }

        /// <summary>루트(C:\, \\서버\공유)면 null.</summary>
        public static string Parent(string path)
        {
            return Path.GetDirectoryName(path);
        }

        /// <summary>마지막 구성 요소가 시작하는 위치. 루트는 0이라 전체가 이름이다.</summary>
        public static int NameStart(string path)
        {
            return Parent(path) == null ? 0 : path.LastIndexOf('\\') + 1;
        }
    }

    public sealed class FolderVisit
    {
        public string Path { get; private set; }
        public double Rank { get; private set; }
        public DateTime LastVisitUtc { get; private set; }

        public FolderVisit(string path, double rank, DateTime lastVisitUtc)
        {
            Path = path;
            Rank = rank;
            LastVisitUtc = lastVisitUtc;
        }

        public double Frecency(DateTime now)
        {
            var age = now - LastVisitUtc;
            if (age <= TimeSpan.FromHours(1)) return Rank * 4;
            if (age <= TimeSpan.FromDays(1)) return Rank * 2;
            if (age <= TimeSpan.FromDays(7)) return Rank * 0.5;
            return Rank * 0.25;
        }
    }

    public sealed class RankedFolder
    {
        public string Path { get; private set; }
        public double Frecency { get; private set; }
        public bool IsVisited { get { return Frecency > 0; } }
        public int[] Positions { get; private set; }

        public RankedFolder(string path, double frecency, int[] positions)
        {
            Path = path;
            Frecency = frecency;
            Positions = positions;
        }
    }

    /// <summary>zoxide 방식의 방문 기록. 여러 스레드에서 불러도 된다.</summary>
    public sealed class FolderRanking
    {
        public const double MaxTotalRank = 10000;
        const double AgingFactor = 0.9;

        // frecency가 두 배일 때 얻는 점수. 글자 하나가 맞는 점수(16)와 같아, 자주 가는 폴더가 조금 덜 정확히 맞아도 앞선다.
        const double FrecencyWeight = 16;
        // 가 본 적 없는 폴더는 얕은 것부터 보여준다.
        const double DepthPenalty = 3;
        public const int MaxUnvisited = 200;

        /// <summary>큰 것이 앞이다. 상위 경로에서만 맞은 방문 기록은 우연히 맞은 것이 많아 맨 뒤로 보낸다.</summary>
        enum Tier { VisitedParent, UnvisitedName, VisitedName }

        readonly object gate = new object();
        readonly Database db;
        readonly Dictionary<string, FolderVisit> visits = new Dictionary<string, FolderVisit>(StringComparer.OrdinalIgnoreCase);

        public FolderRanking(Database db)
        {
            this.db = db;
            db.Query("SELECT path, rank, visited FROM folders", r =>
            {
                visits[r.Text(0)] = new FolderVisit(r.Text(0), r.Real(1), new DateTime(r.Int(2), DateTimeKind.Utc));
            });
        }

        public bool IsEmpty { get { lock (gate) return visits.Count == 0; } }

        public void Visit(string path, DateTime now)
        {
            path = FolderPath.Normalize(path);
            lock (gate)
            {
                FolderVisit old;
                visits.TryGetValue(path, out old);
                var visit = old == null ? new FolderVisit(path, 1, now) : new FolderVisit(old.Path, old.Rank + 1, now);
                visits[visit.Path] = visit;
                if (visits.Values.Sum(v => v.Rank) > MaxTotalRank) Age();
                else db.Run("INSERT OR REPLACE INTO folders(path, rank, visited) VALUES(?,?,?)", visit.Path, visit.Rank, visit.LastVisitUtc.Ticks);
            }
        }

        void Age()
        {
            db.InTransaction(() =>
            {
                db.Run("DELETE FROM folders");
                foreach (var v in visits.Values.ToList())
                {
                    double rank = v.Rank * AgingFactor;
                    if (rank < 1) { visits.Remove(v.Path); continue; }
                    visits[v.Path] = new FolderVisit(v.Path, rank, v.LastVisitUtc);
                    db.Run("INSERT INTO folders(path, rank, visited) VALUES(?,?,?)", v.Path, rank, v.LastVisitUtc.Ticks);
                }
            });
        }

        public void Forget(string path)
        {
            lock (gate)
            {
                FolderVisit visit;
                if (!visits.TryGetValue(FolderPath.Normalize(path), out visit)) return;
                visits.Remove(visit.Path);
                db.Run("DELETE FROM folders WHERE path=?", visit.Path);
            }
        }

        public IReadOnlyList<RankedFolder> Search(string query, DateTime now)
        {
            return Search(query, now, new string[0]);
        }

        /// <param name="others">방문 기록이 없어도 함께 찾을 폴더. 기록에 있는 것은 무시한다.</param>
        public IReadOnlyList<RankedFolder> Search(string query, DateTime now, IEnumerable<string> others)
        {
            Dictionary<string, FolderVisit> all;
            lock (gate) all = new Dictionary<string, FolderVisit>(visits, visits.Comparer);

            var fuzzy = FuzzyQuery.Parse(query);
            var last = fuzzy.LastTerm();
            var hits = all.Values.Select(v => Match(fuzzy, last, v.Path, v, now)).Where(h => h != null).ToList();
            hits.AddRange(others
                .Select(FolderPath.Normalize)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(p => !all.ContainsKey(p))
                .Select(p => Match(fuzzy, last, p, null, now))
                .Where(h => h != null)
                .OrderByDescending(h => h.Score)
                .Take(MaxUnvisited));
            return hits
                .OrderByDescending(h => h.Tier)
                .ThenByDescending(h => h.Score)
                .ThenByDescending(h => h.Visited)
                .ThenBy(h => h.Folder.Path, StringComparer.OrdinalIgnoreCase)
                .Select(h => h.Folder)
                .ToList();
        }

        /// <summary>자주 가는 폴더가 검색에서 얻는 점수. 가 본 적 없으면 0.</summary>
        public double Boost(string path, DateTime now)
        {
            FolderVisit visit;
            lock (gate) return visits.TryGetValue(path, out visit) ? BoostOf(visit.Frecency(now)) : 0;
        }

        static double BoostOf(double frecency) { return FrecencyWeight * Math.Log(1 + frecency, 2); }

        sealed class Hit
        {
            public RankedFolder Folder;
            public Tier Tier;
            public double Score;
            public DateTime Visited;
        }

        /// <param name="visit">가 본 적 없으면 null.</param>
        static Hit Match(FuzzyQuery query, FuzzyQuery last, string path, FolderVisit visit, DateTime now)
        {
            double frecency = visit == null ? 0 : visit.Frecency(now);
            var visited = visit == null ? DateTime.MinValue : visit.LastVisitUtc;
            if (query.IsEmpty) return visit == null ? null : new Hit { Folder = new RankedFolder(path, frecency, new int[0]), Score = frecency, Visited = visited };

            int nameStart = FolderPath.NameStart(path);
            var inPath = query.Match(path);
            if (inPath == null) return null;
            string name = path.Substring(nameStart);
            var inName = query.Match(name);
            // "code\tro"처럼 경로 구분자가 든 단어는 이름까지 이어지면 이름에서 맞은 것으로 본다.
            bool named = inName != null || last.Match(name) != null || (last.HasSeparator && inPath.Positions.Any(p => p >= nameStart));
            if (visit == null && !named) return null;

            int[] positions = inName == null
                ? inPath.Positions
                : inName.Positions.Select(p => p + nameStart).ToArray();
            return new Hit
            {
                Folder = new RankedFolder(path, frecency, positions),
                Tier = visit == null ? Tier.UnvisitedName : named ? Tier.VisitedName : Tier.VisitedParent,
                Score = (inName ?? inPath).Score + (visit == null ? -DepthPenalty * path.Count(c => c == '\\') : BoostOf(frecency)),
                Visited = visited,
            };
        }
    }

    public sealed class FolderEntry
    {
        public string Path { get; private set; }
        public bool IsFolder { get; private set; }
        public int[] Positions { get; private set; }

        public FolderEntry(string path, bool isFolder, int[] positions)
        {
            Path = path;
            IsFolder = isFolder;
            Positions = positions;
        }
    }

    public enum FolderFailure { None, Vanished, Unreadable }

    public sealed class FolderView
    {
        /// <summary>null이면 frecency 목록이다.</summary>
        public string Location { get; internal set; }
        public IReadOnlyList<FolderEntry> Entries { get; internal set; }
        /// <summary>위로 올라왔을 때 방금 나온 폴더의 위치. 아니면 0.</summary>
        public int Selected { get; internal set; }
        public FolderFailure Failure { get; internal set; }
        public string FailedPath { get; internal set; }
    }

    /// <summary>
    /// 폴더 모드의 현재 위치. Enter와 Up은 디스크를 건드리지 않아 UI 스레드에서 불러도 되고,
    /// 실제로 열리는지는 List가 확인해 안 열리면 이전 위치로 되돌린다.
    /// </summary>
    public sealed class FolderBrowser
    {
        sealed class Place
        {
            public string Location;
            public Place Origin;
            public string CameFrom;
            public bool Visiting;
        }

        readonly object gate = new object();
        readonly FolderRanking ranking;
        Place place = new Place();

        public FolderBrowser(FolderRanking ranking)
        {
            this.ranking = ranking;
        }

        public string Location { get { lock (gate) return place.Location; } }

        public void Reset()
        {
            lock (gate) place = new Place();
        }

        public void Enter(string path)
        {
            lock (gate) place = new Place { Location = FolderPath.Normalize(path), Origin = place, Visiting = true };
        }

        /// <summary>이미 frecency 목록이면 false.</summary>
        public bool Up()
        {
            lock (gate)
            {
                if (place.Location == null) return false;
                place = new Place { Location = FolderPath.Parent(place.Location), CameFrom = place.Location };
                return true;
            }
        }

        public FolderView List(string query, DateTime now, CancellationToken ct)
        {
            var failure = FolderFailure.None;
            string failedPath = null;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                Place here;
                lock (gate) here = place;

                List<FolderEntry> entries;
                try
                {
                    entries = here.Location == null ? Ranked(query, now) : Children(here.Location, query, now, ct);
                }
                catch (Exception e)
                {
                    if (!(e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)) throw;
                    // 취소된 검색의 결과는 버려진다. 알림이 함께 사라지지 않게 다음 검색이 다시 확인하도록 둔다.
                    ct.ThrowIfCancellationRequested();
                    bool vanished = e is DirectoryNotFoundException;
                    if (vanished) ranking.Forget(here.Location);
                    if (failure == FolderFailure.None)
                    {
                        failure = vanished ? FolderFailure.Vanished : FolderFailure.Unreadable;
                        failedPath = here.Location;
                    }
                    lock (gate)
                    {
                        if (place == here) place = here.Origin ?? new Place { Location = FolderPath.Parent(here.Location) };
                    }
                    continue;
                }

                bool visited;
                lock (gate)
                {
                    visited = here.Visiting;
                    here.Visiting = false;
                    here.Origin = null;
                }
                if (visited) ranking.Visit(here.Location, now);

                int selected = here.CameFrom == null ? -1 : entries.FindIndex(f => string.Equals(f.Path, here.CameFrom, StringComparison.OrdinalIgnoreCase));
                return new FolderView
                {
                    Location = here.Location,
                    Entries = entries,
                    Selected = Math.Max(0, selected),
                    Failure = failure,
                    FailedPath = failedPath,
                };
            }
        }

        List<FolderEntry> Ranked(string query, DateTime now)
        {
            return ranking.Search(query, now)
                .Select(f => new FolderEntry(f.Path, true, f.Positions))
                .ToList();
        }

        List<FolderEntry> Children(string location, string query, DateTime now, CancellationToken ct)
        {
            const FileAttributes Internal = FileAttributes.Hidden | FileAttributes.System;
            var fuzzy = FuzzyQuery.Parse(query);
            var hits = new List<Tuple<double, FolderEntry>>();
            foreach (var info in new DirectoryInfo(location).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if ((info.Attributes & Internal) == Internal) continue;
                var match = fuzzy.Match(info.Name);
                if (match == null) continue;
                string path = Path.Combine(location, info.Name);
                int nameStart = path.Length - info.Name.Length;
                bool isFolder = (info.Attributes & FileAttributes.Directory) != 0;
                double boost = isFolder && !fuzzy.IsEmpty ? ranking.Boost(path, now) : 0;
                hits.Add(Tuple.Create(match.Score + boost, new FolderEntry(path, isFolder,
                    match.Positions.Select(p => p + nameStart).ToArray())));
            }
            return hits
                .OrderByDescending(h => h.Item1)
                .ThenByDescending(h => h.Item2.IsFolder)
                .ThenBy(h => h.Item2.Path, StringComparer.CurrentCultureIgnoreCase)
                .Select(h => h.Item2)
                .ToList();
        }
    }
}
