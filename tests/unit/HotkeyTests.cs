namespace Trove.Tests
{
    static class HotkeyTests
    {
        const int V = 0x56;

        [Test]
        public static void WinVTriggersOnceUntilReleased()
        {
            var chords = new HotkeyChords(new[] { V });
            Check.Equal(KeyVerdict.Trigger, chords.OnKey(V, true, Modifiers.Win, 0));
            Check.Equal(KeyVerdict.Swallow, chords.OnKey(V, true, Modifiers.Win, 500));
            Check.Equal(KeyVerdict.Swallow, chords.OnKey(V, true, Modifiers.None, 530));
            Check.Equal(KeyVerdict.Swallow, chords.OnKey(V, false, Modifiers.None, 560));
            Check.Equal(KeyVerdict.Trigger, chords.OnKey(V, true, Modifiers.Win, 600));
        }

        [Test]
        public static void OtherChordsPassThrough()
        {
            var chords = new HotkeyChords(new[] { V });
            Check.Equal(KeyVerdict.Pass, chords.OnKey(V, true, Modifiers.None, 0));
            Check.Equal(KeyVerdict.Pass, chords.OnKey(V, false, Modifiers.None, 10));
            Check.Equal(KeyVerdict.Pass, chords.OnKey(V, true, Modifiers.Ctrl, 20));
            Check.Equal(KeyVerdict.Pass, chords.OnKey(V, true, Modifiers.Win | Modifiers.Shift, 30));
            Check.Equal(KeyVerdict.Pass, chords.OnKey('A', true, Modifiers.Win, 40));
        }

        [Test]
        public static void MissedReleaseDoesNotEatLaterTyping()
        {
            var chords = new HotkeyChords(new[] { V });
            chords.OnKey(V, true, Modifiers.Win, uint.MaxValue - 100);
            Check.Equal(KeyVerdict.Swallow, chords.OnKey(V, true, Modifiers.None, 400));
            Check.Equal(KeyVerdict.Pass, chords.OnKey(V, true, Modifiers.None, 60000));
            Check.Equal(KeyVerdict.Pass, chords.OnKey(V, false, Modifiers.None, 60050));
        }
    }
}
