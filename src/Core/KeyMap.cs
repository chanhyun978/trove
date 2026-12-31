using System.Collections.Generic;

namespace Trove
{
    public enum Command
    {
        Dismiss, Quit, NextMode, PreviousMode, Activate, ActivateAlternate, Copy, Remove, Look,
        Up, Down, PageUp, PageDown, HalfUp, HalfDown, First, Last, ScreenTop, ScreenMiddle, ScreenBottom,
        StepBack, StepForward, Back, DeleteWord, StartCommands, StartSearch, ZoomIn, ZoomOut, ZoomFit,
    }

    /// <summary>글자 키를 어떻게 읽을지. Search는 검색어로, 나머지는 명령으로 읽는다.</summary>
    public enum KeyMode { Search, Command, Viewer }

    /// <summary>지금 상황에서 키가 뜻하는 명령을 찾는다. 키는 Win32 가상 키 코드다.</summary>
    public sealed class KeyMap
    {
        const int Backspace = 0x08, Tab = 0x09, Enter = 0x0D, Escape = 0x1B, Space = 0x20;
        const int PageUp = 0x21, PageDown = 0x22, End = 0x23, Home = 0x24, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28, Delete = 0x2E;
        const int NumpadPlus = 0x6B, NumpadMinus = 0x6D, Plus = 0xBB, Minus = 0xBD, Slash = 0xBF, OpenBracket = 0xDB;

        struct Stroke
        {
            public int First, Key;
            public Modifiers Modifiers;
        }

        sealed class Table : Dictionary<Stroke, Command>
        {
            public void Add(Modifiers modifiers, int key, Command command) { Add(new Stroke { Key = key, Modifiers = modifiers }, command); }
            public void Add(int first, Modifiers modifiers, int key, Command command) { Add(new Stroke { First = first, Key = key, Modifiers = modifiers }, command); }
        }

        static readonly Table Everywhere = new Table
        {
            { Modifiers.None, Escape, Command.Dismiss },
            { Modifiers.None, Tab, Command.NextMode },
            { Modifiers.Shift, Tab, Command.PreviousMode },
            { Modifiers.None, Enter, Command.Activate },
            { Modifiers.Ctrl, Enter, Command.ActivateAlternate },
            { Modifiers.Shift, Delete, Command.Remove },
            { Modifiers.None, Up, Command.Up },
            { Modifiers.None, Down, Command.Down },
            { Modifiers.None, PageUp, Command.PageUp },
            { Modifiers.None, PageDown, Command.PageDown },
            { Modifiers.Ctrl, Home, Command.First },
            { Modifiers.Ctrl, End, Command.Last },
            { Modifiers.Ctrl, 'K', Command.Up },
            { Modifiers.Ctrl, 'J', Command.Down },
            { Modifiers.Ctrl, 'H', Command.StepBack },
            { Modifiers.Ctrl, 'L', Command.StepForward },
            { Modifiers.Ctrl, 'U', Command.HalfUp },
            { Modifiers.Ctrl, 'D', Command.HalfDown },
            { Modifiers.Ctrl, 'B', Command.PageUp },
            { Modifiers.Ctrl, 'F', Command.PageDown },
            { Modifiers.Ctrl, 'Y', Command.Copy },
            { Modifiers.Ctrl, 'P', Command.Look },
        };

        static readonly Table SearchOnly = new Table
        {
            { Modifiers.Ctrl, 'W', Command.DeleteWord },
            { Modifiers.Ctrl, OpenBracket, Command.StartCommands },
        };

        static readonly Table WithoutQuery = new Table
        {
            { Modifiers.None, Left, Command.StepBack },
            { Modifiers.None, Right, Command.StepForward },
            { Modifiers.None, Backspace, Command.Back },
        };

        static readonly Table Letters = new Table
        {
            { Modifiers.Ctrl, OpenBracket, Command.Dismiss },
            { Modifiers.None, Space, Command.Look },
            { Modifiers.None, Backspace, Command.Back },
            { Modifiers.None, Left, Command.StepBack },
            { Modifiers.None, Right, Command.StepForward },
            { Modifiers.None, 'K', Command.Up },
            { Modifiers.None, 'J', Command.Down },
            { Modifiers.None, 'H', Command.StepBack },
            { Modifiers.None, 'L', Command.StepForward },
            { 'G', Modifiers.None, 'G', Command.First },
            { Modifiers.Shift, 'G', Command.Last },
            { Modifiers.Shift, 'H', Command.ScreenTop },
            { Modifiers.Shift, 'M', Command.ScreenMiddle },
            { Modifiers.Shift, 'L', Command.ScreenBottom },
            { 'G', Modifiers.None, 'T', Command.NextMode },
            { 'G', Modifiers.Shift, 'T', Command.PreviousMode },
            { Modifiers.None, 'O', Command.Activate },
            { Modifiers.Shift, 'O', Command.ActivateAlternate },
            { Modifiers.None, 'Y', Command.Copy },
            { 'D', Modifiers.None, 'D', Command.Remove },
            { Modifiers.None, 'Q', Command.Quit },
            { Modifiers.None, 'I', Command.StartSearch },
            { Modifiers.None, 'A', Command.StartSearch },
            { Modifiers.None, Slash, Command.StartSearch },
        };

