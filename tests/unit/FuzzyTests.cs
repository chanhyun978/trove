using System.Diagnostics;
using System.Linq;

namespace Trove.Tests
{
    static class FuzzyTests
    {
        static string[] Rank(string query, params string[] candidates)
        {
            var q = FuzzyQuery.Parse(query);
            return candidates
                .Select(c => new { Text = c, Match = q.Match(c) })
                .Where(x => x.Match != null)
                .OrderByDescending(x => x.Match.Score)
                .Select(x => x.Text)
                .ToArray();
        }

        static void Matches(string query, string candidate) { Check.Equal(true, FuzzyQuery.Parse(query).Match(candidate) != null); }
        static void Rejects(string query, string candidate) { Check.Equal(true, FuzzyQuery.Parse(query).Match(candidate) == null); }

        [Test] public static void WordStartBeatsMiddleOfWord() { Check.Sequence(new[] { "my log", "catalog" }, Rank("log", "catalog", "my log")); }
        [Test] public static void SeparatorBeatsMiddleOfWord() { Check.Sequence(new[] { "x_log", "xxlog" }, Rank("log", "xxlog", "x_log")); }
        [Test] public static void CamelCaseBeatsMiddleOfWord() { Check.Sequence(new[] { "openFile", "openxfile" }, Rank("fi", "openxfile", "openFile")); }
        [Test] public static void ConsecutiveBeatsScattered() { Check.Sequence(new[] { "my doc", "d-o-c" }, Rank("doc", "d-o-c", "my doc")); }
        [Test] public static void ShorterGapWins() { Check.Sequence(new[] { "a1b", "a12345b" }, Rank("ab", "a12345b", "a1b")); }

        [Test]
        public static void ChoosesBestAlignmentNotFirst()
        {
            Check.Sequence(new[] { 6, 7, 8 }, FuzzyQuery.Parse("bar").Match("b-axr bar").Positions);
        }

        [Test] public static void OutOfOrderDoesNotMatch() { Rejects("ba", "ab"); }

        [Test]
        public static void SpaceMeansAnd()
        {
            Matches("foo bar", "bar and foo");
            Rejects("foo bar", "only foo");
            Check.Sequence(new[] { 0, 1, 2, 8, 9, 10 }, FuzzyQuery.Parse("foo bar").Match("bar and foo").Positions);
        }

        [Test]
        public static void QuoteMeansExact()
        {
            Matches("abc", "a-b-c");
            Rejects("'abc", "a-b-c");
            Matches("'abc", "xxabcxx");
        }

        [Test]
        public static void AnchorsAndNegation()
        {
            Matches("^git", "git status");
            Rejects("^git", "run git");
            Matches(".cs$", "Program.cs");
            Rejects(".cs$", "Program.csproj");
            Matches("^git$", "git");
            Rejects("^git$", "git status");
            Matches("!test", "main.c");
            Rejects("!test", "my test");
            Matches("!tst", "test");
            Rejects("!^git", "git status");
            Matches("!^git", "run git");
            Rejects("!.cs$", "Program.cs");
        }

        [Test]
        public static void SmartCaseIsPerTerm()
        {
            Matches("readme", "README");
            Rejects("Readme", "README");
            Matches("Readme", "Readme.md");
            Matches("readme MD", "README.MD");
        }

        [Test]
        public static void Korean()
        {
            Matches("회록", "주간 회의록");
            Rejects("회록", "주간 보고서");
            Check.Sequence(new[] { "주간 회의", "주간회의" }, Rank("회의", "주간회의", "주간 회의"));
            Check.Sequence(new[] { 3, 4 }, FuzzyQuery.Parse("'회의").Match("주간 회의록").Positions);
        }

        [Test]
        public static void EmptyQueryMatchesEverything()
        {
            Check.Equal(true, FuzzyQuery.Parse("  ").IsEmpty);
            Check.Equal(true, FuzzyQuery.Parse("' ! ^").IsEmpty);
            Check.Equal(0, FuzzyQuery.Parse("").Match("x").Positions.Length);
        }

        [Test]
        public static void FindsMatchAtEndOfLongText()
        {
            string filler = string.Concat(Enumerable.Repeat("n-e-e-d ", 50000));
            Check.Sequence(Enumerable.Range(filler.Length, 6), FuzzyQuery.Parse("needle").Match(filler + "needle").Positions);
            var scattered = FuzzyQuery.Parse("xyz").Match(filler + "x1y1z");
            Check.Sequence(new[] { filler.Length, filler.Length + 2, filler.Length + 4 }, scattered.Positions);
            Rejects("needlez", filler + "needle");
        }

        [Test]
        public static void PreviewShowsMatchFarInText()
        {
            string text = "first line\n" + new string('x', 500) + "\n  needle here";
            var row = new MarkedText(text, FuzzyQuery.Parse("needle").Match(text).Positions).Preview(100);
            Check.Equal("needle", new string(row.Positions.Select(p => row.Text[p]).ToArray()));
            Check.Equal(true, row.Text.StartsWith("…"));
            Check.Equal("first line second", new MarkedText("  first line\r\n\tsecond\n").Preview(100).Text);
            Check.Equal("abc…", new MarkedText("abcdef").Preview(3).Text);
        }

        [Test]
        public static void FiveThousandClipsStayInteractive()
        {
            var clips = Enumerable.Range(0, ClipHistory.MaxClips)
                .Select(i => string.Concat(Enumerable.Repeat("The quick brown fox " + i + " jumps_over/lazyDogs ", 10))).ToArray();
            var q = FuzzyQuery.Parse("quick lazydog");
            q.Match(clips[0]);
            var watch = Stopwatch.StartNew();
            Check.Equal(clips.Length, clips.Count(c => q.Match(c) != null));
            System.Console.WriteLine("5,000 clips x 440 chars: " + watch.ElapsedMilliseconds + " ms");
            Check.Equal(true, watch.ElapsedMilliseconds < 1000);
        }
    }
}
