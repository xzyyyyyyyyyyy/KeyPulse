using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using KeyPulse.Core;
using Microsoft.Win32;

namespace KeyPulse
{
    public sealed class MainViewModel : ObservableObject
    {
        readonly Dispatcher ui;
        internal InputHook Hook;
        Runner runner;
        RunConfig runCfg;
        readonly DispatcherTimer tick, saveTimer, commitTimer, targetTimer;
        readonly HashSet<ActionRow> tracked = new HashSet<ActionRow>();
        readonly SettingsDto settings;
        bool loading;
        static readonly uint OwnPid = (uint)Process.GetCurrentProcess().Id;

        public ObservableCollection<ActionRow> Rows { get; } = new ObservableCollection<ActionRow>();
        public ObservableCollection<LogItem> Log { get; } = new ObservableCollection<LogItem>();
        public ObservableCollection<string> Profiles { get; } = new ObservableCollection<string>();
        public ObservableCollection<WinInfo> WindowItems { get; } = new ObservableCollection<WinInfo>();
        List<WinInfo> allWindows = new List<WinInfo>();

        public event Action LogAdded;
        public event Action<ActionRow> RowAdded;
        public event Action<IntPtr> HighlightRequested;
        internal IntPtr OwnerHwnd;

        // ================================================================ commands

        public ICommand AddKeyCommand { get; }
        public ICommand AddMouseCommand { get; }
        public ICommand BatchCommand { get; }
        public ICommand ConfirmBatchCommand { get; }
        public ICommand CancelBatchCommand { get; }
        public ICommand UndoCommand { get; }
        public ICommand RedoCommand { get; }
        public ICommand ClearCommand { get; }
        public ICommand RecordCommand { get; }
        public ICommand RunCommand { get; }
        public ICommand ToggleLogCommand { get; }
        public ICommand ClearLogCommand { get; }
        public ICommand OpenWindowsCommand { get; }
        public ICommand RefreshWindowsCommand { get; }
        public ICommand ClearTargetCommand { get; }
        public ICommand HighlightCommand { get; }
        public ICommand StartHotkeyCommand { get; }
        public ICommand RecordHotkeyCommand { get; }
        public ICommand TopmostCommand { get; }
        public ICommand AdminCommand { get; }
        public ICommand ConfirmPromptCommand { get; }
        public ICommand CancelPromptCommand { get; }
        public ICommand NewProfileCommand { get; }
        public ICommand DuplicateProfileCommand { get; }
        public ICommand RenameProfileCommand { get; }
        public ICommand DeleteProfileCommand { get; }
        public ICommand ExportProfileCommand { get; }
        public ICommand ImportProfileCommand { get; }

