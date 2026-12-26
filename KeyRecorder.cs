using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace WindowsCleaner
{
    /// <summary>
    /// Fängt die Tastatur ab, solange er läuft: Jede Taste wird nur gemeldet und kommt weder bei Windows
    /// noch bei Programmen an (Win+E öffnet also keinen Explorer). Muss auf dem UI-Thread gestartet werden.
    /// Strg+Alt+Entf lässt Windows grundsätzlich nicht abfangen.
    /// </summary>
    internal sealed class KeyRecorder : IDisposable
    {
        /// <summary>Aktuelle Kombination in fester Reihenfolge (Win, Ctrl, Alt, Shift, Taste) – bleibt nach dem Loslassen stehen.</summary>
        public event Action<IReadOnlyList<string>>? CombinationChanged;

        private static readonly string[] Modifiers = { "Win", "Ctrl", "Alt", "Shift" };

        private readonly HookProc _proc;          // Referenz halten, sonst räumt der GC den Rückruf weg
        private readonly HashSet<uint> _down = new();
        private IntPtr _hook;

        public KeyRecorder() => _proc = OnKey;

        public bool Start()
        {
            if (_hook == IntPtr.Zero)
                _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
            return _hook != IntPtr.Zero;
        }

        public void Dispose()
        {
            if (_hook != IntPtr.Zero)
                UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
            _down.Clear();
        }

        private IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code < 0) return CallNextHookEx(_hook, code, wParam, lParam);

            var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            bool up = (int)wParam is WM_KEYUP or WM_SYSKEYUP;
            if (up)
            {
                // Schon vor dem Start gedrückt: Loslassen muss Windows erfahren, sonst "klemmt" die Taste.
                return _down.Remove(data.vkCode) ? 1 : CallNextHookEx(_hook, code, wParam, lParam);
            }

            // AltGr schickt ein künstliches Strg voraus
            if (data.vkCode == VK_LCONTROL && (data.scanCode & 0x200) != 0) return 1;

            if (_down.Add(data.vkCode) && KeyName(data.vkCode) != null)
            {
                var keys = _down.Select(KeyName).OfType<string>().Distinct().ToList();
                CombinationChanged?.Invoke(Modifiers.Where(keys.Contains).Concat(keys.Where(k => !Modifiers.Contains(k))).ToList());
            }
            return 1;
        }

        /// <summary>Tastenname in der Schreibweise des Katalogs.</summary>
        private static string? KeyName(uint vk) => vk switch
        {
            0x5B or 0x5C => "Win",
            0x11 or 0xA2 or 0xA3 => "Ctrl",
            0x12 or 0xA4 or 0xA5 => "Alt",
            0x10 or 0xA0 or 0xA1 => "Shift",
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x13 or 0x03 => "Pause",
            0x1B => "Esc",
            0x20 => "Space",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2C => "PrtScn",
            0x2E => "Del",
            0x6B or 0xBB => "Plus",
            0x6D or 0xBD => "Minus",
            0xBE => ".",
            0xBC => ",",
            >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
            >= 0x60 and <= 0x69 => ((char)('0' + vk - 0x60)).ToString(),
            >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
            _ => null
        };

        private const int WH_KEYBOARD_LL = 13, WM_KEYUP = 0x101, WM_SYSKEYUP = 0x105;
        private const uint VK_LCONTROL = 0xA2;

        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowsHookExW")]
        private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);

        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? name);
    }
}
