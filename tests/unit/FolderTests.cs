using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Trove.Tests
{
    static class FolderTests
    {
        static readonly DateTime Now = new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc);

        static void With(Action<FolderRanking, TempFolder> body)
        {
            using (var dir = new TempFolder())
            using (var db = new Database(dir.File("t.db")))
                body(new FolderRanking(db), dir);
        }

        static string[] Paths(FolderRanking r, string query) { return r.Search(query, Now).Select(f => f.Path).ToArray(); }
        static double Score(FolderRanking r, string path) { return r.Search("", Now).Single(f => f.Path == path).Frecency; }

        [Test]
        public static void FrecencyBuckets()
        {
            With((r, dir) =>
            {
                r.Visit(@"C:\hour", Now.AddMinutes(-59));
                r.Visit(@"C:\day", Now.AddHours(-2));
                r.Visit(@"C:\week", Now.AddDays(-2));
                r.Visit(@"C:\old", Now.AddDays(-8));
                Check.Near(4, Score(r, @"C:\hour"));
                Check.Near(2, Score(r, @"C:\day"));
                Check.Near(0.5, Score(r, @"C:\week"));
                Check.Near(0.25, Score(r, @"C:\old"));
                Check.Sequence(new[] { @"C:\hour", @"C:\day", @"C:\week", @"C:\old" }, Paths(r, ""));
            });
        }

        [Test]
        public static void VisitsAccumulateAcrossSpellings()
        {
            With((r, dir) =>
            {
                r.Visit(@"C:\Dev\", Now);
                r.Visit(@"c:\dev", Now);
                r.Visit("C:/Dev", Now);
                Check.Near(12, Score(r, @"C:\Dev"));
                Check.Equal(1, r.Search("", Now).Count);
            });
        }

        [Test]
        public static void AgingShrinksAllAndDropsBelowOne()
        {
            using (var dir = new TempFolder())
            {
                using (var db = new Database(dir.File("t.db")))
                {
                    db.Run("INSERT INTO folders(path, rank, visited) VALUES(?,?,?)", @"C:\big", 9998.0, Now.Ticks);
                    var r = new FolderRanking(db);
                    r.Visit(@"C:\once", Now);
                    r.Visit(@"C:\big", Now);
                    Check.Near(9999 * 4, Score(r, @"C:\big"));
                    Check.Near(4, Score(r, @"C:\once"));

                    r.Visit(@"C:\big", Now);
                    Check.Near(9000 * 4, Score(r, @"C:\big"));
                    Check.Sequence(new[] { @"C:\big" }, Paths(r, ""));
                }
                using (var db = new Database(dir.File("t.db")))
                {
                    var r = new FolderRanking(db);
                    Check.Near(9000 * 4, Score(r, @"C:\big"));
                    Check.Equal(1, r.Search("", Now).Count);
                }
            }
        }

        [Test]
        public static void LastComponentComesFirstEvenWhenVisitedLess()
        {
            With((r, dir) =>
            {
                for (int i = 0; i < 50; i++) r.Visit(@"C:\trove\src", Now);
                r.Visit(@"D:\work\trove", Now.AddDays(-30));
                Check.Sequence(new[] { @"D:\work\trove", @"C:\trove\src" }, Paths(r, "trove"));
                Check.Sequence(new[] { @"D:\work\trove" }, Paths(r, "work trove"));
                Check.Sequence(new[] { 8, 9, 10, 11, 12 }, r.Search("trove", Now)[0].Positions);
            });
        }

        [Test]
        public static void EqualMatchesFollowFrecency()
        {
            With((r, dir) =>
            {
                r.Visit(@"C:\a\src", Now);
                r.Visit(@"C:\b\src", Now);
                r.Visit(@"C:\b\src", Now);
                r.Visit(@"C:\c\src", Now.AddDays(-3));
                Check.Sequence(new[] { @"C:\b\src", @"C:\a\src", @"C:\c\src" }, Paths(r, "src"));
            });
        }

        [Test]
        public static void FrequentFolderBeatsSlightlyBetterMatch()
        {
            With((r, dir) =>
            {
                for (int i = 0; i < 20; i++) r.Visit(@"C:\dev\my-trove-app", Now);
                r.Visit(@"C:\dev\trove", Now.AddDays(-30));
                Check.Sequence(new[] { @"C:\dev\my-trove-app", @"C:\dev\trove" }, Paths(r, "trove"));
            });
        }

        [Test]
        public static void UnvisitedFoldersFollowFrequentOnes()
        {
            With((r, dir) =>
            {
                r.Visit(@"D:\old\t-r-o-v-e", Now.AddDays(-30));
                r.Visit(@"C:\trove\src", Now);
                var others = new[] { @"C:\a\b\c\trove", @"C:\trove", @"C:\trove\docs", @"C:\none", @"d:\OLD\T-R-O-V-E\", @"C:\trove\" };
                var found = r.Search("trove", Now, others);
                // 자주 가는 폴더, 이름이 맞는 다른 폴더(얕은 것부터), 상위 경로만 맞은 자주 가는 폴더 순이다.
                Check.Sequence(new[] { @"D:\old\t-r-o-v-e", @"C:\trove", @"C:\a\b\c\trove", @"C:\trove\src" }, found.Select(f => f.Path));
                Check.Sequence(new[] { true, false, false, true }, found.Select(f => f.IsVisited));
                Check.Sequence(new[] { @"C:\trove\src", @"D:\old\t-r-o-v-e" }, r.Search("", Now, others).Select(f => f.Path));
            });
        }

        [Test]
        public static void EarlierWordsMayMatchParents()
        {
            With((r, dir) =>
            {
                var others = new[] { @"C:\work\trove", @"C:\home\trove", @"C:\work\trove\bin" };
                Check.Sequence(new[] { @"C:\work\trove" }, r.Search("wrk trv", Now, others).Select(f => f.Path));
                Check.Sequence(new[] { @"C:\home\trove" }, r.Search("trove !work", Now, others).Select(f => f.Path));
                Check.Sequence(new[] { @"C:\work\trove" }, r.Search(@"work\tro !home", Now, new[] { @"C:\work\trove" }).Select(f => f.Path));
            });
        }

        [Test]
        public static void EverythingQueryCoversTheFuzzyQuery()
        {
            Check.Equal("folder: \"*t*r*v*\"", FuzzyQuery.Parse("trv").ToFolderWildcards(true));
            Check.Equal("folder: \"*trv*\"", FuzzyQuery.Parse("trv").ToFolderWildcards(false));
            Check.Equal("folder: path:\"*w*k*\" \"*문*서*\"", FuzzyQuery.Parse("wk 문서 !old").ToFolderWildcards(true));
            Check.Equal("folder: \"*src*\"", FuzzyQuery.Parse("'src").ToFolderWildcards(true));
            Check.Equal(null, FuzzyQuery.Parse("t").ToFolderWildcards(true));
            Check.Equal(null, FuzzyQuery.Parse("!old").ToFolderWildcards(true));
            Check.Equal(null, FuzzyQuery.Parse("a\"b").ToFolderWildcards(true));
        }

        [Test]
        public static void InsideAFolderFrequentChildrenComeFirst()
        {
            With((r, dir) =>
            {
                string often = dir.File("my-docs"), rare = dir.File("docs");
                Directory.CreateDirectory(often);
                Directory.CreateDirectory(rare);
                var browser = new FolderBrowser(r);
                browser.Enter(dir.Path);
                Check.Equal("docs", Names(browser.List("docs", Now, CancellationToken.None))[0]);
                for (int i = 0; i < 5; i++) r.Visit(often, Now);
                Check.Equal("my-docs", Names(browser.List("docs", Now, CancellationToken.None))[0]);
                Check.Equal("docs", Names(browser.List("", Now, CancellationToken.None))[0]);
            });
        }

        static string[] Names(FolderView view) { return view.Entries.Select(e => Path.GetFileName(e.Path)).ToArray(); }

        [Test]
        public static void BrowseEnterAndParent()
        {
            With((r, dir) =>
            {
                string root = dir.File("root"), child = Path.Combine(root, "나 폴더");
                Directory.CreateDirectory(child);
                Directory.CreateDirectory(Path.Combine(root, "abc"));
                File.WriteAllText(Path.Combine(root, "a.txt"), "");
                File.WriteAllText(Path.Combine(child, "안.txt"), "");
                var browser = new FolderBrowser(r);

                browser.Enter(root);
                var view = browser.List("", Now, CancellationToken.None);
                Check.Equal(root, view.Location);
                Check.Sequence(new[] { "abc", "나 폴더", "a.txt" }, Names(view));
                Check.Sequence(new[] { true, true, false }, view.Entries.Select(e => e.IsFolder));
                Check.Sequence(new[] { "나 폴더" }, Names(browser.List("폴더", Now, CancellationToken.None)));
                Check.Near(4, Score(r, root));

                browser.Enter(child);
                Check.Sequence(new[] { "안.txt" }, Names(browser.List("", Now, CancellationToken.None)));
                Check.Near(4, Score(r, child));

                Check.Equal(true, browser.Up());
                view = browser.List("", Now, CancellationToken.None);
                Check.Equal(root, view.Location);
                Check.Equal("나 폴더", Path.GetFileName(view.Entries[view.Selected].Path));
                Check.Near(4, Score(r, root));
            });
        }

        [Test]
        public static void AboveDriveRootIsRankedList()
        {
            With((r, dir) =>
            {
                string drive = Path.GetPathRoot(dir.Path);
                var browser = new FolderBrowser(r);
                Check.Equal(false, browser.Up());
                browser.Enter(drive);
                Check.Equal(drive, browser.List("", Now, CancellationToken.None).Location);
                Check.Equal(true, browser.Up());
                var view = browser.List("", Now, CancellationToken.None);
                Check.Equal(null, view.Location);
                Check.Sequence(new[] { drive }, view.Entries.Select(e => e.Path));
            });
        }

        [Test]
        public static void VanishedFolderIsForgottenAndPlaceKept()
        {
            With((r, dir) =>
            {
                string gone = dir.File("gone"), kept = dir.File("kept");
                Directory.CreateDirectory(kept);
                r.Visit(gone, Now);
                r.Visit(kept, Now);
                var browser = new FolderBrowser(r);

                browser.Enter(gone);
                var view = browser.List("", Now, CancellationToken.None);
                Check.Equal(FolderFailure.Vanished, view.Failure);
                Check.Equal(gone, view.FailedPath);
                Check.Equal(null, view.Location);
                Check.Sequence(new[] { kept }, view.Entries.Select(e => e.Path));

                browser.Enter(kept);
                browser.List("", Now, CancellationToken.None);
                browser.Enter(gone);
                Check.Equal(kept, browser.List("", Now, CancellationToken.None).Location);

                Directory.Delete(kept);
                view = browser.List("", Now, CancellationToken.None);
                Check.Equal(FolderFailure.Vanished, view.Failure);
                Check.Equal(dir.Path, view.Location);
                Check.Equal(FolderFailure.None, browser.List("", Now, CancellationToken.None).Failure);
            });
        }

        [Test]
        public static void ListHonoursCancellation()
        {
            With((r, dir) =>
            {
                var cts = new CancellationTokenSource();
                cts.Cancel();
                Check.Throws<OperationCanceledException>(() => new FolderBrowser(r).List("", Now, cts.Token));
            });
        }
    }
}
