using System;
using System.Runtime.InteropServices;

namespace KeyPulse.Core
{
    /// <summary>
    /// Low-level input primitives.
    /// Foreground: SendInput (scan codes, so games that read raw input see real keys).
    /// Background: PostMessage straight to the target window, no focus needed.
    /// </summary>
    internal static class Send
    {
        /// <summary>Tag put on every event we inject, so our own hook can ignore it.</summary>
        public static readonly IntPtr Tag = new IntPtr(0x4B504C53);

        static readonly int InputSize = Marshal.SizeOf(typeof(Native.INPUT));

        // ---------------- foreground (SendInput) ----------------

        static bool UseScanCode(int vk, int scan)
        {
            if (scan == 0) return false;
            if (vk == 0x13 || vk == 0x2C) return false;          // Pause, PrintScreen: send by VK
            if (vk >= 0xA6 && vk <= 0xB7) return false;          // browser / media keys
            return true;
        }

        public static void Key(int vk, int scan, bool ext, bool up)
        {
            uint flags = up ? Native.KEYEVENTF_KEYUP : 0;
            if (ext) flags |= Native.KEYEVENTF_EXTENDEDKEY;
            if (UseScanCode(vk, scan)) flags |= Native.KEYEVENTF_SCANCODE;
            var input = new Native.INPUT { type = Native.INPUT_KEYBOARD };
            input.U.ki = new Native.KEYBDINPUT
            {
                wVk = (ushort)vk,
                wScan = (ushort)scan,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = Tag,
            };
            Native.SendInput(1, new[] { input }, InputSize);
        }

        public static void MouseButton(int button, bool up)
        {
            uint flags, data = 0;
            switch (button)
            {
                case 1: flags = up ? Native.MOUSEEVENTF_RIGHTUP : Native.MOUSEEVENTF_RIGHTDOWN; break;
                case 2: flags = up ? Native.MOUSEEVENTF_MIDDLEUP : Native.MOUSEEVENTF_MIDDLEDOWN; break;
                case 3: flags = up ? Native.MOUSEEVENTF_XUP : Native.MOUSEEVENTF_XDOWN; data = Native.XBUTTON1; break;
                case 4: flags = up ? Native.MOUSEEVENTF_XUP : Native.MOUSEEVENTF_XDOWN; data = Native.XBUTTON2; break;
                default: flags = up ? Native.MOUSEEVENTF_LEFTUP : Native.MOUSEEVENTF_LEFTDOWN; break;
            }
            var input = new Native.INPUT { type = Native.INPUT_MOUSE };
            input.U.mi = new Native.MOUSEINPUT { dwFlags = flags, mouseData = data, dwExtraInfo = Tag };
            Native.SendInput(1, new[] { input }, InputSize);
        }

        public static void Wheel(int delta)
        {
            var input = new Native.INPUT { type = Native.INPUT_MOUSE };
            input.U.mi = new Native.MOUSEINPUT { dwFlags = Native.MOUSEEVENTF_WHEEL, mouseData = unchecked((uint)delta), dwExtraInfo = Tag };
            Native.SendInput(1, new[] { input }, InputSize);
        }

        // ---------------- background (PostMessage) ----------------

        /// <summary>Window messages carry the generic VK for modifiers (L/R is in the scan code / extended bit).</summary>
        static int GenericVk(int vk)
        {
            switch (vk)
            {
                case 0xA0: case 0xA1: return 0x10; // Shift
                case 0xA2: case 0xA3: return 0x11; // Ctrl
                case 0xA4: case 0xA5: return 0x12; // Alt
                default: return vk;
            }
        }

        /// <summary>The control inside the target that has keyboard focus (e.g. the edit box), else the window itself.</summary>
        public static IntPtr KeyTarget(IntPtr top) => KeyTarget(top, out _);

