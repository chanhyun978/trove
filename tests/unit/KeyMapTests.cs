namespace Trove.Tests
{
    static class KeyMapTests
    {
        const int Space = 0x20, Left = 0x25, Escape = 0x1B, ShiftKey = 0x10, Slash = 0xBF, OpenBracket = 0xDB, Plus = 0xBB;

        static Command? Key(KeyMode mode, int key, Modifiers modifiers = Modifiers.None)
        {
            return new KeyMap().Resolve(mode, false, false, key, modifiers);
        }

        [Test]
        public static void LettersAreTypedWhileSearching()
        {
            foreach (int key in new int[] { 'J', 'K', 'G', 'D', 'Y', 'Q', Slash }) Check.Equal(null, Key(KeyMode.Search, key));
            Check.Equal(Command.Down, Key(KeyMode.Search, 'J', Modifiers.Ctrl));
            Check.Equal(Command.HalfDown, Key(KeyMode.Search, 'D', Modifiers.Ctrl));
            Check.Equal(Command.StartCommands, Key(KeyMode.Search, OpenBracket, Modifiers.Ctrl));
        }

        [Test]
        public static void SpacePreviewsOnlyWhenItCannotBeASearchSpace()
        {
            var map = new KeyMap();
            Check.Equal(null, map.Resolve(KeyMode.Search, false, false, Space, Modifiers.None));
            Check.Equal(Command.Look, map.Resolve(KeyMode.Search, true, false, Space, Modifiers.None));
            Check.Equal(Command.Look, map.Resolve(KeyMode.Search, false, true, Space, Modifiers.None));
            Check.Equal(Command.Look, map.Resolve(KeyMode.Command, false, false, Space, Modifiers.None));
        }

        [Test]
        public static void ArrowsMoveTheCaretWhileThereIsAQuery()
        {
            var map = new KeyMap();
            Check.Equal(null, map.Resolve(KeyMode.Search, false, true, Left, Modifiers.None));
            Check.Equal(Command.StepBack, map.Resolve(KeyMode.Search, true, false, Left, Modifiers.None));
        }

        [Test]
        public static void TwoLetterCommands()
        {
            var map = new KeyMap();
            Check.Equal(null, map.Resolve(KeyMode.Command, true, false, 'G', Modifiers.None));
            Check.Equal(Command.First, map.Resolve(KeyMode.Command, true, false, 'G', Modifiers.None));

            map.Resolve(KeyMode.Command, true, false, 'G', Modifiers.None);
            Check.Equal(null, map.Resolve(KeyMode.Command, true, false, ShiftKey, Modifiers.Shift));
            Check.Equal(Command.PreviousMode, map.Resolve(KeyMode.Command, true, false, 'T', Modifiers.Shift));

            map.Resolve(KeyMode.Command, true, false, 'D', Modifiers.None);
            Check.Equal(Command.Down, map.Resolve(KeyMode.Command, true, false, 'J', Modifiers.None));
            Check.Equal(null, map.Resolve(KeyMode.Command, true, false, 'D', Modifiers.None));
            Check.Equal(Command.Remove, map.Resolve(KeyMode.Command, true, false, 'D', Modifiers.None));
            Check.Equal(null, map.Resolve(KeyMode.Command, true, false, 'D', Modifiers.None));
            map.Reset();
            Check.Equal(null, map.Resolve(KeyMode.Command, true, false, 'D', Modifiers.None));
        }

        [Test]
        public static void ViewerKeysFollowTheImage()
        {
            Check.Equal(Command.StepForward, Key(KeyMode.Command, 'L'));
            Check.Equal(Command.Down, Key(KeyMode.Viewer, 'L'));
            Check.Equal(Command.Quit, Key(KeyMode.Command, 'Q'));
            Check.Equal(Command.Dismiss, Key(KeyMode.Viewer, 'Q'));
            Check.Equal(null, Key(KeyMode.Command, Plus, Modifiers.Shift));
            Check.Equal(Command.ZoomIn, Key(KeyMode.Viewer, Plus, Modifiers.Shift));
            Check.Equal(Command.Dismiss, Key(KeyMode.Viewer, Escape));
        }

        [Test]
        public static void HoldingAKeyRepeatsMovementOnly()
        {
            Check.Equal(true, KeyMap.Repeats(Command.Down));
            Check.Equal(false, KeyMap.Repeats(Command.Look));
            Check.Equal(false, KeyMap.Repeats(Command.Activate));
        }
    }
}
