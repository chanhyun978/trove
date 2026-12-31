using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace Trove
{
    /// <summary>TextBlock에 붙여 쓰는 속성. 강조가 섞인 글을 Run으로 나눠 넣는다.</summary>
    public static class TextRuns
    {
        public static readonly DependencyProperty MarkedProperty = DependencyProperty.RegisterAttached(
            "Marked", typeof(MarkedText), typeof(TextRuns), new PropertyMetadata(null, OnMarkedChanged));

        public static MarkedText GetMarked(DependencyObject o) { return (MarkedText)o.GetValue(MarkedProperty); }
        public static void SetMarked(DependencyObject o, MarkedText value) { o.SetValue(MarkedProperty, value); }

        static void OnMarkedChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
        {
            var block = (TextBlock)o;
            block.Inlines.Clear();
            var marked = (MarkedText)e.NewValue;
            if (marked == null) return;
            int at = 0;
            for (int i = 0; i < marked.Positions.Length;)
            {
                int start = marked.Positions[i], end = start;
                while (i < marked.Positions.Length && marked.Positions[i] == end) { i++; end++; }
                if (start > at) block.Inlines.Add(new Run(marked.Text.Substring(at, start - at)));
                block.Inlines.Add(Emphasized(marked.Text.Substring(start, end - start), "Accent"));
                at = end;
            }
            if (at < marked.Text.Length) block.Inlines.Add(new Run(marked.Text.Substring(at)));
        }

        public static readonly DependencyProperty KeyHintsProperty = DependencyProperty.RegisterAttached(
            "KeyHints", typeof(string), typeof(TextRuns), new PropertyMetadata(null, OnKeyHintsChanged));

        public static string GetKeyHints(DependencyObject o) { return (string)o.GetValue(KeyHintsProperty); }
        public static void SetKeyHints(DependencyObject o, string value) { o.SetValue(KeyHintsProperty, value); }

        static void OnKeyHintsChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
        {
            var block = (TextBlock)o;
            block.Inlines.Clear();
            foreach (string hint in ((string)e.NewValue).Split(new[] { " · " }, StringSplitOptions.None))
            {
                int space = hint.IndexOf(' ');
                if (block.Inlines.Count > 0) block.Inlines.Add(new Run("     "));
                block.Inlines.Add(Emphasized(hint.Substring(0, space), "Text"));
                block.Inlines.Add(new Run(" " + hint.Substring(space + 1)));
            }
        }

        static Run Emphasized(string text, string brush)
        {
            var run = new Run(text) { FontWeight = FontWeights.SemiBold };
            run.SetResourceReference(TextElement.ForegroundProperty, brush);
            return run;
        }
    }
}