        /// <summary>
        /// Where background keys should go. Uses the focused control if there is one; otherwise, for
        /// windows that contain a text box (Notepad, chat tools…), that text box. isEdit tells the caller
        /// to type characters (WM_CHAR) instead of raw key messages.
        /// </summary>
        public static IntPtr KeyTarget(IntPtr top, out bool isEdit)
        {
            IntPtr h = top;
            try
            {
                uint tid = Native.GetWindowThreadProcessId(top, out _);
                var info = new Native.GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(Native.GUITHREADINFO)) };
                if (tid != 0 && Native.GetGUIThreadInfo(tid, ref info) && info.hwndFocus != IntPtr.Zero &&
                    (info.hwndFocus == top || Native.IsChild(top, info.hwndFocus)))
                    h = info.hwndFocus;
                if (h == top || !IsEditClass(WindowUtil.GetClass(h)))
                {
                    IntPtr edit = FindEditChild(top);
                    if (edit != IntPtr.Zero) h = edit;
                }
            }
            catch { }
            isEdit = h != top && IsEditClass(WindowUtil.GetClass(h));
            return h;
        }

        static bool IsEditClass(string cls) =>
            !string.IsNullOrEmpty(cls) &&
            (cls.IndexOf("edit", StringComparison.OrdinalIgnoreCase) >= 0 || cls.StartsWith("Scintilla", StringComparison.Ordinal));

        static IntPtr FindEditChild(IntPtr top)
        {
            IntPtr found = IntPtr.Zero;
            Native.EnumChildWindows(top, (h, l) =>
            {
                if (Native.IsWindowVisible(h) && IsEditClass(WindowUtil.GetClass(h)))
                {
                    found = h;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>The character a key produces with the given modifiers, or null (arrows, F-keys, Ctrl combos…).</summary>
        public static char? CharFor(int vk, int scan, int mods)
        {
            if ((mods & (KeyNames.ModCtrl | KeyNames.ModAlt | KeyNames.ModWin)) != 0) return null;
            if (KeyNames.IsModifierVk(vk)) return null;
            try
            {
                var state = new byte[256];
                if ((mods & KeyNames.ModShift) != 0) { state[0x10] = 0x80; state[0xA0] = 0x80; }
                var sb = new System.Text.StringBuilder(8);
                int n = Native.ToUnicode((uint)vk, (uint)scan, state, sb, sb.Capacity, 4 /* don't touch keyboard state */);
                if (n == 1 && sb[0] != 0x1B) return sb[0];
            }
            catch { }
            // Fallback (some IME layouts make ToUnicode return nothing): plain US mapping.
            bool shift = (mods & KeyNames.ModShift) != 0;
            if (vk >= 0x41 && vk <= 0x5A) return shift ? (char)vk : char.ToLowerInvariant((char)vk);
            if (vk >= 0x30 && vk <= 0x39 && !shift) return (char)vk;
            if (vk >= 0x60 && vk <= 0x69) return (char)('0' + (vk - 0x60));
            switch (vk)
            {
                case 0x20: return ' ';
                case 0x0D: return '\r';
                case 0x09: return '\t';
                case 0x08: return '\b';
            }
            return null;
        }

        public static void PostChar(IntPtr hwnd, char c, int scan)
        {
            uint lp = 1u | ((uint)(scan & 0xFF) << 16);
            Native.PostMessage(hwnd, Native.WM_CHAR, new IntPtr(c), Native.LParam(lp));
        }

        public static void PostKey(IntPtr hwnd, int vk, int scan, bool ext, bool up, bool altHeld)
        {
            int mvk = GenericVk(vk);
            uint lp = 1u | ((uint)(scan & 0xFF) << 16);
            if (ext) lp |= 1u << 24;
            bool isAlt = mvk == 0x12;
            if (altHeld && !(isAlt && up)) lp |= 1u << 29;
            if (up) lp |= (1u << 30) | (1u << 31);

            uint msg;
            if (isAlt) msg = up ? Native.WM_KEYUP : Native.WM_SYSKEYDOWN;
            else if (altHeld || mvk == 0x79 /* F10 */) msg = up ? Native.WM_SYSKEYUP : Native.WM_SYSKEYDOWN;
            else msg = up ? Native.WM_KEYUP : Native.WM_KEYDOWN;

            Native.PostMessage(hwnd, msg, new IntPtr(mvk), Native.LParam(lp));
        }

        /// <summary>Finds the deepest child under a client point of <paramref name="top"/>.</summary>
        static IntPtr ChildAt(IntPtr top, ref Native.POINT pt)
        {
            IntPtr target = top;
            for (int guard = 0; guard < 10; guard++)
            {
                IntPtr child = Native.ChildWindowFromPointEx(target, pt,
                    Native.CWP_SKIPINVISIBLE | Native.CWP_SKIPDISABLED | Native.CWP_SKIPTRANSPARENT);
                if (child == IntPtr.Zero || child == target) break;
                Native.MapWindowPoints(target, child, ref pt, 1);
                target = child;
            }
            return target;
        }

        /// <param name="kind">0 = down, 1 = up, 2 = double-click down</param>
        public static void PostMouse(IntPtr top, int button, int kind, Native.POINT client)
        {
            var pt = client;
            IntPtr target = ChildAt(top, ref pt);
            IntPtr lp = Native.LParam((uint)(((pt.Y & 0xFFFF) << 16) | (pt.X & 0xFFFF)));

            uint mk, down, upMsg, dbl, x = 0;
            switch (button)
            {
                case 1: mk = Native.MK_RBUTTON; down = Native.WM_RBUTTONDOWN; upMsg = Native.WM_RBUTTONUP; dbl = Native.WM_RBUTTONDBLCLK; break;
                case 2: mk = Native.MK_MBUTTON; down = Native.WM_MBUTTONDOWN; upMsg = Native.WM_MBUTTONUP; dbl = Native.WM_MBUTTONDBLCLK; break;
                case 3: mk = Native.MK_XBUTTON1; down = Native.WM_XBUTTONDOWN; upMsg = Native.WM_XBUTTONUP; dbl = Native.WM_XBUTTONDBLCLK; x = Native.XBUTTON1 << 16; break;
                case 4: mk = Native.MK_XBUTTON2; down = Native.WM_XBUTTONDOWN; upMsg = Native.WM_XBUTTONUP; dbl = Native.WM_XBUTTONDBLCLK; x = Native.XBUTTON2 << 16; break;
                default: mk = Native.MK_LBUTTON; down = Native.WM_LBUTTONDOWN; upMsg = Native.WM_LBUTTONUP; dbl = Native.WM_LBUTTONDBLCLK; break;
            }

            if (kind != 1) Native.PostMessage(target, Native.WM_MOUSEMOVE, IntPtr.Zero, lp);
            uint msg = kind == 0 ? down : kind == 1 ? upMsg : dbl;
            uint wp = (kind == 1 ? 0u : mk) | x;
            Native.PostMessage(target, msg, Native.LParam(wp), lp);
        }

        public static void PostWheel(IntPtr top, int delta, Native.POINT screen)
        {
            IntPtr target = KeyTarget(top);
            uint wp = (uint)((delta & 0xFFFF) << 16);
            IntPtr lp = Native.LParam((uint)(((screen.Y & 0xFFFF) << 16) | (screen.X & 0xFFFF)));
            Native.PostMessage(target, Native.WM_MOUSEWHEEL, Native.LParam(wp), lp);
        }
    }
}
