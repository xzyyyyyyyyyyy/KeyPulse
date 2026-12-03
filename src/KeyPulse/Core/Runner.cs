using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace KeyPulse.Core
{
    /// <summary>Immutable copy of one action row, taken when a run starts.</summary>
    internal sealed class RowSnap
    {
        public int UiIndex;
        public string Label;
        public bool IsMouse;
        public int Vk, Scan, Mods;
        public bool Ext;
        public int Action;          // 0 单击, 1 双击, 2 按下, 3 抬起
        public int Button;          // 0 左 1 右 2 中 3 侧1 4 侧2 5 滚轮上 6 滚轮下
        public bool FixedPos, Relative;
        public int X, Y;
        public int MinMs, MaxMs;
    }

    internal sealed class RunConfig
    {
        public RowSnap[] Rows;
        public int Mode;            // 0 顺序, 1 随机顺序, 2 并行
        public int Loops;           // 0 = 无限
        public int LoopMin, LoopMax;
        public double Speed = 1.0;  // 1.0 = 100%
        public int HoldMin = 30, HoldMax = 70;
        public bool Human;
        public bool Background;
        public IntPtr Target;
        public string TargetTitle;
        public bool OnlyWhenActive;
        public uint OwnPid;
        public int StartDelayMs;
        public long StopAfterMs;
    }

    internal sealed class LogEvent
    {
        public DateTime Time;
        public string Text;
        public int Kind;            // 0 info, 1 action, 2 warn, 3 error
        public bool IsAction;
    }

    /// <summary>
    /// The pressing engine. Runs on its own threads with ~1 ms timing precision
    /// (timeBeginPeriod + event wait + short spin), and publishes progress through
    /// lock-free counters that the UI polls.
    /// </summary>
    internal sealed class Runner
    {
        public static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;
        static readonly string[] KeyActionNames = { "单击", "双击", "按下", "抬起" };

        readonly RunConfig cfg;
        readonly ManualResetEvent stopEvent = new ManualResetEvent(false);
        readonly object heldLock = new object();
        readonly Dictionary<int, int[]> heldKeys = new Dictionary<int, int[]>();   // vk -> {vk, scan, ext}
        readonly HashSet<int> heldButtons = new HashSet<int>();
        Thread main;
        volatile bool stop;
        long deadline;
        int waitingLogged;

        public readonly ConcurrentQueue<LogEvent> Events = new ConcurrentQueue<LogEvent>();
        public readonly long[] FireCount, LastFire, WaitStart, WaitEnd;
        public long TotalFired;
        public int LoopNo;
        public volatile int State;          // 0 idle, 1 countdown, 2 running, 3 waiting for target
        public long CountdownEnd;
        public long RunStart;
        public volatile string StopReason;
        public event Action Finished;

        public Runner(RunConfig cfg)
        {
            this.cfg = cfg;
            int n = cfg.Rows.Length;
            FireCount = new long[n];
            LastFire = new long[n];
            WaitStart = new long[n];
            WaitEnd = new long[n];
        }

        public bool IsActive => main != null && main.IsAlive;

        public void Start()
        {
            main = new Thread(MainProc) { IsBackground = true, Name = "KeyPulse runner", Priority = ThreadPriority.AboveNormal };
            main.Start();
        }

        public void RequestStop(string reason)
        {
            if (stop) return;
            if (reason != null && StopReason == null) StopReason = reason;
            stop = true;
            stopEvent.Set();
        }

        public bool Join(int ms) => main == null || main.Join(ms);

        // ------------------------------------------------------------------ main flow

        void MainProc()
        {
            Native.timeBeginPeriod(1);
            try
            {
                long now = Stopwatch.GetTimestamp();
                if (cfg.StartDelayMs > 0)
                {
                    State = 1;
                    CountdownEnd = now + (long)(cfg.StartDelayMs * TicksPerMs);
                    if (!WaitUntil(CountdownEnd)) return;
                }

                State = 2;
                RunStart = Stopwatch.GetTimestamp();
                if (cfg.StopAfterMs > 0) deadline = RunStart + (long)(cfg.StopAfterMs * TicksPerMs);

                if (cfg.Mode == 2) RunParallel();
                else RunSequential();
            }
            catch (Exception ex)
            {
                Log("运行出错：" + ex.Message, 3);
                if (StopReason == null) StopReason = "运行出错";
            }
            finally
            {
                ReleaseAll();
                Native.timeEndPeriod(1);
                State = 0;
                try { Finished?.Invoke(); } catch { }
            }
        }

        void RunSequential()
        {
            var rnd = NewRandom();
            var rows = cfg.Rows;
            var order = new int[rows.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;

            for (int loop = 1; cfg.Loops == 0 || loop <= cfg.Loops; loop++)
            {
                Interlocked.Exchange(ref LoopNo, loop);
                if (cfg.Mode == 1) Shuffle(order, rnd);
                bool finalLoop = cfg.Loops != 0 && loop == cfg.Loops;

                for (int j = 0; j < order.Length; j++)
                {
                    int i = order[j];
                    if (!Gate()) return;
                    Exec(rows[i], i, rnd);
                    bool last = finalLoop && j == order.Length - 1;
                    int wait = last ? 0 : NextInterval(rows[i].MinMs, rows[i].MaxMs, rnd, true);
                    LogAction(rows[i], wait);
                    if (!last && !WaitRow(i, wait)) return;
                }

                if (finalLoop) break;
                int lw = NextInterval(cfg.LoopMin, cfg.LoopMax, rnd, true);
                if (lw > 0 && !Wait(lw)) return;
            }
            if (StopReason == null) StopReason = "已完成 " + cfg.Loops + " 轮";
        }

        void RunParallel()
        {
            var threads = new List<Thread>();
            for (int i = 0; i < cfg.Rows.Length; i++)
            {
                int idx = i;
                var t = new Thread(() =>
                {
                    try { RowLoop(idx); }
                    catch (Exception ex) { Log("第 " + (cfg.Rows[idx].UiIndex + 1) + " 行出错：" + ex.Message, 3); RequestStop("运行出错"); }
                })
                { IsBackground = true, Name = "KeyPulse row " + i, Priority = ThreadPriority.AboveNormal };
                threads.Add(t);
                t.Start();
            }
            foreach (var t in threads) t.Join();
            if (StopReason == null) StopReason = "每个动作都已执行 " + cfg.Loops + " 次";
        }

        void RowLoop(int i)
        {
            var rnd = NewRandom();
            var r = cfg.Rows[i];
            for (int n = 1; cfg.Loops == 0 || n <= cfg.Loops; n++)
            {
                if (!Gate()) return;
                Exec(r, i, rnd);
                // Track the highest count reached as the "round" number.
                int cur;
                while ((cur = Volatile.Read(ref LoopNo)) < n && Interlocked.CompareExchange(ref LoopNo, n, cur) != cur) { }
                if (cfg.Loops != 0 && n == cfg.Loops) { LogAction(r, 0); break; }
                int wait = NextInterval(r.MinMs, r.MaxMs, rnd, true);
                LogAction(r, wait);
                if (!WaitRow(i, wait)) return;
            }
        }

        /// <summary>Checks stop / deadline / target, and pauses while the target is not in front (if requested).</summary>
        bool Gate()
        {
            if (stop) return false;
            if (deadline != 0 && Stopwatch.GetTimestamp() >= deadline) { RequestStop("已到定时停止时间"); return false; }
            if (cfg.Target != IntPtr.Zero && !Native.IsWindow(cfg.Target)) { RequestStop("目标窗口已关闭"); return false; }

            if (!cfg.Background)
            {
                // Foreground mode: never type into KeyPulse itself, and optionally only into the target.
                bool paused = false;
                string reason;
                while ((reason = ForegroundBlock()) != null)
                {
                    if (!paused)
                    {
                        paused = true;
                        PauseReason = reason;
                        State = 3;
                        if (Interlocked.CompareExchange(ref waitingLogged, 1, 0) == 0)
                            Log("已暂停：" + reason, 2);
                    }
                    if (!Wait(60)) return false;
                }
                if (paused)
                {
                    State = 2;
                    if (Interlocked.CompareExchange(ref waitingLogged, 0, 1) == 1)
                        Log("继续运行", 0);
                }
            }
            return !stop;
        }

        public volatile string PauseReason;

        /// <summary>null when sending is allowed right now, otherwise why not.</summary>
        string ForegroundBlock()
        {
            IntPtr fg = Native.GetForegroundWindow();
            IntPtr root = fg == IntPtr.Zero ? IntPtr.Zero : Native.GetAncestor(fg, Native.GA_ROOT);
            if (fg != IntPtr.Zero && cfg.OwnPid != 0)
            {
                Native.GetWindowThreadProcessId(fg, out uint pid);
                if (pid == cfg.OwnPid) return "KeyPulse 自己在最前面，切到要操作的窗口后自动开始";
            }
            if (cfg.OnlyWhenActive && cfg.Target != IntPtr.Zero && fg != cfg.Target && root != cfg.Target)
                return "目标窗口不在最前面，切回去后自动继续";
            return null;
        }

        // ------------------------------------------------------------------ timing

        static Random NewRandom() => new Random(Guid.NewGuid().GetHashCode());

        static void Shuffle(int[] a, Random rnd)
        {
            for (int i = a.Length - 1; i > 0; i--)
            {
                int j = rnd.Next(i + 1);
                int t = a[i]; a[i] = a[j]; a[j] = t;
            }
        }

        /// <summary>Random integer in [min, max]; "human" mode clusters around the middle.</summary>
        int NextInterval(int min, int max, Random rnd, bool applySpeed)
        {
            int lo = Math.Min(min, max), hi = Math.Max(min, max);
            double u = cfg.Human ? (rnd.NextDouble() + rnd.NextDouble() + rnd.NextDouble()) / 3.0 : rnd.NextDouble();
            int v = lo + (int)Math.Floor(u * (hi - lo + 1));
            if (v > hi) v = hi;
            if (applySpeed && cfg.Speed > 0 && Math.Abs(cfg.Speed - 1.0) > 1e-9) v = (int)Math.Round(v / cfg.Speed);
            return Math.Max(0, v);
        }

        int Hold(Random rnd) => NextInterval(cfg.HoldMin, cfg.HoldMax, rnd, false);

        bool WaitRow(int i, int ms)
        {
            long s = Stopwatch.GetTimestamp();
            long e = s + (long)(ms * TicksPerMs);
            Volatile.Write(ref WaitEnd[i], e);
            Volatile.Write(ref WaitStart[i], s);
            bool ok = WaitUntil(e);
            Volatile.Write(ref WaitStart[i], 0);
            Volatile.Write(ref WaitEnd[i], 0);
            return ok;
        }

        bool Wait(double ms) => ms <= 0 ? !stop : WaitUntil(Stopwatch.GetTimestamp() + (long)(ms * TicksPerMs));

        /// <summary>Precise wait; returns false if a stop was requested (or the deadline passed).</summary>
        bool WaitUntil(long target)
        {
            while (true)
            {
                if (stop) return false;
                long now = Stopwatch.GetTimestamp();
                long d = deadline;
                if (d != 0 && now >= d) { RequestStop("已到定时停止时间"); return false; }
                long wake = d != 0 && d < target ? d : target;
                long remain = wake - now;
                if (remain <= 0)
                {
                    if (wake == target) return true;
                    continue;
                }
                double remMs = remain / TicksPerMs;
                if (remMs > 2.5) stopEvent.WaitOne((int)(remMs - 1.5));
                else Thread.Yield();
            }
        }

        /// <summary>Short pause inside an action (hold time etc.). Ends early on stop; the release is still sent.</summary>
        void Pause(int ms)
        {
            if (ms <= 0) return;
            long target = Stopwatch.GetTimestamp() + (long)(ms * TicksPerMs);
            while (true)
            {
                if (stop) return;
                long remain = target - Stopwatch.GetTimestamp();
                if (remain <= 0) return;
                double remMs = remain / TicksPerMs;
                if (remMs > 2.5) stopEvent.WaitOne((int)(remMs - 1.5));
                else Thread.Yield();
            }
        }

        // ------------------------------------------------------------------ actions

        void Exec(RowSnap r, int i, Random rnd)
        {
            if (r.IsMouse) ExecMouse(r, rnd);
            else ExecKey(r, rnd);
            Interlocked.Increment(ref FireCount[i]);
            Volatile.Write(ref LastFire[i], Stopwatch.GetTimestamp());
            Interlocked.Increment(ref TotalFired);
        }

        void ExecKey(RowSnap r, Random rnd)
        {
            bool alt = (r.Mods & KeyNames.ModAlt) != 0;
            switch (r.Action)
            {
                case 1:
                    Tap(r, rnd);
                    Pause(rnd.Next(45, 95));
                    Tap(r, rnd);
                    break;
                case 2:
                    ModsDown(r.Mods, rnd);
                    KeyEvent(r.Vk, r.Scan, r.Ext, false, alt, r.Mods);
                    break;
                case 3:
                    KeyEvent(r.Vk, r.Scan, r.Ext, true, alt, r.Mods);
                    ModsUp(r.Mods, rnd);
                    break;
                default:
                    Tap(r, rnd);
                    break;
            }
        }

        void Tap(RowSnap r, Random rnd)
        {
            bool alt = (r.Mods & KeyNames.ModAlt) != 0;
            ModsDown(r.Mods, rnd);
            KeyEvent(r.Vk, r.Scan, r.Ext, false, alt, r.Mods);
            Pause(Hold(rnd));
            KeyEvent(r.Vk, r.Scan, r.Ext, true, alt, r.Mods);
            ModsUp(r.Mods, rnd);
        }

        static readonly int[][] ModKeys =
        {
            new[] { KeyNames.ModCtrl, 0xA2, 0x1D, 0 },
            new[] { KeyNames.ModAlt, 0xA4, 0x38, 0 },
            new[] { KeyNames.ModShift, 0xA0, 0x2A, 0 },
            new[] { KeyNames.ModWin, 0x5B, 0x5B, 1 },
        };

        void ModsDown(int mods, Random rnd)
        {
            if (mods == 0) return;
            bool altDown = false;
            foreach (var m in ModKeys)
            {
                if ((mods & m[0]) == 0) continue;
                bool isAlt = m[0] == KeyNames.ModAlt;
                if (isAlt) altDown = true;
                KeyEvent(m[1], m[2], m[3] == 1, false, altDown);
            }
            Pause(rnd.Next(8, 20));
        }

        void ModsUp(int mods, Random rnd)
        {
            if (mods == 0) return;
            Pause(rnd.Next(6, 16));
            bool altDown = (mods & KeyNames.ModAlt) != 0;
            for (int i = ModKeys.Length - 1; i >= 0; i--)
            {
                var m = ModKeys[i];
                if ((mods & m[0]) == 0) continue;
                KeyEvent(m[1], m[2], m[3] == 1, true, altDown);
                if (m[0] == KeyNames.ModAlt) altDown = false;
            }
        }

        void KeyEvent(int vk, int scan, bool ext, bool up, bool altHeld, int mods = 0)
        {
            if (cfg.Background)
            {
                IntPtr h = Send.KeyTarget(cfg.Target, out bool isEdit);
                if (isEdit)
                {
                    // Text boxes: type the character directly (works without focus, no doubled input).
                    if (!KeyNames.IsModifierVk(vk))
                    {
                        char? ch = Send.CharFor(vk, scan, mods);
                        if (ch.HasValue) { if (!up) Send.PostChar(h, ch.Value, scan); }
                        else Send.PostKey(h, vk, scan, ext, up, altHeld);
                    }
                }
                else Send.PostKey(h, vk, scan, ext, up, altHeld);
            }
            else
            {
                Send.Key(vk, scan, ext, up);
            }
            lock (heldLock)
            {
                if (up) heldKeys.Remove(vk);
                else heldKeys[vk] = new[] { vk, scan, ext ? 1 : 0 };
            }
        }

        void ExecMouse(RowSnap r, Random rnd)
        {
            int b = r.Button;
            if (b == 5 || b == 6)
            {
                int delta = b == 5 ? 120 : -120;
                int times = r.Action == 1 ? 2 : 1;
                for (int k = 0; k < times; k++)
                {
                    if (k > 0) Pause(rnd.Next(30, 70));
                    if (cfg.Background) Send.PostWheel(cfg.Target, delta, ScreenPoint(r));
                    else
                    {
                        if (r.FixedPos) { var p = ScreenPoint(r); Native.SetCursorPos(p.X, p.Y); }
                        Send.Wheel(delta);
                    }
                }
                return;
            }

            if (cfg.Background)
            {
                var c = ClientPoint(r);
                switch (r.Action)
                {
                    case 1:
                        Send.PostMouse(cfg.Target, b, 0, c); Pause(Hold(rnd));
                        Send.PostMouse(cfg.Target, b, 1, c); Pause(rnd.Next(45, 90));
                        Send.PostMouse(cfg.Target, b, 2, c); Pause(Hold(rnd));
                        Send.PostMouse(cfg.Target, b, 1, c);
                        break;
                    case 2: Send.PostMouse(cfg.Target, b, 0, c); break;
                    case 3: Send.PostMouse(cfg.Target, b, 1, c); break;
                    default:
                        Send.PostMouse(cfg.Target, b, 0, c); Pause(Hold(rnd));
                        Send.PostMouse(cfg.Target, b, 1, c);
                        break;
                }
                return;
            }

            if (r.FixedPos)
            {
                var p = ScreenPoint(r);
                Native.SetCursorPos(p.X, p.Y);
                Pause(rnd.Next(8, 18));
            }
            switch (r.Action)
            {
                case 1: MouseTap(b, rnd); Pause(rnd.Next(45, 90)); MouseTap(b, rnd); break;
                case 2: MouseEvent(b, false); break;
                case 3: MouseEvent(b, true); break;
                default: MouseTap(b, rnd); break;
            }
        }

        void MouseTap(int b, Random rnd)
        {
            MouseEvent(b, false);
            Pause(Hold(rnd));
            MouseEvent(b, true);
        }

        void MouseEvent(int b, bool up)
        {
            Send.MouseButton(b, up);
            lock (heldLock)
            {
                if (up) heldButtons.Remove(b);
                else heldButtons.Add(b);
            }
        }

        Native.POINT ScreenPoint(RowSnap r)
        {
            if (!r.FixedPos)
            {
                Native.GetCursorPos(out var cur);
                return cur;
            }
            var p = new Native.POINT(r.X, r.Y);
            if (r.Relative && cfg.Target != IntPtr.Zero) Native.ClientToScreen(cfg.Target, ref p);
            return p;
        }

        Native.POINT ClientPoint(RowSnap r)
        {
            if (r.FixedPos)
            {
                var p = new Native.POINT(r.X, r.Y);
                if (!r.Relative) Native.ScreenToClient(cfg.Target, ref p);
                return p;
            }
            // "当前位置" in background mode: the cursor if it is over the window, else the window centre.
            Native.GetCursorPos(out var cur);
            var c = cur;
            Native.ScreenToClient(cfg.Target, ref c);
            Native.GetClientRect(cfg.Target, out var rc);
            if (c.X >= 0 && c.Y >= 0 && c.X < rc.Right && c.Y < rc.Bottom) return c;
            return new Native.POINT(rc.Right / 2, rc.Bottom / 2);
        }

        /// <summary>Never leave a key or button stuck down.</summary>
        void ReleaseAll()
        {
            List<int[]> keys;
            List<int> buttons;
            lock (heldLock)
            {
                keys = new List<int[]>(heldKeys.Values);
                buttons = new List<int>(heldButtons);
                heldKeys.Clear();
                heldButtons.Clear();
            }
            foreach (var k in keys)
            {
                try
                {
                    if (cfg.Background) Send.PostKey(Send.KeyTarget(cfg.Target), k[0], k[1], k[2] == 1, true, false);
                    else Send.Key(k[0], k[1], k[2] == 1, true);
                }
                catch { }
            }
            foreach (var b in buttons)
            {
                try
                {
                    if (cfg.Background) Send.PostMouse(cfg.Target, b, 1, new Native.POINT(0, 0));
                    else Send.MouseButton(b, true);
                }
                catch { }
            }
        }

        // ------------------------------------------------------------------ logging

        void Log(string text, int kind) =>
            Events.Enqueue(new LogEvent { Time = DateTime.Now, Text = text, Kind = kind });

        void LogAction(RowSnap r, int waitMs)
        {
            string what = r.IsMouse ? Labels.MouseAction(r.Action, r.Button) + " " + r.Label : KeyActionNames[Math.Max(0, Math.Min(3, r.Action))] + " " + r.Label;
            string text = "#" + (r.UiIndex + 1) + " " + what + (waitMs > 0 ? "，等待 " + waitMs + " ms" : "");
            Events.Enqueue(new LogEvent { Time = DateTime.Now, Text = text, Kind = 1, IsAction = true });
        }

        // ------------------------------------------------------------------ one-shot test

        /// <summary>Runs a single row once on a background thread (for the ▶ button).</summary>
        public static void TestOnce(RunConfig cfg, RowSnap row, int delayMs, bool activateTarget, Action<string> done)
        {
            var t = new Thread(() =>
            {
                Native.timeBeginPeriod(1);
                var runner = new Runner(cfg);
                string error = null;
                try
                {
                    if (delayMs > 0) Thread.Sleep(delayMs);
                    if (activateTarget && cfg.Target != IntPtr.Zero)
                    {
                        if (Native.IsIconic(cfg.Target)) Native.ShowWindow(cfg.Target, 9); // SW_RESTORE
                        Native.SetForegroundWindow(cfg.Target);
                        Thread.Sleep(220);
                    }
                    runner.Exec(row, 0, NewRandom());
                }
                catch (Exception ex) { error = ex.Message; }
                finally
                {
                    runner.ReleaseAll();
                    Native.timeEndPeriod(1);
                }
                done?.Invoke(error);
            })
            { IsBackground = true, Name = "KeyPulse test" };
            t.Start();
        }
    }

    internal static class Labels
    {
        public static readonly string[] MouseButtons = { "左键", "右键", "中键", "侧键 1", "侧键 2", "滚轮 ↑", "滚轮 ↓" };
        static readonly string[] MouseActs = { "单击", "双击", "按下", "抬起" };

        public static string MouseAction(int action, int button) =>
            button >= 5 ? (action == 1 ? "滚动两格" : "滚动") : MouseActs[Math.Max(0, Math.Min(3, action))];
    }
}