        public MainViewModel(Dispatcher dispatcher)
        {
            ui = dispatcher;
            Rows.CollectionChanged += OnRowsChanged;

            AddKeyCommand = new RelayCommand(() => AddRow(0), () => IsIdle);
            AddMouseCommand = new RelayCommand(() => AddRow(1), () => IsIdle);
            BatchCommand = new RelayCommand(OpenBatch, () => IsIdle);
            ConfirmBatchCommand = new RelayCommand(ConfirmBatch);
            CancelBatchCommand = new RelayCommand(() => BatchOpen = false);
            UndoCommand = new RelayCommand(Undo, () => IsIdle && undo.Count > 0);
            RedoCommand = new RelayCommand(Redo, () => IsIdle && redo.Count > 0);
            ClearCommand = new RelayCommand(ClearRows, () => IsIdle && Rows.Count > 0);
            RecordCommand = new RelayCommand(ToggleRecord, () => !IsRunning);
            RunCommand = new RelayCommand(() => ToggleRun(false), () => !IsRecording);
            ToggleLogCommand = new RelayCommand(() => LogOpen = !LogOpen);
            ClearLogCommand = new RelayCommand(() => { Log.Clear(); LastLog = ""; });
            OpenWindowsCommand = new RelayCommand(() => { RefreshWindows(); WindowFilter = ""; WindowListOpen = true; }, () => IsIdle);
            RefreshWindowsCommand = new RelayCommand(RefreshWindows);
            ClearTargetCommand = new RelayCommand(ClearTarget, () => IsIdle && HasTarget);
            HighlightCommand = new RelayCommand(HighlightTarget, () => targetState == 1);
            StartHotkeyCommand = new RelayCommand(() => BeginHotkeyCapture(0), () => IsIdle);
            RecordHotkeyCommand = new RelayCommand(() => BeginHotkeyCapture(1), () => IsIdle);
            TopmostCommand = new RelayCommand(() => Topmost = !Topmost);
            AdminCommand = new RelayCommand(RestartAsAdmin, () => !IsAdmin);
            ConfirmPromptCommand = new RelayCommand(ConfirmPrompt);
            CancelPromptCommand = new RelayCommand(() => PromptOpen = false);
            NewProfileCommand = new RelayCommand(NewProfile, () => IsIdle);
            DuplicateProfileCommand = new RelayCommand(DuplicateProfile, () => IsIdle);
            RenameProfileCommand = new RelayCommand(RenameProfile, () => IsIdle);
            DeleteProfileCommand = new RelayCommand(DeleteProfile, () => IsIdle);
            ExportProfileCommand = new RelayCommand(ExportProfile);
            ImportProfileCommand = new RelayCommand(ImportProfile, () => IsIdle);

            tick = new DispatcherTimer(DispatcherPriority.Render, ui) { Interval = TimeSpan.FromMilliseconds(33) };
            tick.Tick += (s, e) => OnTick();
            saveTimer = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(800) };
            saveTimer.Tick += (s, e) => { saveTimer.Stop(); SaveNow(); };
            commitTimer = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(450) };
            commitTimer.Tick += (s, e) => { commitTimer.Stop(); CommitUndo(); };
            targetTimer = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(1500) };
            targetTimer.Tick += (s, e) => CheckTarget(false);

            try { IsAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { }

            settings = Storage.Read<SettingsDto>(Storage.SettingsPath) ?? new SettingsDto();
            loading = true;
            startVk = settings.StartVk > 0 ? settings.StartVk : 0x78;
            startMods = settings.StartMods;
            recordVk = settings.RecordVk > 0 ? settings.RecordVk : 0x77;
            recordMods = settings.RecordMods;
            if (startVk == recordVk && startMods == recordMods) { startVk = 0x78; startMods = 0; recordVk = 0x77; recordMods = 0; }
            SoundOn = settings.Sound;
            Topmost = settings.Topmost;
            LogOpen = settings.LogOpen;
            loading = false;
        }

        internal SettingsDto SavedSettings => settings;

        public void Initialize()
        {
            Sounds.Init();
            LoadProfiles();

            Hook = new InputHook(ui);
            Hook.HotkeyPressed += OnHotkey;
            Hook.KeyCaptured += OnKeyCaptured;
            Hook.Recorded += OnRecorded;
            Hook.SetHotkeys(startVk, startMods, recordVk, recordMods);
            Hook.Start();

            targetTimer.Start();
            if (Hook.Installed)
                AddLog("准备好了。" + StartHotkeyLabel + " 开始/停止，" + RecordHotkeyLabel + " 录制，在任何窗口里都能按。", 0);
            else
                AddLog("全局快捷键没能装上，只能用界面上的按钮开始/停止。", 3);
            if (IsAdmin) AddLog("当前以管理员身份运行。", 0);
            ResetStatus();
        }

        // ================================================================ state flags

        bool isRunning;
        public bool IsRunning
        {
            get => isRunning;
            private set
            {
                if (Set(ref isRunning, value))
                {
                    Raise(nameof(IsIdle), nameof(StartCapText));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        bool isRecording;
        public bool IsRecording
        {
            get => isRecording;
            private set
            {
                if (Set(ref isRecording, value))
                {
                    Raise(nameof(IsIdle), nameof(RecordButtonText));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool IsIdle => !isRunning && !isRecording;
        public bool IsAdmin { get; }
        public bool IsNotAdmin => !IsAdmin;

        public const string HomePage = "https://github.com/xzyyyyyyyyyyy/KeyPulse";
        public string VersionText
        {
            get
            {
                var v = typeof(MainViewModel).Assembly.GetName().Version;
                return "KeyPulse " + v.Major + "." + v.Minor + "." + v.Build;
            }
        }

        public string StartCapText => isRunning ? "停止" : "开始";
        public string RecordButtonText => isRecording ? "结束录制" : "录制";

        string statusText = "已停止", statusDetail = "", elapsedText = "00:00:00", countText = "0", loopText = "0", lastLog = "";
        Brush statusBrush = Palette.Faint;
        public string StatusText { get => statusText; set => Set(ref statusText, value); }
        public string StatusDetail { get => statusDetail; set => Set(ref statusDetail, value); }
        public Brush StatusBrush { get => statusBrush; set => Set(ref statusBrush, value); }
        public string ElapsedText { get => elapsedText; set => Set(ref elapsedText, value); }
        public string CountText { get => countText; set => Set(ref countText, value); }
        public string LoopText { get => loopText; set => Set(ref loopText, value); }
        public string LastLog { get => lastLog; set => Set(ref lastLog, value); }

        void ResetStatus()
        {
            StatusText = "已停止";
            StatusBrush = Palette.Faint;
            StatusDetail = "按 " + StartHotkeyLabel + " 开始，在任何窗口都能按";
        }

        // ================================================================ profile-level settings

        void Changed() { if (!loading) MarkDirty(); }

        int sendModeIndex;
        public int SendModeIndex
        {
            get => sendModeIndex;
            set
            {
                if (Set(ref sendModeIndex, value == 1 ? 1 : 0))
                {
                    Raise(nameof(IsBackground), nameof(IsForeground), nameof(SendModeHint), nameof(TargetSubtitle));
                    Changed();
                }
            }
        }
        public bool IsBackground => sendModeIndex == 0;
        public bool IsForeground => sendModeIndex == 1;
        public string SendModeHint => IsBackground
            ? "选好窗口后，它不在最前面也照样按。个别游戏不认后台按键，再换前台模拟。"
            : "模拟真实键盘鼠标，只发给最前面的窗口，兼容性最好。";

        bool onlyWhenActive = true;
        public bool OnlyWhenActive { get => onlyWhenActive; set { if (Set(ref onlyWhenActive, value)) Changed(); } }

        int runModeIndex = 2;
        public int RunModeIndex
        {
            get => runModeIndex;
            set
            {
                if (Set(ref runModeIndex, Math.Max(0, Math.Min(2, value))))
                {
                    Raise(nameof(RunModeHint), nameof(IsNotParallel));
                    Changed();
                }
            }
        }
        public bool IsNotParallel => runModeIndex != 2;
        public string RunModeHint
        {
            get
            {
                switch (runModeIndex)
                {
                    case 1: return "每一轮先把顺序打乱，再一行行执行。";
                    case 2: return "每一行各自循环，按自己的间隔重复，互不等待。适合几个技能各有冷却。";
                    default: return "从上到下一行行执行，每行执行完等它自己的随机间隔，再到下一行。";
                }
            }
        }

        bool infinite = true;
        public bool Infinite { get => infinite; set { if (Set(ref infinite, value)) { Raise(nameof(IsFinite)); Changed(); } } }
        public bool IsFinite => !infinite;

        int loopCount = 10;
        public int LoopCount { get => loopCount; set { if (Set(ref loopCount, Math.Max(1, Math.Min(ActionRow.MaxMsValue, value)))) Changed(); } }

        int loopMin, loopMax;
        public int LoopMin { get => loopMin; set { if (Set(ref loopMin, ClampMs(value))) Changed(); } }
        public int LoopMax { get => loopMax; set { if (Set(ref loopMax, ClampMs(value))) Changed(); } }

        double speed = 100;
        public double Speed
        {
            get => speed;
            set
            {
                double v = Math.Max(25, Math.Min(400, Math.Round(value / 5) * 5));
                if (Set(ref speed, v)) { Raise(nameof(SpeedText)); Changed(); }
            }
        }
        public string SpeedText => speed.ToString("0") + "%";

        int holdMin = 30, holdMax = 70;
        public int HoldMin { get => holdMin; set { if (Set(ref holdMin, Math.Max(0, Math.Min(60000, value)))) Changed(); } }
        public int HoldMax { get => holdMax; set { if (Set(ref holdMax, Math.Max(0, Math.Min(60000, value)))) Changed(); } }

        bool human = true;
        public bool Human { get => human; set { if (Set(ref human, value)) Changed(); } }

        int startDelay;
        public int StartDelay { get => startDelay; set { if (Set(ref startDelay, Math.Max(0, Math.Min(3600, value)))) Changed(); } }

        int stopAfter;
        public int StopAfter { get => stopAfter; set { if (Set(ref stopAfter, Math.Max(0, Math.Min(100000, value)))) Changed(); } }

        static int ClampMs(int v) => Math.Max(0, Math.Min(ActionRow.MaxMsValue, v));

        // ================================================================ app settings

        bool soundOn = true;
        public bool SoundOn { get => soundOn; set { if (Set(ref soundOn, value)) Changed(); } }

        bool topmost;
        public bool Topmost { get => topmost; set { if (Set(ref topmost, value)) { Raise(nameof(PinGlyph), nameof(PinTip), nameof(EffectiveTopmost)); Changed(); } } }
        public string PinGlyph => topmost ? "" : "";
        public string PinTip => topmost ? "取消置顶" : "窗口置顶";

        bool miniMode;
        public bool MiniMode { get => miniMode; set { if (Set(ref miniMode, value)) Raise(nameof(NotMiniMode), nameof(EffectiveTopmost)); } }
        public bool EffectiveTopmost => topmost || miniMode;
        public bool NotMiniMode => !miniMode;

        int selectedTab;
        public int SelectedTab
        {
            get => selectedTab;
            set { if (Set(ref selectedTab, Math.Max(0, Math.Min(2, value)))) { Raise(nameof(TabActions), nameof(TabSettings), nameof(TabLog)); if (selectedTab == 2) LogAdded?.Invoke(); } }
        }
        public bool TabActions => selectedTab == 0;
        public bool TabSettings => selectedTab == 1;
        public bool TabLog => selectedTab == 2;

        bool logOpen = true;
        public bool LogOpen { get => logOpen; set { if (Set(ref logOpen, value)) { Raise(nameof(LogToggleGlyph)); Changed(); } } }
        public string LogToggleGlyph => logOpen ? "" : "";

        int startVk = 0x78, startMods, recordVk = 0x77, recordMods;
        int capturingHotkey = -1;

        public string StartHotkeyLabel => capturingHotkey == 0 ? "按键…" : KeyNames.ModsText(startMods) + KeyNames.Label(startVk, 0, false);
        public string RecordHotkeyLabel => capturingHotkey == 1 ? "按键…" : KeyNames.ModsText(recordMods) + KeyNames.Label(recordVk, 0, false);
        public bool CapturingStartHotkey => capturingHotkey == 0;
        public bool CapturingRecordHotkey => capturingHotkey == 1;

        void RaiseHotkeys() => Raise(nameof(StartHotkeyLabel), nameof(RecordHotkeyLabel), nameof(CapturingStartHotkey), nameof(CapturingRecordHotkey));

        // ================================================================ rows

        public bool HasRows => Rows.Count > 0;
        public string RowsSummary
        {
            get
            {
                if (Rows.Count == 0) return "";
                int on = Rows.Count(r => r.Enabled);
                return on == Rows.Count ? Rows.Count + " 行" : Rows.Count + " 行，" + on + " 行启用";
            }
        }

        void OnRowsChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            foreach (var r in Rows)
                if (tracked.Add(r)) r.PropertyChanged += OnRowPropertyChanged;
            if (tracked.Count != Rows.Count)
            {
                var current = new HashSet<ActionRow>(Rows);
                foreach (var r in tracked.Where(t => !current.Contains(t)).ToList())
                {
                    r.PropertyChanged -= OnRowPropertyChanged;
                    tracked.Remove(r);
                }
            }
            for (int i = 0; i < Rows.Count; i++) Rows[i].Index = i + 1;
            Raise(nameof(HasRows), nameof(RowsSummary));
            ScheduleCommit();
        }

        void OnRowPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (!ActionRow.ConfigProps.Contains(e.PropertyName)) return;
            if (e.PropertyName == nameof(ActionRow.Enabled)) Raise(nameof(RowsSummary));
            ScheduleCommit();
        }

        void AddRow(int kind)
        {
            CancelCapture();
            var last = Rows.LastOrDefault();
            var r = new ActionRow(this)
            {
                Kind = kind,
                MinMs = last?.MinMs ?? 1000,
                MaxMs = last?.MaxMs ?? 1000,
            };
            Rows.Add(r);
            RowAdded?.Invoke(r);
            if (kind == 0) BeginCapture(r);
        }

        public void DeleteRow(ActionRow r)
        {
            if (!IsIdle) return;
            if (r == capturingRow) CancelCapture();
            Rows.Remove(r);
        }

        void ClearRows()
        {
            CancelCapture();
            Rows.Clear();
            AddLog("已清空动作列表，按 Ctrl+Z 可以撤销。", 0);
        }

        // drag-reorder support
        bool dragging;
        public void BeginDrag() { CancelCapture(); dragging = true; }
        public void MoveRow(int from, int to)
        {
            if (from == to || from < 0 || to < 0 || from >= Rows.Count || to >= Rows.Count) return;
            Rows.Move(from, to);
        }
        public void EndDrag() { dragging = false; ScheduleCommit(); }

        // ================================================================ undo / redo

        readonly List<string> undo = new List<string>(), redo = new List<string>();
        string lastRowsState = "[]";
        bool suppressTracking;

        string SerializeRows() => Storage.ToJson(Rows.Select(r => r.ToDto()).ToList());

        void ScheduleCommit()
        {
            if (suppressTracking || loading) return;
            MarkDirty();
            if (dragging) return;
            commitTimer.Stop();
            commitTimer.Start();
        }

        void CommitUndo()
        {
            string s = SerializeRows();
            if (s == lastRowsState) return;
            undo.Add(lastRowsState);
            if (undo.Count > 100) undo.RemoveAt(0);
            redo.Clear();
            lastRowsState = s;
            CommandManager.InvalidateRequerySuggested();
        }

        void FlushCommit()
        {
            if (commitTimer.IsEnabled)
            {
                commitTimer.Stop();
                CommitUndo();
            }
        }

        void RestoreRows(string json)
        {
            var list = Storage.FromJson<List<RowDto>>(json) ?? new List<RowDto>();
            suppressTracking = true;
            try
            {
                CancelCapture();
                Rows.Clear();
                foreach (var d in list) Rows.Add(ActionRow.FromDto(this, d));
            }
            finally { suppressTracking = false; }
            lastRowsState = json;
            MarkDirty();
            CommandManager.InvalidateRequerySuggested();
        }

        void Undo()
        {
            FlushCommit();
            if (undo.Count == 0) return;
            redo.Add(lastRowsState);
            string s = undo[undo.Count - 1];
            undo.RemoveAt(undo.Count - 1);
            RestoreRows(s);
        }

        void Redo()
        {
            FlushCommit();
            if (redo.Count == 0) return;
            undo.Add(lastRowsState);
            string s = redo[redo.Count - 1];
            redo.RemoveAt(redo.Count - 1);
            RestoreRows(s);
        }

        // ================================================================ key capture

        ActionRow capturingRow;

        public void BeginCapture(ActionRow row)
        {
            if (!IsIdle || row == null || !row.IsKey) return;
            CancelCapture();
            capturingRow = row;
            row.IsCapturing = true;
            Hook?.BeginCapture();
            LastLog = "按下要绑定的按键，可以带 Ctrl / Shift / Alt";
        }

        void BeginHotkeyCapture(int which)
        {
            CancelCapture();
            capturingHotkey = which;
            RaiseHotkeys();
            Hook?.BeginCapture();
            LastLog = "按下新的快捷键，按 Esc 取消";
        }

        public bool IsCapturingAny => capturingRow != null || capturingHotkey >= 0;

        public void CancelCapture()
        {
            bool was = IsCapturingAny;
            if (capturingRow != null)
            {
                capturingRow.IsCapturing = false;
                capturingRow = null;
            }
            if (capturingHotkey >= 0)
            {
                capturingHotkey = -1;
                RaiseHotkeys();
            }
            if (was) Hook?.CancelCapture();
        }

        void OnKeyCaptured(CapturedKey k)
        {
            if (capturingRow != null)
            {
                var r = capturingRow;
                capturingRow = null;
                r.IsCapturing = false;
                r.SetKey(k.Vk, k.Scan, k.Ext);
                r.ModsIndex = KeyNames.ModsToIndex(k.Mods);
                LastLog = "第 " + r.Index + " 行已设为 " + r.Describe();
                return;
            }

            if (capturingHotkey < 0) return;
            int which = capturingHotkey;
            capturingHotkey = -1;
            if (k.Vk == 0x1B) { RaiseHotkeys(); LastLog = "已取消修改快捷键"; return; }
            if (KeyNames.IsModifierVk(k.Vk))
            {
                RaiseHotkeys();
                AddLog("快捷键需要一个普通键，比如 F9 或 Ctrl+F9。", 2);
                return;
            }
            if (which == 0)
            {
                if (k.Vk == recordVk && k.Mods == recordMods) { RaiseHotkeys(); AddLog("这个键已经是录制快捷键了，换一个。", 2); return; }
                startVk = k.Vk; startMods = k.Mods;
            }
            else
            {
                if (k.Vk == startVk && k.Mods == startMods) { RaiseHotkeys(); AddLog("这个键已经是开始/停止快捷键了，换一个。", 2); return; }
                recordVk = k.Vk; recordMods = k.Mods;
            }
            Hook?.SetHotkeys(startVk, startMods, recordVk, recordMods);
            RaiseHotkeys();
            MarkDirty();
            AddLog((which == 0 ? "开始/停止" : "录制") + "快捷键已改为 " + (which == 0 ? StartHotkeyLabel : RecordHotkeyLabel), 4);
            if (IsIdle) ResetStatus();
        }

        void OnHotkey(int id)
        {
            if (id == 0)
            {
                if (IsRecording) StopRecording();
                else ToggleRun(true);
            }
            else if (id == 1)
            {
                ToggleRecord();
            }
        }

        // ================================================================ run

        RunConfig BuildConfig(RowSnap[] snaps) => new RunConfig
        {
            Rows = snaps,
            Mode = runModeIndex,
            Loops = infinite ? 0 : loopCount,
            LoopMin = loopMin,
            LoopMax = loopMax,
            Speed = speed / 100.0,
            HoldMin = holdMin,
            HoldMax = holdMax,
            Human = human,
            Background = IsBackground,
            Target = targetState == 1 ? targetHwnd : IntPtr.Zero,
            TargetTitle = targetTitle,
            OnlyWhenActive = onlyWhenActive,
            OwnPid = OwnPid,
            StartDelayMs = startDelay * 1000,
            StopAfterMs = stopAfter * 60000L,
        };

        void ToggleRun(bool fromHotkey)
        {
            if (IsRecording) return;
            if (runner != null && runner.IsActive)
            {
                runner.RequestStop("手动停止");
                return;
            }
            StartRun();
        }

        void StartRun()
        {
            CancelCapture();
            FlushCommit();
            BatchOpen = false;

            var snaps = new List<RowSnap>();
            var skipped = new List<string>();
            for (int i = 0; i < Rows.Count; i++)
            {
                var r = Rows[i];
                if (!r.Enabled) continue;
                if (r.IsKey && r.Vk == 0) { skipped.Add("第 " + (i + 1) + " 行没设置按键"); continue; }
                if (r.IsMouse && r.IsFixedPos && !r.HasPoint) { skipped.Add("第 " + (i + 1) + " 行没取点"); continue; }
                snaps.Add(r.Snap(i));
            }
            if (snaps.Count == 0)
            {
                AddLog(skipped.Count > 0 ? "没法开始：" + string.Join("，", skipped) + "。" : "没法开始：先添加并勾选至少一行动作。", 2);
                return;
            }

            if (IsBackground)
            {
                CheckTarget(true);
                if (targetState != 1)
                {
                    AddLog(HasTarget ? "没法开始：没找到目标窗口「" + targetTitle + "」，请重新选择。" : "没法开始：后台发送要先在左侧选择目标窗口。", 2);
                    return;
                }
            }
            else if (targetState != 1 && HasTarget)
            {
                CheckTarget(true);
            }

            var cfg = BuildConfig(snaps.ToArray());
            var rn = new Runner(cfg);
            rn.Finished += () => ui.BeginInvoke(new Action(() => OnRunnerFinished(rn)));

            foreach (var r in Rows)
            {
                r.Count = 0;
                r.Progress = 0;
                r.IsFiring = false;
                r.IsCurrent = false;
            }

            runner = rn;
            runCfg = cfg;
            IsRunning = true;
            ElapsedText = "00:00:00";
            CountText = "0";
            LoopText = "0";
            StatusText = "运行中";
            StatusBrush = Palette.Mint;
            StatusDetail = RunSummary(cfg);

            foreach (var s in skipped) AddLog("已跳过：" + s, 2);
            if (cfg.Background)
            {
                try
                {
                    IntPtr h = Send.KeyTarget(cfg.Target, out bool isEdit);
                    string cls = WindowUtil.GetClass(h);
                    var first = snaps.FirstOrDefault(x => !x.IsMouse);
                    string ch = first == null ? "" : (Send.CharFor(first.Vk, first.Scan, first.Mods) is char c ? "，字符 '" + c + "'" : "，无对应字符");
                    AddLog("后台发送到控件 " + cls + (h == cfg.Target ? "（窗口本身）" : "") +
                           (isEdit ? "：文本框，直接输入字符" + ch : "：发送按键消息"), 0);
                }
                catch { }
            }
            AddLog("开始运行：" + RunSummary(cfg), 4);
            if (SoundOn) Sounds.Start();
            rn.Start();
            tick.Start();
        }

        string RunSummary(RunConfig cfg)
        {
            string mode = cfg.Mode == 1 ? "随机顺序" : cfg.Mode == 2 ? "并行" : "顺序";
            string loops = cfg.Loops == 0 ? "无限循环" : (cfg.Mode == 2 ? "每行 " + cfg.Loops + " 次" : cfg.Loops + " 轮");
            string where = cfg.Background ? "后台发给「" + Short(cfg.TargetTitle) + "」" : "前台模拟";
            return cfg.Rows.Length + " 个动作，" + mode + "，" + loops + "，" + where;
        }

        static string Short(string s) => string.IsNullOrEmpty(s) ? "" : s.Length > 18 ? s.Substring(0, 17) + "…" : s;

        void OnTick()
        {
            var rn = runner;
            if (rn == null || runCfg == null) return;
            DrainEvents(rn);

            long now = Stopwatch.GetTimestamp();
            long firing = (long)(110 * Runner.TicksPerMs);
            var snaps = runCfg.Rows;
            for (int s = 0; s < snaps.Length; s++)
            {
                int idx = snaps[s].UiIndex;
                if (idx < 0 || idx >= Rows.Count) continue;
                var row = Rows[idx];
                row.Count = Interlocked.Read(ref rn.FireCount[s]);
                long lf = Volatile.Read(ref rn.LastFire[s]);
                row.IsFiring = lf != 0 && now - lf < firing;
                long ws = Volatile.Read(ref rn.WaitStart[s]);
                long we = Volatile.Read(ref rn.WaitEnd[s]);
                if (ws != 0 && we > ws)
                {
                    row.IsCurrent = true;
                    row.Progress = Math.Max(0, Math.Min(1, (now - ws) / (double)(we - ws)));
                }
                else
                {
                    row.IsCurrent = false;
                    row.Progress = 0;
                }
            }

            int state = rn.State;
            if (state == 1)
            {
                double left = (rn.CountdownEnd - now) / Runner.TicksPerMs / 1000.0;
                StatusText = "即将开始";
                StatusBrush = Palette.Yellow;
                StatusDetail = Math.Max(0, left).ToString("0.0") + " 秒后开始";
            }
            else
            {
                long start = rn.RunStart;
                if (start != 0) ElapsedText = FormatSpan((now - start) / (double)Stopwatch.Frequency);
                if (state == 3)
                {
                    StatusText = "已暂停";
                    StatusBrush = Palette.Yellow;
                    StatusDetail = rn.PauseReason ?? "";
                }
                else if (state == 2)
                {
                    StatusText = "运行中";
                    StatusBrush = Palette.Mint;
                    StatusDetail = RunSummary(runCfg);
                }
            }
            CountText = Interlocked.Read(ref rn.TotalFired).ToString("N0");
            LoopText = Volatile.Read(ref rn.LoopNo).ToString("N0");
        }

        static string FormatSpan(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return ((int)t.TotalHours).ToString("00") + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00");
        }

        void DrainEvents(Runner rn)
        {
            var batch = new List<LogEvent>();
            while (rn.Events.TryDequeue(out var ev)) batch.Add(ev);
            if (batch.Count == 0) return;
            int actions = batch.Count(b => b.IsAction);
            const int maxShown = 6;
            int skip = actions > maxShown ? actions - maxShown : 0;
            if (skip > 0) AddLog("…太快了，省略 " + skip + " 条动作记录", 0);
            foreach (var ev in batch)
            {
                if (ev.IsAction && skip > 0) { skip--; continue; }
                AddLogAt(ev.Time, ev.Text, ev.Kind);
            }
        }

        void OnRunnerFinished(Runner rn)
        {
            if (rn != runner) return;
            tick.Stop();
            DrainEvents(rn);
            var snaps = runCfg.Rows;
            for (int s = 0; s < snaps.Length; s++)
            {
                int idx = snaps[s].UiIndex;
                if (idx < 0 || idx >= Rows.Count) continue;
                var row = Rows[idx];
                row.Count = Interlocked.Read(ref rn.FireCount[s]);
                row.IsFiring = false;
                row.IsCurrent = false;
                row.Progress = 0;
            }
            long total = Interlocked.Read(ref rn.TotalFired);
            CountText = total.ToString("N0");
            if (rn.RunStart != 0) ElapsedText = FormatSpan((Stopwatch.GetTimestamp() - rn.RunStart) / (double)Stopwatch.Frequency);
            runner = null;
            IsRunning = false;
            string reason = rn.StopReason ?? "已停止";
            StatusText = "已停止";
            StatusBrush = Palette.Faint;
            StatusDetail = reason + "，共执行 " + total.ToString("N0") + " 次";
            AddLog("已停止（" + reason + "），共执行 " + total.ToString("N0") + " 次。", 0);
            if (SoundOn) Sounds.Stop();
        }

        // ================================================================ test one row

        public void TestRow(ActionRow row)
        {
            if (!IsIdle || row == null) return;
            CancelCapture();
            if (row.IsKey && row.Vk == 0) { AddLog("这一行还没设置按键，先点一下按键帽。", 2); return; }
            if (row.IsMouse && row.IsFixedPos && !row.HasPoint) { AddLog("这一行还没取点。", 2); return; }

            var snap = row.Snap(Rows.IndexOf(row));
            var cfg = BuildConfig(new[] { snap });
            string what = row.Describe();
            Action<string> done = err => ui.BeginInvoke(new Action(() =>
                AddLog(err == null ? "测试完成：" + what : "测试失败：" + err, err == null ? 4 : 3)));

            if (IsBackground)
            {
                CheckTarget(true);
                if (targetState != 1) { AddLog("后台发送要先在左侧选择目标窗口。", 2); return; }
                cfg.Target = targetHwnd;
                AddLog("测试：向「" + Short(targetTitle) + "」后台发送一次 " + what, 0);
                Runner.TestOnce(cfg, snap, 0, false, done);
            }
            else if (targetState == 1)
            {
                cfg.Target = targetHwnd;
                AddLog("测试：切到「" + Short(targetTitle) + "」并发送一次 " + what, 0);
                Runner.TestOnce(cfg, snap, 0, true, done);
            }
            else
            {
                AddLog("测试：3 秒后向最前面的窗口发送一次 " + what + "，请现在切过去。", 2);
                Runner.TestOnce(cfg, snap, 3000, false, done);
            }
        }

        // ================================================================ recording

        sealed class RecItem
        {
            public ActionRow Row;
            public uint Down;
            public uint? Up;
        }

        readonly List<RecEvent> recEvents = new List<RecEvent>();

        void ToggleRecord()
        {
            if (IsRunning) { AddLog("运行中不能录制，先停止。", 2); return; }
            if (IsRecording) StopRecording();
            else StartRecording();
        }

        void StartRecording()
        {
            CancelCapture();
            FlushCommit();
            BatchOpen = false;
            recEvents.Clear();
            IsRecording = true;
            Hook?.SetRecording(true);
            if (SoundOn) Sounds.Record();
            StatusText = "录制中";
            StatusBrush = Palette.Red;
            StatusDetail = "直接去操作键盘和鼠标，按 " + RecordHotkeyLabel + " 结束";
            AddLog("开始录制：直接去操作键盘和鼠标，按 " + RecordHotkeyLabel + " 结束。点 KeyPulse 自己的窗口不会被录进去。", 2);
        }

        void OnRecorded(RecEvent e)
        {
            if (!IsRecording) return;
            if (e.IsMouse && IsOverOwnWindow(e.X, e.Y)) return;
            recEvents.Add(e);
        }

        bool IsOverOwnWindow(int x, int y)
        {
            if (OwnerHwnd == IntPtr.Zero) return false;
            return Native.GetWindowRect(OwnerHwnd, out var r) && r.Contains(x, y);
        }

        void StopRecording()
        {
            if (!IsRecording) return;
            Hook?.SetRecording(false);
            IsRecording = false;
            uint end = unchecked((uint)Environment.TickCount);
            var rows = BuildRecordedRows(end);
            foreach (var r in rows) Rows.Add(r);
            if (rows.Count > 0) RowAdded?.Invoke(rows[rows.Count - 1]);
            if (SoundOn) Sounds.Record();
            AddLog(rows.Count > 0
                ? "录制结束：添加了 " + rows.Count + " 个动作，间隔按你的实际节奏上下浮动 10%。"
                : "录制结束：没有录到按键或点击。", rows.Count > 0 ? 4 : 2);
            ResetStatus();
        }

        static int ModFlag(int vk)
        {
            switch (vk)
            {
                case 0x10: case 0xA0: case 0xA1: return KeyNames.ModShift;
                case 0x11: case 0xA2: case 0xA3: return KeyNames.ModCtrl;
                case 0x12: case 0xA4: case 0xA5: return KeyNames.ModAlt;
                case 0x5B: case 0x5C: return KeyNames.ModWin;
                default: return 0;
            }
        }

        List<ActionRow> BuildRecordedRows(uint end)
        {
            var items = new List<RecItem>();
            var openKeys = new Dictionary<int, RecItem>();
            var openButtons = new Dictionary<int, RecItem>();
            var modDown = new Dictionary<int, RecEvent>();
            var modUsed = new HashSet<int>();

            foreach (var e in recEvents)
            {
                if (!e.IsMouse)
                {
                    bool isMod = KeyNames.IsModifierVk(e.Vk);
                    if (e.Down)
                    {
                        if (isMod)
                        {
                            if (!modDown.ContainsKey(e.Vk)) { modDown[e.Vk] = e; modUsed.Remove(e.Vk); }
                            continue;
                        }
                        if (openKeys.ContainsKey(e.Vk)) continue; // auto-repeat
                        int mods = 0;
                        foreach (var vk in modDown.Keys) { mods |= ModFlag(vk); modUsed.Add(vk); }
                        var row = new ActionRow(this) { Kind = 0, ModsIndex = KeyNames.ModsToIndex(mods) };
                        row.SetKey(e.Vk, e.Scan, e.Ext);
                        var it = new RecItem { Row = row, Down = e.Time };
                        items.Add(it);
                        openKeys[e.Vk] = it;
                    }
                    else
                    {
                        if (isMod)
                        {
                            if (modDown.TryGetValue(e.Vk, out var m))
                            {
                                modDown.Remove(e.Vk);
                                if (!modUsed.Contains(e.Vk))
                                {
                                    var row = new ActionRow(this) { Kind = 0 };
                                    row.SetKey(m.Vk, m.Scan, m.Ext);
                                    items.Add(new RecItem { Row = row, Down = m.Time, Up = e.Time });
                                }
                                modUsed.Remove(e.Vk);
                            }
                            continue;
                        }
                        if (openKeys.TryGetValue(e.Vk, out var it))
                        {
                            it.Up = e.Time;
                            openKeys.Remove(e.Vk);
                        }
                    }
                }
                else
                {
                    if (e.Button >= 5)
                    {
                        var row = new ActionRow(this) { Kind = 1, Button = e.Button, PosIndex = 0 };
                        items.Add(new RecItem { Row = row, Down = e.Time, Up = e.Time });
                        continue;
                    }
                    if (e.Down)
                    {
                        var row = new ActionRow(this) { Kind = 1, Button = e.Button, PosIndex = 1 };
                        SetRowPoint(row, new Native.POINT(e.X, e.Y), true);
                        var it = new RecItem { Row = row, Down = e.Time };
                        items.Add(it);
                        openButtons[e.Button] = it;
                    }
                    else if (openButtons.TryGetValue(e.Button, out var it))
                    {
                        it.Up = e.Time;
                        openButtons.Remove(e.Button);
                    }
                }
            }

            items.Sort((a, b) => unchecked((int)(a.Down - b.Down)));
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                uint next = i + 1 < items.Count ? items[i + 1].Down : end;
                long hold = it.Up.HasValue ? unchecked((int)(it.Up.Value - it.Down)) : 50;
                hold = Math.Max(0, Math.Min(hold, 2000));
                long gap = unchecked((int)(next - it.Down)) - hold;
                if (gap < 0) gap = 0;
                it.Row.MinMs = (int)Math.Round(gap * 0.9);
                it.Row.MaxMs = (int)Math.Round(gap * 1.1);
            }
            return items.Select(x => x.Row).ToList();
        }

        /// <summary>Stores a picked/recorded point, relative to the target's client area when it lies on the target.</summary>
        internal void SetRowPoint(ActionRow row, Native.POINT screen, bool onlyIfInside)
        {
            bool relative = false;
            var p = screen;
            if (targetState == 1 && Native.IsWindow(targetHwnd))
            {
                bool inside = WindowUtil.VisibleRect(targetHwnd).Contains(screen.X, screen.Y);
                if (inside || !onlyIfInside)
                {
                    Native.ScreenToClient(targetHwnd, ref p);
                    relative = true;
                }
            }
            row.X = relative ? p.X : screen.X;
            row.Y = relative ? p.Y : screen.Y;
            row.Relative = relative;
            row.HasPoint = true;
            row.PosIndex = 1;
        }

        // ================================================================ target window

        IntPtr targetHwnd;
        string targetTitle, targetProcess, targetClass;
        ImageSource targetIcon;
        int targetState;    // 0 none, 1 found, 2 saved but not found
        bool targetElevated;

        public bool HasTarget => targetState != 0;
        public string TargetTitle => targetState == 0 ? "还没有选择窗口" : (string.IsNullOrEmpty(targetTitle) ? "(无标题窗口)" : targetTitle);
        public string TargetSubtitle =>
            targetState == 0 ? (IsBackground ? "拖动右边的准星到目标窗口" : "不选也行，会发给最前面的窗口") :
            targetState == 1 ? targetProcess :
            "没找到这个窗口（" + targetProcess + "）";
        public Brush TargetDot => targetState == 1 ? Palette.Mint : targetState == 2 ? Palette.Red : Palette.Faint;
        public ImageSource TargetIcon => targetIcon;
        public bool TargetHasIcon => targetIcon != null;
        public bool ShowElevatedWarning => targetElevated && !IsAdmin && targetState == 1;

        string pickPreview;
        public string PickPreview { get => pickPreview; set { if (Set(ref pickPreview, value)) Raise(nameof(IsPicking)); } }
        public bool IsPicking => pickPreview != null;

        void RaiseTarget()
        {
            Raise(nameof(HasTarget), nameof(TargetTitle), nameof(TargetSubtitle), nameof(TargetDot),
                  nameof(TargetIcon), nameof(TargetHasIcon), nameof(ShowElevatedWarning));
            CommandManager.InvalidateRequerySuggested();
        }

        public void SetTarget(IntPtr h)
        {
            if (h == IntPtr.Zero || !Native.IsWindow(h)) return;
            var info = WindowUtil.Describe(h);
            targetHwnd = h;
            targetTitle = info.Title;
            targetProcess = info.Process;
            targetClass = info.ClassName;
            targetIcon = info.Icon;
            targetState = 1;
            targetElevated = !IsAdmin && WindowUtil.IsElevated(info.Pid);
            RaiseTarget();
            MarkDirty();
            AddLog("已选择窗口「" + TargetTitle + "」（" + targetProcess + "）", 4);
            if (targetElevated) AddLog("这个程序以管理员身份运行，需要用管理员身份重启 KeyPulse 才能控制它。", 2);
            HighlightRequested?.Invoke(h);
        }

        void ClearTarget()
        {
            targetHwnd = IntPtr.Zero;
            targetTitle = targetProcess = targetClass = null;
            targetIcon = null;
            targetState = 0;
            targetElevated = false;
            RaiseTarget();
            MarkDirty();
        }

        void HighlightTarget()
        {
            CheckTarget(true);
            if (targetState == 1)
            {
                if (Native.IsIconic(targetHwnd)) AddLog("目标窗口现在是最小化的。", 2);
                else HighlightRequested?.Invoke(targetHwnd);
            }
        }

        /// <summary>Keeps the target valid; re-finds it by title/process when its handle died (e.g. game restarted).</summary>
        void CheckTarget(bool force)
        {
            if (targetState == 0) return;
            if (targetHwnd != IntPtr.Zero && Native.IsWindow(targetHwnd))
            {
                if (targetState != 1) { targetState = 1; RaiseTarget(); }
                return;
            }
            if (IsRunning && !force) return;
            IntPtr h = WindowUtil.Find(targetTitle, targetProcess, targetClass);
            if (h != IntPtr.Zero)
            {
                targetHwnd = h;
                targetState = 1;
                targetIcon = WindowUtil.GetIcon(h);
                targetElevated = !IsAdmin && WindowUtil.IsElevated(WindowUtil.GetPid(h));
                RaiseTarget();
            }
            else if (targetState != 2 || targetHwnd != IntPtr.Zero)
            {
                targetHwnd = IntPtr.Zero;
                targetState = 2;
                RaiseTarget();
            }
        }

        bool windowListOpen;
        public bool WindowListOpen { get => windowListOpen; set => Set(ref windowListOpen, value); }

        string windowFilter = "";
        public string WindowFilter { get => windowFilter; set { if (Set(ref windowFilter, value ?? "")) ApplyWindowFilter(); } }

        public bool NoWindows => WindowItems.Count == 0;

        void RefreshWindows()
        {
            allWindows = WindowUtil.List(true);
            ApplyWindowFilter();
        }

        void ApplyWindowFilter()
        {
            WindowItems.Clear();
            string f = windowFilter.Trim();
            foreach (var w in allWindows)
            {
                if (f.Length == 0 ||
                    (w.Title ?? "").IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (w.Process ?? "").IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0)
                    WindowItems.Add(w);
            }
            Raise(nameof(NoWindows));
        }

        public void SelectWindow(WinInfo w)
        {
            WindowListOpen = false;
            if (w != null) SetTarget(w.Hwnd);
        }

        // ================================================================ batch add

        bool batchOpen;
        public bool BatchOpen { get => batchOpen; set { if (Set(ref batchOpen, value)) Raise(nameof(OverlayOpen)); } }

        string batchText = "";
        public string BatchText { get => batchText; set { if (Set(ref batchText, value ?? "")) ParseBatch(); } }

        int batchAction;
        public int BatchAction { get => batchAction; set => Set(ref batchAction, Math.Max(0, Math.Min(3, value))); }

        int batchMin = 1000, batchMax = 1000;
        public int BatchMin { get => batchMin; set => Set(ref batchMin, ClampMs(value)); }
        public int BatchMax { get => batchMax; set => Set(ref batchMax, ClampMs(value)); }

        string batchPreview = "", batchError = "", batchConfirmText = "添加";
        public string BatchPreview { get => batchPreview; set => Set(ref batchPreview, value); }
        public string BatchError { get => batchError; set => Set(ref batchError, value); }
        public string BatchConfirmText { get => batchConfirmText; set => Set(ref batchConfirmText, value); }

        readonly List<int[]> batchKeys = new List<int[]>();

        void OpenBatch()
        {
            CancelCapture();
            var last = Rows.LastOrDefault();
            if (last != null) { BatchMin = last.MinMs; BatchMax = last.MaxMs; }
            BatchText = "";
            ParseBatch();
            BatchOpen = true;
        }

        void ParseBatch()
        {
            batchKeys.Clear();
            var bad = new List<string>();
            foreach (var t in KeyNames.SplitTokens(batchText))
            {
                if (KeyNames.TryParse(t, out int vk, out int mods)) batchKeys.Add(new[] { vk, mods });
                else bad.Add(t);
            }
            BatchError = bad.Count > 0 ? "认不出：" + string.Join("、", bad) : "";
            BatchPreview = batchKeys.Count > 0
                ? string.Join("   ", batchKeys.Select(k => KeyNames.ModsText(k[1]) + KeyNames.Label(k[0], 0, false)))
                : "";
            BatchConfirmText = batchKeys.Count > 0 ? "添加 " + batchKeys.Count + " 个按键" : "添加";
        }

        void ConfirmBatch()
        {
            if (batchKeys.Count == 0)
            {
                if (string.IsNullOrEmpty(BatchError)) BatchError = "先输入至少一个按键";
                return;
            }
            if (!string.IsNullOrEmpty(BatchError)) return;
            ActionRow lastAdded = null;
            foreach (var k in batchKeys)
            {
                var r = new ActionRow(this) { Kind = 0, ActionIndex = batchAction, MinMs = batchMin, MaxMs = batchMax };
                r.SetKey(k[0], 0, false);
                r.ModsIndex = KeyNames.ModsToIndex(k[1]);
                Rows.Add(r);
                lastAdded = r;
            }
            AddLog("批量添加了 " + batchKeys.Count + " 个按键。", 4);
            BatchOpen = false;
            if (lastAdded != null) RowAdded?.Invoke(lastAdded);
        }

        // ================================================================ prompt dialog

        bool promptOpen;
        public bool PromptOpen { get => promptOpen; set { if (Set(ref promptOpen, value)) Raise(nameof(OverlayOpen)); } }
        public bool OverlayOpen => batchOpen || promptOpen;

        string promptTitle = "", promptMessage = "", promptText = "", promptError = "", promptConfirmText = "确定";
        bool promptHasInput, promptDanger;
        Action<string> promptAction;
        public string PromptTitle { get => promptTitle; set => Set(ref promptTitle, value); }
        public string PromptMessage { get => promptMessage; set { if (Set(ref promptMessage, value)) Raise(nameof(PromptHasMessage)); } }
        public bool PromptHasMessage => !string.IsNullOrEmpty(promptMessage);
        public string PromptText { get => promptText; set { if (Set(ref promptText, value ?? "")) PromptError = ""; } }
        public string PromptError { get => promptError; set => Set(ref promptError, value ?? ""); }
        public string PromptConfirmText { get => promptConfirmText; set => Set(ref promptConfirmText, value); }
        public bool PromptHasInput { get => promptHasInput; set => Set(ref promptHasInput, value); }
        public bool PromptDanger { get => promptDanger; set => Set(ref promptDanger, value); }

        void ShowPrompt(string title, string message, string initial, string confirm, bool input, bool danger, Action<string> action)
        {
            CancelCapture();
            PromptTitle = title;
            PromptMessage = message ?? "";
            PromptText = initial ?? "";
            PromptConfirmText = confirm;
            PromptHasInput = input;
            PromptDanger = danger;
            PromptError = "";
            promptAction = action;
            PromptOpen = true;
        }

        void ConfirmPrompt()
        {
            var a = promptAction;
            if (a == null) { PromptOpen = false; return; }
            PromptError = "";
            a((PromptText ?? "").Trim());
            if (string.IsNullOrEmpty(PromptError))
            {
                PromptOpen = false;
                promptAction = null;
            }
        }

        // ================================================================ profiles

        string currentProfile;
        bool suppressSwitch;

        public string CurrentProfile
        {
            get => currentProfile;
            set
            {
                if (suppressSwitch || string.IsNullOrEmpty(value) || value == currentProfile) return;
                if (!IsIdle)
                {
                    ui.BeginInvoke(new Action(() => Raise(nameof(CurrentProfile))));
                    return;
                }
                SwitchProfile(value);
                AddLog("已切换到方案「" + value + "」", 0);
            }
        }

        void LoadProfiles()
        {
            var names = Storage.ListProfiles();
            if (names.Count == 0)
            {
                try { Storage.Write(Storage.ProfilePath("默认方案"), DefaultProfile()); } catch { }
                names.Add("默认方案");
            }
            suppressSwitch = true;
            try
            {
                Profiles.Clear();
                foreach (var n in names) Profiles.Add(n);
                currentProfile = names.Contains(settings.Profile ?? "") ? settings.Profile : names[0];
                Raise(nameof(CurrentProfile));
            }
            finally { suppressSwitch = false; }
            ApplyProfile(Storage.Read<ProfileDto>(Storage.ProfilePath(currentProfile)) ?? DefaultProfile());
        }

        static ProfileDto DefaultProfile()
        {
            var p = new ProfileDto();
            p.Rows.Add(new RowDto { Kind = 0, Vk = 0x31, Scan = 0x02, MinMs = 800, MaxMs = 1500 });
            return p;
        }

        void SwitchProfile(string name)
        {
            if (currentProfile != null) SaveNow();
            suppressSwitch = true;
            try
            {
                currentProfile = name;
                Raise(nameof(CurrentProfile));
            }
            finally { suppressSwitch = false; }
            ApplyProfile(Storage.Read<ProfileDto>(Storage.ProfilePath(name)) ?? new ProfileDto());
            MarkDirty();
        }

        void ApplyProfile(ProfileDto p)
        {
            loading = true;
            suppressTracking = true;
            try
            {
                CancelCapture();
                Rows.Clear();
                foreach (var d in p.Rows ?? new List<RowDto>()) Rows.Add(ActionRow.FromDto(this, d));
                SendModeIndex = p.SendMode == 1 ? 1 : 0;
                OnlyWhenActive = p.OnlyWhenActive;
                RunModeIndex = p.RunMode;
                Infinite = p.Infinite;
                LoopCount = p.LoopCount;
                LoopMin = p.LoopMin;
                LoopMax = p.LoopMax;
                Speed = p.Speed <= 0 ? 100 : p.Speed;
                HoldMin = p.HoldMin;
                HoldMax = p.HoldMax;
                Human = p.Human;
                StartDelay = p.StartDelay;
                StopAfter = p.StopAfter;

                targetTitle = p.TargetTitle;
                targetProcess = p.TargetProcess;
                targetClass = p.TargetClass;
                targetHwnd = IntPtr.Zero;
                targetIcon = null;
                targetElevated = false;
                targetState = string.IsNullOrEmpty(targetTitle) && string.IsNullOrEmpty(targetProcess) ? 0 : 2;
            }
            finally
            {
                loading = false;
                suppressTracking = false;
            }
            if (targetState != 0) CheckTarget(true);
            RaiseTarget();
            undo.Clear();
            redo.Clear();
            lastRowsState = SerializeRows();
            CommandManager.InvalidateRequerySuggested();
        }

        ProfileDto BuildProfile() => new ProfileDto
        {
            Rows = Rows.Select(r => r.ToDto()).ToList(),
            TargetTitle = targetState == 0 ? null : targetTitle,
            TargetProcess = targetState == 0 ? null : targetProcess,
            TargetClass = targetState == 0 ? null : targetClass,
            SendMode = sendModeIndex,
            OnlyWhenActive = onlyWhenActive,
            RunMode = runModeIndex,
            Infinite = infinite,
            LoopCount = loopCount,
            LoopMin = loopMin,
            LoopMax = loopMax,
            Speed = (int)speed,
            HoldMin = holdMin,
            HoldMax = holdMax,
            Human = human,
            StartDelay = startDelay,
            StopAfter = stopAfter,
        };

        string NextName(string baseName)
        {
            baseName = Storage.Sanitize(baseName);
            if (string.IsNullOrEmpty(baseName)) baseName = "新方案";
            bool Exists(string n) => Profiles.Any(p => string.Equals(p, n, StringComparison.OrdinalIgnoreCase));
            if (!Exists(baseName)) return baseName;
            for (int i = 2; ; i++)
            {
                string n = baseName + " " + i;
                if (!Exists(n)) return n;
            }
        }

        string ValidateName(string name, string except)
        {
            string n = Storage.Sanitize(name);
            if (string.IsNullOrEmpty(n)) return "名字不能为空，也不能只有特殊符号";
            if (Profiles.Any(p => string.Equals(p, n, StringComparison.OrdinalIgnoreCase) &&
                                  !string.Equals(p, except, StringComparison.OrdinalIgnoreCase)))
                return "已经有叫「" + n + "」的方案了";
            return null;
        }

        void InsertProfileName(string n)
        {
            suppressSwitch = true;
            try
            {
                int i = 0;
                while (i < Profiles.Count && string.Compare(Profiles[i], n, StringComparison.CurrentCulture) < 0) i++;
                Profiles.Insert(i, n);
            }
            finally { suppressSwitch = false; }
        }

        void NewProfile() => ShowPrompt("新建方案", "从空白开始：动作列表和设置都是默认值。", NextName("新方案"), "新建", true, false, name =>
        {
            string err = ValidateName(name, null);
            if (err != null) { PromptError = err; return; }
            string n = Storage.Sanitize(name);
            SaveNow();
            Storage.Write(Storage.ProfilePath(n), new ProfileDto());
            InsertProfileName(n);
            SwitchProfile(n);
            AddLog("已新建方案「" + n + "」", 4);
        });

        void DuplicateProfile() => ShowPrompt("复制为新方案", "把当前方案的动作和设置原样复制一份。", NextName(currentProfile + " 副本"), "复制", true, false, name =>
        {
            string err = ValidateName(name, null);
            if (err != null) { PromptError = err; return; }
            string n = Storage.Sanitize(name);
            SaveNow();
            Storage.Write(Storage.ProfilePath(n), BuildProfile());
            InsertProfileName(n);
            SwitchProfile(n);
            AddLog("已复制为新方案「" + n + "」", 4);
        });

        void RenameProfile() => ShowPrompt("重命名方案", null, currentProfile, "重命名", true, false, name =>
        {
            string n = Storage.Sanitize(name);
            if (n == currentProfile) return;
            string err = ValidateName(n, currentProfile);
            if (err != null) { PromptError = err; return; }
            SaveNow();
            string oldPath = Storage.ProfilePath(currentProfile), newPath = Storage.ProfilePath(n);
            try
            {
                if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
                {
                    string tmp = oldPath + ".rename";
                    File.Move(oldPath, tmp);
                    File.Move(tmp, newPath);
                }
                else File.Move(oldPath, newPath);
            }
            catch (Exception ex) { PromptError = "重命名失败：" + ex.Message; return; }

            string old = currentProfile;
            suppressSwitch = true;
            try
            {
                Profiles.Remove(old);
                currentProfile = n;
            }
            finally { suppressSwitch = false; }
            InsertProfileName(n);
            suppressSwitch = true;
            try { Raise(nameof(CurrentProfile)); } finally { suppressSwitch = false; }
            SaveNow();
            AddLog("方案「" + old + "」已改名为「" + n + "」", 4);
        });

        void DeleteProfile() => ShowPrompt("删除方案", "确定删除「" + currentProfile + "」吗？删除后无法恢复。", null, "删除", false, true, _ =>
        {
            string name = currentProfile;
            try { File.Delete(Storage.ProfilePath(name)); }
            catch (Exception ex) { PromptError = "删除失败：" + ex.Message; return; }
            suppressSwitch = true;
            try { Profiles.Remove(name); } finally { suppressSwitch = false; }
            if (Profiles.Count == 0)
            {
                Storage.Write(Storage.ProfilePath("默认方案"), DefaultProfile());
                InsertProfileName("默认方案");
            }
            currentProfile = null;
            SwitchProfile(Profiles[0]);
            AddLog("已删除方案「" + name + "」", 0);
        });

        void ExportProfile()
        {
            var dlg = new SaveFileDialog
            {
                Title = "导出方案",
                Filter = "KeyPulse 方案 (*.json)|*.json",
                FileName = Storage.Sanitize(currentProfile) + ".json",
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                Storage.Write(dlg.FileName, BuildProfile());
                AddLog("方案已导出到 " + dlg.FileName, 4);
            }
            catch (Exception ex) { AddLog("导出失败：" + ex.Message, 3); }
        }

        void ImportProfile()
        {
            var dlg = new OpenFileDialog
            {
                Title = "导入方案",
                Filter = "KeyPulse 方案 (*.json)|*.json|所有文件 (*.*)|*.*",
            };
            if (dlg.ShowDialog() != true) return;
            var p = Storage.Read<ProfileDto>(dlg.FileName);
            if (p == null || p.Rows == null) { AddLog("这个文件不是有效的 KeyPulse 方案。", 3); return; }
            string n = NextName(Path.GetFileNameWithoutExtension(dlg.FileName));
            SaveNow();
            Storage.Write(Storage.ProfilePath(n), p);
            InsertProfileName(n);
            SwitchProfile(n);
            AddLog("已导入方案「" + n + "」", 4);
        }

        // ================================================================ persistence

        void MarkDirty()
        {
            if (loading) return;
            saveTimer.Stop();
            saveTimer.Start();
        }

        public void SaveNow()
        {
            saveTimer.Stop();
            try
            {
                if (!string.IsNullOrEmpty(currentProfile))
                    Storage.Write(Storage.ProfilePath(currentProfile), BuildProfile());
            }
            catch (Exception ex) { AddLog("保存方案失败：" + ex.Message, 3); }
            try
            {
                settings.Profile = currentProfile;
                settings.StartVk = startVk;
                settings.StartMods = startMods;
                settings.RecordVk = recordVk;
                settings.RecordMods = recordMods;
                settings.Sound = soundOn;
                settings.Topmost = topmost;
                settings.LogOpen = logOpen;
                Storage.Write(Storage.SettingsPath, settings);
            }
            catch { }
        }

        public void SetBounds(Rect r, bool maximized)
        {
            if (r.Width < 100 || r.Height < 100 || double.IsNaN(r.Left) || double.IsInfinity(r.Left)) return;
            settings.HasBounds = true;
            settings.Left = r.Left;
            settings.Top = r.Top;
            settings.Width = r.Width;
            settings.Height = r.Height;
            settings.Maximized = maximized;
        }

        public void Shutdown()
        {
            try
            {
                var rn = runner;
                if (rn != null) { rn.RequestStop("程序关闭"); rn.Join(1500); }
            }
            catch { }
            try { if (IsRecording) Hook?.SetRecording(false); } catch { }
            try { Hook?.Dispose(); } catch { }
            SaveNow();
        }

        // ================================================================ misc

        void RestartAsAdmin()
        {
            SaveNow();
            try
            {
                var psi = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                };
                Process.Start(psi);
                Shutdown();
                Application.Current.Shutdown();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                AddLog("已取消以管理员身份重启。", 0);
            }
            catch (Exception ex)
            {
                AddLog("以管理员身份重启失败：" + ex.Message, 3);
            }
        }

        public void AddLog(string text, int kind = 0) => AddLogAt(DateTime.Now, text, kind);

        void AddLogAt(DateTime time, string text, int kind)
        {
            Log.Add(new LogItem(time, text, kind));
            while (Log.Count > 400) Log.RemoveAt(0);
            LastLog = text;
            LogAdded?.Invoke();
        }
    }
}