        // Letters보다 먼저 본다.
        static readonly Table ViewerOnly = new Table
        {
            { Modifiers.None, 'H', Command.Up },
            { Modifiers.None, 'L', Command.Down },
            { Modifiers.None, Left, Command.Up },
            { Modifiers.None, Right, Command.Down },
            { Modifiers.None, 'Q', Command.Dismiss },
            { Modifiers.None, Plus, Command.ZoomIn },
            { Modifiers.Shift, Plus, Command.ZoomIn },
            { Modifiers.None, NumpadPlus, Command.ZoomIn },
            { Modifiers.None, Minus, Command.ZoomOut },
            { Modifiers.None, NumpadMinus, Command.ZoomOut },
            { Modifiers.None, '0', Command.ZoomFit },
        };

        // gg처럼 두 번 치는 명령의 첫 글자. 없으면 0.
        int first;

        /// <param name="noQuery">검색어가 비어 있다.</param>
        /// <param name="onList">마지막으로 한 일이 글자 입력이 아니라 목록 이동이다. 이때 Space는 띄어쓰기가 아니다.</param>
        /// <returns>명령이 아니면 null.</returns>
        public Command? Resolve(KeyMode mode, bool noQuery, bool onList, int key, Modifiers modifiers)
        {
            int pending = first;
            // Shift를 누르는 것 자체도 키 입력으로 온다. gT의 g를 잊지 않는다.
            if (IsModifier(key)) return null;
            first = 0;

            if (mode == KeyMode.Search)
            {
                if (key == Space && modifiers == Modifiers.None && (noQuery || onList)) return Command.Look;
                return Find(0, key, modifiers, SearchOnly, noQuery ? WithoutQuery : null, Everywhere);
            }

            var letters = mode == KeyMode.Viewer ? ViewerOnly : null;
            if (pending != 0)
            {
                var pair = Find(pending, key, modifiers, Letters);
                if (pair.HasValue) return pair;
            }
            if (modifiers == Modifiers.None && (key == 'G' || key == 'D'))
            {
                first = key;
                return null;
            }
            return Find(0, key, modifiers, letters, Letters, Everywhere);
        }

        /// <summary>두 글자 명령의 첫 글자를 잊는다.</summary>
        public void Reset() { first = 0; }

        static bool IsModifier(int key) { return (key >= 0x10 && key <= 0x12) || (key >= 0xA0 && key <= 0xA5) || key == 0x5B || key == 0x5C; }

        static Command? Find(int first, int key, Modifiers modifiers, params Table[] tables)
        {
            var stroke = new Stroke { First = first, Key = key, Modifiers = modifiers };
            foreach (var table in tables)
            {
                Command command;
                if (table != null && table.TryGetValue(stroke, out command)) return command;
            }
            return null;
        }

        /// <summary>목록을 옮기거나 고른 것을 들여다보는 명령인지. 이 뒤의 Space는 미리보기다.</summary>
        public static bool IsOnList(Command command)
        {
            return command == Command.Look || command == Command.StepBack || command == Command.StepForward
                || (command >= Command.Up && command <= Command.ScreenBottom);
        }

        /// <summary>누르고 있으면 반복해도 되는 명령인지. 나머지는 한 번 누를 때 한 번만 한다.</summary>
        public static bool Repeats(Command command)
        {
            switch (command)
            {
                case Command.Up:
                case Command.Down:
                case Command.PageUp:
                case Command.PageDown:
                case Command.HalfUp:
                case Command.HalfDown:
                case Command.StepBack:
                case Command.StepForward:
                case Command.Back:
                case Command.NextMode:
                case Command.PreviousMode:
                case Command.DeleteWord:
                case Command.ZoomIn:
                case Command.ZoomOut:
                case Command.Remove: return true;
                default: return false;
            }
        }
    }
}
