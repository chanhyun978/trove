using System;
using System.Collections.Generic;

namespace Trove
{
    [Flags]
    public enum Modifiers { None = 0, Win = 1, Ctrl = 2, Alt = 4, Shift = 8 }

    public enum KeyVerdict { Pass, Swallow, Trigger }

    /// <summary>Win만 눌린 상태의 지정 키를 가로챌지 정한다. 삼킨 키는 반복 입력과 뗌까지 삼킨다.</summary>
    public sealed class HotkeyChords
    {
        // 자동 반복은 길어도 1초 안에 온다. 잠금 화면 등에서 뗌을 놓친 키가 계속 먹통이 되지 않게 한다.
        const uint StaleAfterMs = 1500;

        readonly HashSet<int> keys;
        readonly Dictionary<int, uint> held = new Dictionary<int, uint>();

        public HotkeyChords(IEnumerable<int> keys)
        {
            this.keys = new HashSet<int>(keys);
        }

        public KeyVerdict OnKey(int key, bool down, Modifiers modifiers, uint timeMs)
        {
            if (!keys.Contains(key)) return KeyVerdict.Pass;

            uint last;
            bool isHeld = held.TryGetValue(key, out last) && unchecked(timeMs - last) < StaleAfterMs;
            if (!down)
            {
                return held.Remove(key) ? KeyVerdict.Swallow : KeyVerdict.Pass;
            }
            if (isHeld)
            {
                held[key] = timeMs;
                return KeyVerdict.Swallow;
            }
            held.Remove(key);
            if (modifiers != Modifiers.Win) return KeyVerdict.Pass;
            held[key] = timeMs;
            return KeyVerdict.Trigger;
        }
    }
}
