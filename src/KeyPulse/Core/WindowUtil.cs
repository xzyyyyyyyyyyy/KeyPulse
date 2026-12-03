using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace KeyPulse.Core
{
    public sealed class WinInfo
    {
        public IntPtr Hwnd { get; set; }
        public string Title { get; set; }
        public string Process { get; set; }
        public string ClassName { get; set; }
        public uint Pid { get; set; }
        public ImageSource Icon { get; set; }
        public bool HasIcon => Icon != null;
    }

    internal static class WindowUtil
    {
        static readonly HashSet<string> SkipClasses = new HashSet<string>
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        };

        static readonly uint SelfPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        public static string GetTitle(IntPtr h)
        {
            int len = Native.GetWindowTextLength(h);
            if (len <= 0) return "";
            var sb = new StringBuilder(len + 1);
            Native.GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string GetClass(IntPtr h)
        {
            var sb = new StringBuilder(256);
            Native.GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string GetProcessName(uint pid)
        {
            try
            {
                using (var p = System.Diagnostics.Process.GetProcessById((int)pid))
                    return p.ProcessName + ".exe";
            }
            catch { return "未知进程"; }
        }

        public static uint GetPid(IntPtr h)
        {
            Native.GetWindowThreadProcessId(h, out uint pid);
            return pid;
        }

        public static bool IsOwn(IntPtr h) => GetPid(h) == SelfPid;

        /// <summary>Visible top-level application windows, most recently used first.</summary>
        public static List<WinInfo> List(bool icons)
        {
            var list = new List<WinInfo>();
            Native.EnumWindows((h, l) =>
            {
                try
                {
                    if (!Native.IsWindowVisible(h)) return true;
                    if (Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return true;
                    long ex = Native.GetWindowLongAuto(h, Native.GWL_EXSTYLE);
                    if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return true;
                    if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return true;
                    string title = GetTitle(h);
                    if (string.IsNullOrWhiteSpace(title)) return true;
                    uint pid = GetPid(h);
                    if (pid == SelfPid) return true;
                    string cls = GetClass(h);
                    if (SkipClasses.Contains(cls)) return true;
                    list.Add(new WinInfo { Hwnd = h, Title = title, ClassName = cls, Pid = pid });
                }
                catch { }
                return true;
            }, IntPtr.Zero);

            var names = new Dictionary<uint, string>();
            foreach (var w in list)
            {
                if (!names.TryGetValue(w.Pid, out var n)) names[w.Pid] = n = GetProcessName(w.Pid);
                w.Process = n;
                if (icons) w.Icon = GetIcon(w.Hwnd);
            }
            return list;
        }

        public static WinInfo Describe(IntPtr h)
        {
            uint pid = GetPid(h);
            return new WinInfo
            {
                Hwnd = h,
                Title = GetTitle(h),
                ClassName = GetClass(h),
                Pid = pid,
                Process = GetProcessName(pid),
                Icon = GetIcon(h),
            };
        }

        /// <summary>Re-finds a saved target after a restart (window handles change every launch).</summary>
        public static IntPtr Find(string title, string process, string cls)
        {
            if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(process)) return IntPtr.Zero;
            var all = List(false);
            bool SameProc(WinInfo w) => string.Equals(w.Process, process, StringComparison.OrdinalIgnoreCase);
            var m = all.FirstOrDefault(w => SameProc(w) && w.ClassName == cls && w.Title == title)
                 ?? all.FirstOrDefault(w => SameProc(w) && w.Title == title)
                 ?? all.FirstOrDefault(w => SameProc(w) && w.ClassName == cls && !string.IsNullOrEmpty(cls))
                 ?? all.FirstOrDefault(w => w.Title == title && !string.IsNullOrEmpty(title));
            return m?.Hwnd ?? IntPtr.Zero;
        }

        /// <summary>The application window under a screen point (ignores our own windows and the desktop).</summary>
        public static IntPtr TopLevelAt(Native.POINT p)
        {
            IntPtr h = Native.WindowFromPoint(p);
            if (h == IntPtr.Zero) return IntPtr.Zero;
            IntPtr root = Native.GetAncestor(h, Native.GA_ROOT);
            if (root == IntPtr.Zero) root = h;
            if (IsOwn(root)) return IntPtr.Zero;
            if (SkipClasses.Contains(GetClass(root))) return IntPtr.Zero;
            return root;
        }

        public static ImageSource GetIcon(IntPtr h)
        {
            try
            {
                IntPtr icon = IntPtr.Zero;
                foreach (int type in new[] { 2, 0, 1 }) // ICON_SMALL2, ICON_SMALL, ICON_BIG
                {
                    if (Native.SendMessageTimeout(h, Native.WM_GETICON, new IntPtr(type), IntPtr.Zero, 0x0002, 60, out IntPtr r) != IntPtr.Zero && r != IntPtr.Zero)
                    {
                        icon = r;
                        break;
                    }
                }
                if (icon == IntPtr.Zero) icon = Native.GetClassLongAuto(h, -34); // GCLP_HICONSM
                if (icon == IntPtr.Zero) icon = Native.GetClassLongAuto(h, -14); // GCLP_HICON
                if (icon == IntPtr.Zero) return null;
                var src = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            catch { return null; }
        }

        /// <summary>The visible frame of a window in physical pixels (excludes the invisible resize border).</summary>
        public static Native.RECT VisibleRect(IntPtr h)
        {
            if (Native.DwmGetWindowAttribute(h, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT r, Marshal.SizeOf(typeof(Native.RECT))) == 0 && r.Width > 0)
                return r;
            Native.GetWindowRect(h, out r);
            return r;
        }

        /// <summary>true if the process runs elevated (we then cannot send input to it unless we are elevated too).</summary>
        public static bool IsElevated(uint pid)
        {
            IntPtr proc = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (proc == IntPtr.Zero) return false;
            try
            {
                if (!Native.OpenProcessToken(proc, Native.TOKEN_QUERY, out IntPtr token))
                    return Marshal.GetLastWin32Error() == 5; // access denied: almost always an elevated process
                try
                {
                    return Native.GetTokenInformation(token, 20 /* TokenElevation */, out int elevated, 4, out _) && elevated != 0;
                }
                finally { Native.CloseHandle(token); }
            }
            finally { Native.CloseHandle(proc); }
        }
    }

    /// <summary>A click-through frame drawn on top of a window to show which one is selected.</summary>
    internal sealed class HighlightWindow : Window
    {
        readonly Border frame;
        readonly DispatcherTimer hideTimer;
        IntPtr hwnd;

        public HighlightWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            Focusable = false;
            IsHitTestVisible = false;
            Width = 20; Height = 20; Left = -32000; Top = -32000;

            var yellow = Color.FromRgb(0x0A, 0x84, 0xFF); // system blue: visible on any background
            frame = new Border
            {
                BorderBrush = new SolidColorBrush(yellow),
                BorderThickness = new Thickness(4),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromArgb(0x1C, yellow.R, yellow.G, yellow.B)),
            };
            Content = frame;

            hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
            hideTimer.Tick += (s, e) => { hideTimer.Stop(); FadeOut(); };

            SourceInitialized += (s, e) =>
            {
                hwnd = new WindowInteropHelper(this).Handle;
                long ex = Native.GetWindowLongAuto(hwnd, Native.GWL_EXSTYLE);
                Native.SetWindowLongAuto(hwnd, Native.GWL_EXSTYLE,
                    ex | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_LAYERED);
            };
        }

        public IntPtr Handle => hwnd;

        /// <summary>Shows the frame over <paramref name="target"/>; with autoHide it fades away after a moment.</summary>
        public bool ShowOver(IntPtr target, bool autoHide)
        {
            if (target == IntPtr.Zero || !Native.IsWindow(target) || Native.IsIconic(target)) return false;
            var r = WindowUtil.VisibleRect(target);
            if (r.Width <= 0 || r.Height <= 0) return false;

            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
            if (!IsVisible) Show();
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, r.Left, r.Top, r.Width, r.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);

            hideTimer.Stop();
            if (autoHide) hideTimer.Start();
            return true;
        }

        public void FadeOut()
        {
            if (!IsVisible) return;
            var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(260));
            anim.Completed += (s, e) => { if (Opacity < 0.05) Hide(); };
            BeginAnimation(OpacityProperty, anim);
        }

        public void HideNow()
        {
            hideTimer.Stop();
            BeginAnimation(OpacityProperty, null);
            Hide();
        }
    }
}
