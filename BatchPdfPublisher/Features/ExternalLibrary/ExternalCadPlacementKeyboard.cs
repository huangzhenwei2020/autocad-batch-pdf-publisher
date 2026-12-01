using System;
using System.Runtime.InteropServices;

namespace BatchPdfPublisher.Services
{
    internal sealed class ExternalCadPlacementKeyboard : IDisposable
    {
        private const int LowLevelKeyboard = 13;
        private const int KeyDown = 0x100, KeyUp = 0x101;
        private const int RootWindow = 2;
        private readonly IntPtr _owner;
        private readonly Action<string> _apply;
        private readonly HookCallback _callback;
        private IntPtr _hook;
        private int _pressed;

        internal ExternalCadPlacementKeyboard(IntPtr owner, Action<string> apply)
        {
            _owner = owner;
            _apply = apply;
            _callback = Filter;
            if (owner != IntPtr.Zero)
                _hook = SetWindowsHookEx(LowLevelKeyboard, _callback, GetModuleHandle(null), 0);
        }

        internal bool IsActive => _hook != IntPtr.Zero;

        private IntPtr Filter(int code, IntPtr message, IntPtr data)
        {
            var kind = message.ToInt32();
            if (code == 0 && data != IntPtr.Zero && (kind == KeyDown || kind == KeyUp))
            {
                // AutoCAD's dynamic input can consume the original key before PreTranslateMessage.
                // Only handle these three keys while this CAD drawing window has the foreground.
                if (GetForegroundWindow() != _owner)
                    _pressed = 0;
                else
                {
                    var key = Marshal.ReadInt32(data);
                    // Unicode input uses VK_PACKET, with the character in the scan-code field.
                    if (key == 0xe7)
                    {
                        key = Marshal.ReadInt32(data, sizeof(int));
                        if (key >= 'a' && key <= 'z') key -= 'a' - 'A';
                    }
                    if (HandleKey(key, kind == KeyUp)) return new IntPtr(1);
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        private bool HandleKey(int key, bool released)
        {
            int bit;
            string command;
            switch (key)
            {
                case 'Z': bit = 1; command = "Z"; break;
                case 'S': bit = 2; command = "S"; break;
                case 'A': bit = 4; command = "A"; break;
                default: return false;
            }

            var wasPressed = (_pressed & bit) != 0;
            if (released)
            {
                _pressed &= ~bit;
                return wasPressed;
            }
            if (wasPressed) return true;
            if (KeyIsDown(0x10) || KeyIsDown(0x11) || KeyIsDown(0x12) ||
                KeyIsDown(0x5b) || KeyIsDown(0x5c)) return false;
            _pressed |= bit;
            _apply(command);
            return true;
        }

        private static bool KeyIsDown(int key) => GetAsyncKeyState(key) < 0;

        internal void RefreshAtCursor(IntPtr viewWindow)
        {
            if (!GetCursorPos(out var cursor)) return;
            if (viewWindow == IntPtr.Zero || GetAncestor(viewWindow, RootWindow) != _owner)
                viewWindow = WindowFromPoint(cursor);
            if (viewWindow == IntPtr.Zero || GetAncestor(viewWindow, RootWindow) != _owner ||
                !ScreenToClient(viewWindow, ref cursor)) return;
            const uint mouseMove = 0x200;
            var coordinates = new IntPtr((cursor.X & 0xffff) | (cursor.Y << 16));
            PostMessage(viewWindow, mouseMove, IntPtr.Zero, coordinates);
        }

        public void Dispose()
        {
            if (_hook == IntPtr.Zero) return;
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
            GC.KeepAlive(_callback);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ScreenPoint { internal int X, Y; }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr HookCallback(int code, IntPtr message, IntPtr data);

        [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", ExactSpelling = true)]
        private static extern IntPtr SetWindowsHookEx(int method, HookCallback callback, IntPtr module, uint thread);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string module);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr window, int flag);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out ScreenPoint point);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(ScreenPoint point);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ScreenToClient(IntPtr window, ref ScreenPoint point);

        [DllImport("user32.dll", EntryPoint = "PostMessageW", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr value, IntPtr flags);
    }
}
