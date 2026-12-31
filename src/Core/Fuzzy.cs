using System;
using System.Collections.Generic;

namespace Trove
{
    public sealed class FuzzyMatch
    {
        public int Score { get; private set; }
        public int[] Positions { get; private set; }

        public FuzzyMatch(int score, int[] positions)
        {
            Score = score;
            Positions = positions;
        }
    }

    /// <summary>fzf 확장 문법: 공백은 AND, '정확히, ^시작, 끝$, !제외. 대문자가 든 단어만 대소문자를 가린다.</summary>
    public sealed class FuzzyQuery
    {
        const int MatchScore = 16;
        const int GapStart = -3;
        const int GapExtension = -1;
        const int ConsecutiveBonus = 4;
        const int CamelBonus = 7;
        const int SymbolBonus = 8;
        const int DelimiterBonus = 9;
        const int WhitespaceBonus = 10;
        const int FirstCharMultiplier = 2;

        const int Unreachable = int.MinValue / 2;
        const int AlignmentLimit = 512;

        enum TermKind { Fuzzy, Exact, Prefix, Suffix, Whole }

        sealed class Term
        {
            public TermKind Kind;
            public bool Negated;
            public bool CaseSensitive;
            public string Text;

            public StringComparison Comparison
            {
                get { return CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase; }
            }
        }

        static readonly int[] NoPositions = new int[0];
        readonly List<Term> terms;

        FuzzyQuery(List<Term> terms)
        {
            this.terms = terms;
        }

        public bool IsEmpty { get { return terms.Count == 0; } }
        public bool HasSeparator { get { return terms.Exists(t => t.Text.IndexOf('\\') >= 0); } }

        /// <summary>제외가 아닌 마지막 단어만 남긴 검색어. 없으면 빈 검색어.</summary>
        public FuzzyQuery LastTerm()
        {
            var last = terms.FindLast(t => !t.Negated);
            return new FuzzyQuery(last == null ? new List<Term>() : new List<Term> { last });
        }

        /// <summary>
        /// 이 검색어에 맞을 수 있는 폴더를 빠짐없이 고르는 Everything 검색어. 넉넉히 고르므로 결과를 Match로 다시 걸러야 한다.
        /// 마지막 단어는 폴더 이름에, 나머지는 경로 어디에든 있어야 한다.
        /// </summary>
        /// <param name="scattered">떨어진 글자도 찾는다. false면 붙어 있는 것만.</param>
        /// <returns>너무 짧아 거의 모든 폴더가 맞으면 null.</returns>
        public string ToFolderWildcards(bool scattered)
        {
            const int MinLength = 2;
            var wanted = terms.FindAll(t => !t.Negated);
            if (wanted.Count == 0 || wanted[wanted.Count - 1].Text.Length < MinLength) return null;
            var parts = new List<string>();
            for (int i = 0; i < wanted.Count; i++)
            {
                string text = wanted[i].Text;
                if (text.IndexOf('"') >= 0) return null;
                bool inName = i == wanted.Count - 1 && text.IndexOf('\\') < 0;
                string pattern = scattered && wanted[i].Kind == TermKind.Fuzzy ? string.Join("*", text.ToCharArray()) : text;
                parts.Add((inName ? "" : "path:") + "\"*" + pattern + "*\"");
            }
            return "folder: " + string.Join(" ", parts);
        }

