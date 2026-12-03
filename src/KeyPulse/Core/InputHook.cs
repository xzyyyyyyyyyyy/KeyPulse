using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace KeyPulse.Core
{
    internal struct CapturedKey
    {
        public int Vk, Scan, Mods;
        public bool Ext;
    }

    internal struct RecEvent
    {
        public bool IsMouse, Down, Ext;
        public int Vk, Scan, Button, X, Y;
        public uint Time; // GetTickCount-based milliseconds
    }

    /// <summary>
    /// Global low-level keyboard (and, while recording, mouse) hook on its own thread.
    /// Handles global hotkeys, "press a key to bind" capture and recording.
    /// Events are delivered on the UI dispatcher.
    /// </summary>
    internal sealed class InputHook : IDisposable
    {
        const uint MsgMouseOn = Native.WM_APP + 1, MsgMouseOff = Native.WM_APP + 2;

        readonly Dispatcher ui;
        readonly Native.LowLevelProc kbProc, msProc;
        readonly ManualResetEventSlim started = new ManualResetEventSlim(false);
        Thread thread;
        uint threadId;
        IntPtr kbHook, msHook;

        volatile int startVk = 0x78, startMods, recordVk = 0x77, recordMods;
        volatile bool capturing, recording;
        public volatile bool HotkeysEnabled = true;

        // Hook-thread state.
        readonly HashSet<uint> swallowUps = new HashSet<uint>();
        bool lctrl, rctrl, lshift, rshift, lalt, ralt, lwin, rwin;
        volatile bool capModPending;
        uint capModVk, capModScan;
        bool capModExt;

        public event Action<int> HotkeyPressed;
        public event Action<CapturedKey> KeyCaptured;
        public event Action<RecEvent> Recorded;

        public bool Installed => kbHook != IntPtr.Zero;

        public InputHook(Dispatcher ui)
        {
            this.ui = ui;
            kbProc = KbProc;
            msProc = MsProc;
        }

        public void Start()
        {
            thread = new Thread(Run) { IsBackground = true, Name = "KeyPulse input hook", Priority = ThreadPriority.Highest };
            thread.Start();
            started.Wait(3000);
        }

        public void SetHotkeys(int sVk, int sMods, int rVk, int rMods)
        {
            startVk = sVk; startMods = sMods; recordVk = rVk; recordMods = rMods;
        }

        public void BeginCapture()
        {
            capModPending = false;
            capturing = true;
        }

        public void CancelCapture()
        {
            capturing = false;
            capModPending = false;
        }

        public bool IsCapturing => capturing;

        public void SetRecording(bool on)
        {
            recording = on;
            if (threadId != 0) Native.PostThreadMessage(threadId, on ? MsgMouseOn : MsgMouseOff, IntPtr.Zero, IntPtr.Zero);
        }

        void Run()
        {
            threadId = Native.GetCurrentThreadId();
            IntPtr module = Native.GetModuleHandle(null);
            kbHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, kbProc, module, 0);
            started.Set();

            while (Native.GetMessage(out Native.MSG msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == MsgMouseOn)
                {
                    if (msHook == IntPtr.Zero) msHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, msProc, module, 0);
                    continue;
                }
                if (msg.message == MsgMouseOff)
                {
                    if (msHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(msHook); msHook = IntPtr.Zero; }
                    continue;
                }
                Native.TranslateMessage(ref msg);
                Native.DispatchMessage(ref msg);
            }

            if (msHook != IntPtr.Zero) Native.UnhookWindowsHookEx(msHook);
            if (kbHook != IntPtr.Zero) Native.UnhookWindowsHookEx(kbHook);
            msHook = kbHook = IntPtr.Zero;
        }

        void TrackMods(uint vk, bool down)
        {
            switch (vk)
            {
                case 0xA2: lctrl = down; break;
                case 0xA3: rctrl = down; break;
                case 0xA0: lshift = down; break;
                case 0xA1: rshift = down; break;
                case 0xA4: lalt = down; break;
                case 0xA5: ralt = down; break;
                case 0x5B: lwin = down; break;
                case 0x5C: rwin = down; break;
            }
        }

        int TrackedMods()
        {
            int m = 0;
            if (lctrl || rctrl) m |= KeyNames.ModCtrl;
            if (lshift || rshift) m |= KeyNames.ModShift;
            if (lalt || ralt) m |= KeyNames.ModAlt;
            if (lwin || rwin) m |= KeyNames.ModWin;
            return m;
        }

        static bool AsyncDown(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

        /// <summary>Physical modifiers held right now (ignores modifiers we injected ourselves).</summary>
        int HotkeyMods()
        {
            int m = 0;
            if ((lctrl || rctrl) && AsyncDown(0x11)) m |= KeyNames.ModCtrl;
            if ((lshift || rshift) && AsyncDown(0x10)) m |= KeyNames.ModShift;
            if ((lalt || ralt) && AsyncDown(0x12)) m |= KeyNames.ModAlt;
            if ((lwin || rwin) && (AsyncDown(0x5B) || AsyncDown(0x5C))) m |= KeyNames.ModWin;
            return m;
        }

        IntPtr KbProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    var k = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                    uint msg = unchecked((uint)wParam.ToInt64());
                    bool down = msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN;
                    // Ignore only keys KeyPulse injected itself; keys from remote desktop / macro tools still count.
                    bool injected = (k.flags & Native.LLKHF_INJECTED) != 0 && k.dwExtraInfo == Send.Tag;
                    if (!injected)
                    {
                        uint vk = k.vkCode;
                        bool ext = (k.flags & Native.LLKHF_EXTENDED) != 0;
                        TrackMods(vk, down);

                        if (capturing)
                        {
                            if (Capture(vk, k.scanCode, ext, down)) return new IntPtr(1);
                        }
                        else if (swallowUps.Contains(vk))
                        {
                            // Key-up (or auto-repeat) of a key whose press we already consumed.
                            if (!down) swallowUps.Remove(vk);
                            return new IntPtr(1);
                        }
                        else if (down && HotkeysEnabled && !KeyNames.IsModifierVk((int)vk))
                        {
                            int mods = HotkeyMods();
                            int id = -1;
                            if (vk == startVk && mods == startMods) id = 0;
                            else if (vk == recordVk && mods == recordMods) id = 1;
                            if (id >= 0)
                            {
                                swallowUps.Add(vk);
                                Post(() => HotkeyPressed?.Invoke(id));
                                return new IntPtr(1);
                            }
                        }

                        if (recording)
                        {
                            var ev = new RecEvent { Down = down, Vk = (int)vk, Scan = (int)(k.scanCode & 0xFF), Ext = ext, Time = k.time };
                            Post(() => Recorded?.Invoke(ev));
                        }
                    }
                }
                catch { /* never let an exception escape a hook */ }
            }
            return Native.CallNextHookEx(kbHook, nCode, wParam, lParam);
        }

        bool Capture(uint vk, uint scan, bool ext, bool down)
        {
            if (down)
            {
                if (swallowUps.Contains(vk)) return true; // auto-repeat
                swallowUps.Add(vk);
                if (KeyNames.IsModifierVk((int)vk))
                {
                    if (!capModPending)
                    {
                        capModPending = true;
                        capModVk = vk; capModScan = scan; capModExt = ext;
                    }
                    return true;
                }
                int mods = TrackedMods();
                capturing = false;
                capModPending = false;
                var key = new CapturedKey { Vk = (int)vk, Scan = (int)(scan & 0xFF), Ext = ext, Mods = mods };
                Post(() => KeyCaptured?.Invoke(key));
                return true;
            }
            else
            {
                bool swallowed = swallowUps.Remove(vk);
                if (capModPending && vk == capModVk)
                {
                    // A modifier pressed and released on its own: bind the modifier itself.
                    capturing = false;
                    capModPending = false;
                    var key = new CapturedKey { Vk = (int)capModVk, Scan = (int)(capModScan & 0xFF), Ext = capModExt, Mods = 0 };
                    Post(() => KeyCaptured?.Invoke(key));
                    return true;
                }
                return swallowed;
            }
        }

        IntPtr MsProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && recording)
            {
                try
                {
                    uint msg = unchecked((uint)wParam.ToInt64());
                    if (msg != Native.WM_MOUSEMOVE)
                    {
                        var m = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                        if ((m.flags & Native.LLMHF_INJECTED) == 0 || m.dwExtraInfo != Send.Tag)
                        {
                            int button = -1;
                            bool down = false;
                            switch (msg)
                            {
                                case Native.WM_LBUTTONDOWN: button = 0; down = true; break;
                                case Native.WM_LBUTTONUP: button = 0; break;
                                case Native.WM_RBUTTONDOWN: button = 1; down = true; break;
                                case Native.WM_RBUTTONUP: button = 1; break;
                                case Native.WM_MBUTTONDOWN: button = 2; down = true; break;
                                case Native.WM_MBUTTONUP: button = 2; break;
                                case Native.WM_XBUTTONDOWN:
                                case Native.WM_XBUTTONUP:
                                    button = ((m.mouseData >> 16) & 0xFFFF) == 1 ? 3 : 4;
                                    down = msg == Native.WM_XBUTTONDOWN;
                                    break;
                                case Native.WM_MOUSEWHEEL:
                                    short delta = unchecked((short)((m.mouseData >> 16) & 0xFFFF));
                                    button = delta > 0 ? 5 : 6;
                                    down = true;
                                    break;
                            }
                            if (button >= 0)
                            {
                                var ev = new RecEvent { IsMouse = true, Button = button, Down = down, X = m.pt.X, Y = m.pt.Y, Time = m.time };
                                Post(() => Recorded?.Invoke(ev));
                            }
                        }
                    }
                }
                catch { }
            }
            return Native.CallNextHookEx(msHook, nCode, wParam, lParam);
        }

        void Post(Action a)
        {
            try { ui.BeginInvoke(a); } catch { }
        }

        public void Dispose()
        {
            try
            {
                if (threadId != 0) Native.PostThreadMessage(threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                thread?.Join(500);
            }
            catch { }
        }
    }
}
