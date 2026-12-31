using System.Collections.Generic;
using System.Text;

namespace Trove
{
    /// <summary>화면에 한 줄로 보일 글과 그 안에서 강조할 위치.</summary>
    public sealed class MarkedText
    {
        const int LeadingContext = 20;
        const int VisibleWithoutShift = 40;

        static readonly int[] None = new int[0];

        public string Text { get; private set; }
        public int[] Positions { get; private set; }

        public MarkedText(string text) : this(text, None) { }

        public MarkedText(string text, int[] positions)
        {
            Text = text;
            Positions = positions;
        }

        public override string ToString() { return Text; }

        public MarkedText Slice(int start, int length)
        {
            var inside = new List<int>();
            foreach (int p in Positions)
                if (p >= start && p < start + length) inside.Add(p - start);
            return new MarkedText(Text.Substring(start, length), inside.ToArray());
        }

        /// <summary>공백과 줄바꿈을 한 칸으로 줄이고, 처음 맞은 글자가 멀리 있으면 그 근처부터 보여준다.</summary>
        public MarkedText Preview(int maxLength)
        {
            int start = 0;
            while (start < Text.Length && char.IsWhiteSpace(Text[start])) start++;

            var line = new StringBuilder();
            if (Positions.Length > 0 && Positions[0] - start > VisibleWithoutShift)
            {
                start = Positions[0] - LeadingContext;
                if (char.IsLowSurrogate(Text[start])) start++;
                line.Append('…');
            }

            var moved = new List<int>();
            int next = 0;
            bool space = false;
            for (int i = start; i < Text.Length; i++)
            {
                if (char.IsWhiteSpace(Text[i]) || char.IsControl(Text[i])) { space = true; continue; }
                if (line.Length >= maxLength && !char.IsLowSurrogate(Text[i])) { line.Append('…'); break; }
                if (space && line.Length > 0) line.Append(' ');
                space = false;
                while (next < Positions.Length && Positions[next] < i) next++;
                if (next < Positions.Length && Positions[next] == i) moved.Add(line.Length);
                line.Append(Text[i]);
            }
            return new MarkedText(line.ToString(), moved.ToArray());
        }
    }
}