        public static FuzzyQuery Parse(string text)
        {
            var terms = new List<Term>();
            foreach (var token in text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
            {
                var term = ParseTerm(token);
                if (term != null) terms.Add(term);
            }
            return new FuzzyQuery(terms);
        }

        static Term ParseTerm(string text)
        {
            bool negated = text[0] == '!';
            if (negated) text = text.Substring(1);

            bool suffix = text.Length > 1 && text[text.Length - 1] == '$';
            if (suffix) text = text.Substring(0, text.Length - 1);

            bool exact = text.Length > 0 && text[0] == '\'';
            bool prefix = text.Length > 0 && text[0] == '^';
            if (exact || prefix) text = text.Substring(1);
            if (text.Length == 0) return null;

            bool caseSensitive = false;
            foreach (char c in text) caseSensitive |= char.IsUpper(c);

            return new Term
            {
                Kind = prefix && suffix ? TermKind.Whole
                    : prefix ? TermKind.Prefix
                    : suffix ? TermKind.Suffix
                    : exact || negated ? TermKind.Exact
                    : TermKind.Fuzzy,
                Negated = negated,
                CaseSensitive = caseSensitive,
                Text = caseSensitive ? text : text.ToLowerInvariant(),
            };
        }

        public FuzzyMatch Match(string candidate)
        {
            if (terms.Count == 1 && !terms[0].Negated) return MatchTerm(terms[0], candidate);

            int score = 0;
            var positions = new SortedSet<int>();
            foreach (var term in terms)
            {
                var match = MatchTerm(term, candidate);
                if ((match == null) != term.Negated) return null;
                if (match == null) continue;
                score += match.Score;
                positions.UnionWith(match.Positions);
            }
            var merged = positions.Count == 0 ? NoPositions : new int[positions.Count];
            positions.CopyTo(merged);
            return new FuzzyMatch(score, merged);
        }

        static FuzzyMatch MatchTerm(Term term, string text)
        {
            switch (term.Kind)
            {
                case TermKind.Fuzzy: return MatchFuzzy(term, text);
                case TermKind.Exact: return MatchExact(term, text);
                default: return MatchAnchored(term, text);
            }
        }

        static FuzzyMatch MatchAnchored(Term term, string text)
        {
            int start = 0, end = text.Length, length = term.Text.Length;
            while (start < end && char.IsWhiteSpace(text[start])) start++;
            while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
            if (end - start < length) return null;
            if (term.Kind == TermKind.Whole && end - start != length) return null;
            int at = term.Kind == TermKind.Suffix ? end - length : start;
            if (string.Compare(text, at, term.Text, 0, length, term.Comparison) != 0) return null;
            return Run(text, at, length);
        }

        static FuzzyMatch MatchExact(Term term, string text)
        {
            int best = -1, bestBonus = -1;
            int at = text.IndexOf(term.Text, term.Comparison);
            while (at >= 0)
            {
                int bonus = BonusAt(text, at);
                if (bonus > bestBonus) { best = at; bestBonus = bonus; }
                if (bestBonus == WhitespaceBonus || at + 1 >= text.Length) break;
                at = text.IndexOf(term.Text, at + 1, term.Comparison);
            }
            return best < 0 ? null : Run(text, best, term.Text.Length);
        }

        static FuzzyMatch MatchFuzzy(Term term, string text)
        {
            string pattern = term.Text;
            bool fold = !term.CaseSensitive;
            int first = -1, end = 0;
            for (int i = 0; i < pattern.Length; i++)
            {
                end = IndexOf(text, pattern[i], end, fold);
                if (end < 0) return null;
                if (i == 0) first = end;
                end++;
            }

            if (text.Length - first <= AlignmentLimit) return Align(text, pattern, first, fold);

            var exact = MatchExact(term, text);
            if (exact != null) return exact;

            // 앞에서 찾은 끝 위치부터 거꾸로 맞추면 같은 끝을 갖는 가장 짧은 구간이 된다.
            var positions = new int[pattern.Length];
            int at = end - 1;
            for (int i = pattern.Length - 1; i >= 0; i--)
            {
                while (Fold(text[at], fold) != pattern[i]) at--;
                positions[i] = at--;
            }
            return new FuzzyMatch(ScoreOf(text, positions), positions);
        }

        static int IndexOf(string text, char lowered, int from, bool fold)
        {
            if (!fold) return text.IndexOf(lowered, from);
            for (int i = from; i < text.Length; i++)
                if (Fold(text[i], true) == lowered) return i;
            return -1;
        }

        static char Fold(char c, bool fold)
        {
            if (!fold) return c;
            if (c < 128) return c >= 'A' && c <= 'Z' ? (char)(c + 32) : c;
            // 한글과 한자에는 대소문자가 없다.
            if (c >= 0x2E80 && c <= 0xD7FF) return c;
            return char.ToLowerInvariant(c);
        }

        static FuzzyMatch Run(string text, int start, int length)
        {
            var positions = new int[length];
            for (int i = 0; i < length; i++) positions[i] = start + i;
            return new FuzzyMatch(ScoreOf(text, positions), positions);
        }

        static int ScoreOf(string text, int[] positions)
        {
            int runBonus = BonusAt(text, positions[0]);
            int score = MatchScore + runBonus * FirstCharMultiplier;
            for (int i = 1; i < positions.Length; i++)
            {
                int bonus = BonusAt(text, positions[i]);
                int gap = positions[i] - positions[i - 1] - 1;
                if (gap == 0)
                {
                    score += MatchScore + Math.Max(ConsecutiveBonus, Math.Max(bonus, runBonus));
                    runBonus = Math.Max(runBonus, bonus);
                }
                else
                {
                    score += MatchScore + bonus + GapStart + (gap - 1) * GapExtension;
                    runBonus = bonus;
                }
            }
            return score;
        }

        sealed class Scratch
        {
            public readonly char[] Chars = new char[AlignmentLimit];
            public readonly int[] Bonus = new int[AlignmentLimit];
            public Row Previous = new Row();
            public Row Current = new Row();
            public short[] Back = new short[AlignmentLimit * 8];
        }

        sealed class Row
        {
            public readonly int[] Matched = new int[AlignmentLimit];
            public readonly int[] RunBonus = new int[AlignmentLimit];
            public readonly int[] Gapped = new int[AlignmentLimit];
            public readonly short[] GappedFrom = new short[AlignmentLimit];
        }

        [ThreadStatic] static Scratch scratch;

        // Matched[j]: 패턴의 i번째 글자가 j에 맞을 때의 최고점.
        // Gapped[j]: i번째 글자가 j보다 앞(GappedFrom)에 맞고 j까지 건너뛴 최고점.
        static FuzzyMatch Align(string text, string pattern, int first, bool fold)
        {
            var s = scratch ?? (scratch = new Scratch());
            int n = text.Length - first, m = pattern.Length;
            if (s.Back.Length < n * m) s.Back = new short[n * m];
            for (int j = 0; j < n; j++)
            {
                s.Chars[j] = Fold(text[first + j], fold);
                s.Bonus[j] = BonusAt(text, first + j);
            }

            for (int i = 0; i < m; i++)
            {
                Row prev = s.Previous, cur = s.Current;
                for (int j = 0; j < n; j++)
                {
                    int score = Unreachable, run = 0;
                    if (s.Chars[j] == pattern[i])
                    {
                        int bonus = s.Bonus[j];
                        if (i == 0)
                        {
                            score = MatchScore + bonus * FirstCharMultiplier;
                            run = bonus;
                        }
                        else if (j > 0)
                        {
                            int runBonus = prev.RunBonus[j - 1];
                            int joined = prev.Matched[j - 1] + MatchScore + Math.Max(ConsecutiveBonus, Math.Max(bonus, runBonus));
                            int jumped = prev.Gapped[j - 1] + MatchScore + bonus;
                            bool join = joined >= jumped;
                            score = join ? joined : jumped;
                            run = join ? Math.Max(runBonus, bonus) : bonus;
                            s.Back[i * n + j] = join ? (short)(j - 1) : prev.GappedFrom[j - 1];
                            if (score < Unreachable / 2) score = Unreachable;
                        }
                    }
                    cur.Matched[j] = score;
                    cur.RunBonus[j] = run;

                    cur.Gapped[j] = Unreachable;
                    if (j > 0)
                    {
                        int opened = cur.Matched[j - 1] + GapStart;
                        int extended = cur.Gapped[j - 1] + GapExtension;
                        cur.Gapped[j] = Math.Max(Unreachable, Math.Max(opened, extended));
                        cur.GappedFrom[j] = opened >= extended ? (short)(j - 1) : cur.GappedFrom[j - 1];
                    }
                }
                s.Previous = cur;
                s.Current = prev;
            }

            int best = 0;
            var last = s.Previous.Matched;
            for (int j = 1; j < n; j++) if (last[j] > last[best]) best = j;

            var positions = new int[m];
            int at = best;
            for (int i = m - 1; i >= 0; i--)
            {
                positions[i] = first + at;
                at = s.Back[i * n + at];
            }
            return new FuzzyMatch(last[best], positions);
        }

        enum CharClass { White, Symbol, Delimiter, Lower, Upper, Letter, Digit }

        static CharClass Classify(char c)
        {
            if (c >= 'a' && c <= 'z') return CharClass.Lower;
            if (c >= 'A' && c <= 'Z') return CharClass.Upper;
            if (c >= '0' && c <= '9') return CharClass.Digit;
            if (c == '/' || c == '\\' || c == ',' || c == ':' || c == ';' || c == '|') return CharClass.Delimiter;
            if (char.IsWhiteSpace(c)) return CharClass.White;
            if (c < 128) return CharClass.Symbol;
            if (char.IsLower(c)) return CharClass.Lower;
            if (char.IsUpper(c)) return CharClass.Upper;
            if (char.IsLetter(c)) return CharClass.Letter;
            if (char.IsDigit(c)) return CharClass.Digit;
            return CharClass.Symbol;
        }

        static int BonusAt(string text, int index)
        {
            var current = Classify(text[index]);
            var previous = index == 0 ? CharClass.White : Classify(text[index - 1]);
            if (current == CharClass.White) return WhitespaceBonus;
            if (current == CharClass.Symbol || current == CharClass.Delimiter) return SymbolBonus;
            if (previous == CharClass.White) return WhitespaceBonus;
            if (previous == CharClass.Delimiter) return DelimiterBonus;
            if (previous == CharClass.Symbol) return SymbolBonus;
            if (previous == CharClass.Lower && current == CharClass.Upper) return CamelBonus;
            if (previous != CharClass.Digit && current == CharClass.Digit) return CamelBonus;
            return 0;
        }
    }
}
