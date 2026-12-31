using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Trove
{
    /// <summary>합성 키 입력. 모두 표식을 달아 자기 훅이 다시 처리하지 않게 한다.</summary>
    public static class SyntheticKeys
    {
        public static readonly IntPtr Marker = new IntPtr(0x54524F56);

        const ushort Unassigned = 0xE8;
        const ushort VkControl = 0x11, VkV = 0x56;
        const uint ExtendedKey = 1, KeyUp = 2;
        const int InputKeyboard = 1;
        static readonly ushort[] ModifierKeys = { 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C };

        /// <summary>Win만 눌렀다 뗀 것으로 보이면 시작 메뉴가 뜬다. 사이에 의미 없는 키를 끼운다.</summary>
        public static void SendMask()
        {
            Send(Key(Unassigned, false), Key(Unassigned, true));
        }

        public static void SendPaste()
        {
            var inputs = new List<Input>();
            foreach (ushort key in ModifierKeys)
                if (IsDown(key)) inputs.Add(Key(key, true));
            inputs.Add(Key(VkControl, false));
            inputs.Add(Key(VkV, false));
            inputs.Add(Key(VkV, true));
            inputs.Add(Key(VkControl, true));
            Send(inputs.ToArray());
        }

        public static bool IsDown(int key)
        {
            return (GetAsyncKeyState(key) & 0x8000) != 0;
        }

        static Input Key(ushort key, bool up)
        {
            bool extended = key == 0xA3 || key == 0xA5 || key == 0x5B || key == 0x5C;
            return new Input
            {
                Type = InputKeyboard,
                Key = key,
                Scan = (ushort)MapVirtualKey(key, 0),
                Flags = (up ? KeyUp : 0) | (extended ? ExtendedKey : 0),
                ExtraInfo = Marker,
            };
        }

        static void Send(params Input[] inputs)
        {
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Input)));
        }

        // INPUT 공용체는 가장 큰 MOUSEINPUT 때문에 x64에서 40바이트다.
        [StructLayout(LayoutKind.Explicit, Size = 40)]
        struct Input
        {
            [FieldOffset(0)] public int Type;
            [FieldOffset(8)] public ushort Key;
            [FieldOffset(10)] public ushort Scan;
            [FieldOffset(12)] public uint Flags;
            [FieldOffset(24)] public IntPtr ExtraInfo;
        }

        [DllImport("user32")] static extern uint SendInput(uint count, Input[] inputs, int size);
        [DllImport("user32")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32")] static extern uint MapVirtualKey(uint code, uint mapType);
    }

    /// <summary>전용 스레드의 WH_KEYBOARD_LL 훅. Win+지정 키를 가로채 onTrigger를 부른다.</summary>
    public sealed class KeyboardHook : IDisposable
    {
        const int WhKeyboardLl = 13;
        const int WmKeyDown = 0x100, WmSysKeyDown = 0x104;

        readonly HotkeyChords chords;
        readonly Action<int> onTrigger;
        readonly HookProc proc;
        readonly MessageThread thread;
        IntPtr hook;

        /// <param name="onTrigger">훅 스레드에서 불린다. 바로 돌아와야 한다.</param>
        public KeyboardHook(IEnumerable<int> keys, Action<int> onTrigger)
        {
            chords = new HotkeyChords(keys);
            this.onTrigger = onTrigger;
            // 네이티브가 쥐는 대리자라 필드로 잡아 두지 않으면 수집된다.
            proc = OnKey;
            thread = new MessageThread("Trove.Keyboard", Ignore);
            int error = 0;
            thread.Run(() =>
            {
                System.Threading.Thread.CurrentThread.Priority = System.Threading.ThreadPriority.Highest;
                hook = SetWindowsHookEx(WhKeyboardLl, proc, GetModuleHandle(null), 0);
                if (hook == IntPtr.Zero) error = Marshal.GetLastWin32Error();
            }).Wait();
            if (hook == IntPtr.Zero)
            {
                thread.Dispose();
                throw new Win32Exception(error);
            }
        }

        static IntPtr Ignore(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled) { return IntPtr.Zero; }

        IntPtr OnKey(int code, IntPtr message, ref KeyInfo info)
        {
            if (code < 0 || info.ExtraInfo == SyntheticKeys.Marker) return CallNextHookEx(hook, code, message, ref info);

            int msg = message.ToInt32();
            bool down = msg == WmKeyDown || msg == WmSysKeyDown;
            var verdict = chords.OnKey(info.Key, down, CurrentModifiers(), info.Time);
            if (verdict == KeyVerdict.Pass) return CallNextHookEx(hook, code, message, ref info);
            if (verdict == KeyVerdict.Trigger)
            {
                SyntheticKeys.SendMask();
                onTrigger(info.Key);
            }
            return new IntPtr(1);
        }

        // 훅이 놓친 키(관리자 창, 잠금 화면)가 있을 수 있어 직접 세지 않고 시스템 상태를 읽는다.
        static Modifiers CurrentModifiers()
        {
            var held = Modifiers.None;
            if (SyntheticKeys.IsDown(0x5B) || SyntheticKeys.IsDown(0x5C)) held |= Modifiers.Win;
            if (SyntheticKeys.IsDown(0x11)) held |= Modifiers.Ctrl;
            if (SyntheticKeys.IsDown(0x12)) held |= Modifiers.Alt;
            if (SyntheticKeys.IsDown(0x10)) held |= Modifiers.Shift;
            return held;
        }

        public void Dispose()
        {
            thread.Run(() => { UnhookWindowsHookEx(hook); }).Wait();
            thread.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct KeyInfo
        {
            public int Key;
            public int Scan;
            public int Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }

        delegate IntPtr HookProc(int code, IntPtr message, ref KeyInfo info);

        [DllImport("user32", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
        [DllImport("user32")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, ref KeyInfo info);
        [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    }

    public static class Foreground
    {
        const int PasteWaitMs = 600;

        public static IntPtr Current { get { return GetForegroundWindow(); } }

        /// <summary>창을 앞으로 가져와 키보드 입력을 받게 한다.</summary>
        public static bool Take(IntPtr window)
        {
            // 방금 입력을 보낸 프로세스만 SetForegroundWindow를 쓸 수 있다.
            SyntheticKeys.SendMask();
            SetForegroundWindow(window);
            if (GetForegroundWindow() == window) return true;

            uint pid;
            uint owner = GetWindowThreadProcessId(GetForegroundWindow(), out pid), self = GetCurrentThreadId();
            if (owner == 0 || owner == self || !AttachThreadInput(self, owner, true)) return false;
            try
            {
                BringWindowToTop(window);
                SetForegroundWindow(window);
            }
            finally
            {
                AttachThreadInput(self, owner, false);
            }
            return GetForegroundWindow() == window;
        }

        public static void Restore(IntPtr window)
        {
            if (window != IntPtr.Zero && IsWindow(window)) SetForegroundWindow(window);
        }

        /// <summary>target이 실제로 앞에 온 뒤에만 Ctrl+V를 보낸다. 끝내 안 오면 false.</summary>
        public static async Task<bool> PasteInto(IntPtr target)
        {
            if (target == IntPtr.Zero || !IsWindow(target)) return false;
            for (int waited = 0; GetForegroundWindow() != target; waited += 15)
            {
                if (waited >= PasteWaitMs) return false;
                if (waited % 150 == 0) SetForegroundWindow(target);
                await Task.Delay(15);
            }
            SyntheticKeys.SendPaste();
            return true;
        }

        [DllImport("user32")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32")] static extern bool BringWindowToTop(IntPtr window);
        [DllImport("user32")] static extern bool IsWindow(IntPtr window);
        [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
        [DllImport("kernel32")] static extern uint GetCurrentThreadId();
    }
}
