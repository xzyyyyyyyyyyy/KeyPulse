using System;
using System.Collections.Generic;
using System.Windows.Input;
using KeyPulse.Core;

namespace KeyPulse
{
    /// <summary>One line of the action list: a key or a mouse action with its own random interval.</summary>
    public sealed class ActionRow : ObservableObject
    {
        internal static readonly HashSet<string> ConfigProps = new HashSet<string>
        {
            nameof(Enabled), nameof(Kind), nameof(Vk), nameof(Scan), nameof(Ext), nameof(ModsIndex),
            nameof(ActionIndex), nameof(Button), nameof(PosIndex), nameof(X), nameof(Y),
            nameof(Relative), nameof(HasPoint), nameof(MinMs), nameof(MaxMs),
        };

        public const int MaxMsValue = 9999999;

        public ActionRow(MainViewModel owner)
        {
            Owner = owner;
            DeleteCommand = new RelayCommand(() => Owner?.DeleteRow(this), () => Owner != null && Owner.IsIdle);
            TestCommand = new RelayCommand(() => Owner?.TestRow(this), () => Owner != null && Owner.IsIdle);
        }

        public MainViewModel Owner { get; }
        public ICommand DeleteCommand { get; }
        public ICommand TestCommand { get; }

        // ---------------------------------------------------------------- config

        bool enabled = true;
        public bool Enabled { get => enabled; set => Set(ref enabled, value); }

        int kind;
        public int Kind
        {
            get => kind;
            set { if (Set(ref kind, value)) Raise(nameof(IsKey), nameof(IsMouse), nameof(CapLabel), nameof(CapTip), nameof(ShowPicker)); }
        }
        public bool IsKey => kind == 0;
        public bool IsMouse => kind == 1;

        int vk, scan;
        bool ext;
        public int Vk { get => vk; set { if (Set(ref vk, value)) Raise(nameof(CapLabel)); } }
        public int Scan { get => scan; set => Set(ref scan, value); }
        public bool Ext { get => ext; set { if (Set(ref ext, value)) Raise(nameof(CapLabel)); } }

        public void SetKey(int newVk, int newScan, bool newExt)
        {
            if (newScan == 0) KeyNames.ScanFor(newVk, out newScan, out newExt);
            Vk = newVk;
            Scan = newScan;
            Ext = newExt;
        }

        int modsIndex;
        public int ModsIndex
        {
            get => modsIndex;
            set { if (Set(ref modsIndex, Math.Max(0, Math.Min(KeyNames.ModTable.Length - 1, value)))) Raise(nameof(CapLabel)); }
        }
        public int Mods => KeyNames.IndexToMods(modsIndex);

        int actionIndex;
        public int ActionIndex { get => actionIndex; set => Set(ref actionIndex, Math.Max(0, Math.Min(3, value))); }

        int button;
        public int Button
        {
            get => button;
            set { if (Set(ref button, Math.Max(0, Math.Min(6, value)))) Raise(nameof(CapLabel), nameof(IsWheel)); }
        }
        public bool IsWheel => button >= 5;

        int posIndex;
        public int PosIndex
        {
            get => posIndex;
            set { if (Set(ref posIndex, value == 1 ? 1 : 0)) Raise(nameof(IsFixedPos), nameof(PosLabel), nameof(ShowPicker)); }
        }
        public bool IsFixedPos => posIndex == 1;
        public bool ShowPicker => kind == 1 && posIndex == 1;

        int x, y;
        bool relative, hasPoint;
        public int X { get => x; set { if (Set(ref x, value)) Raise(nameof(PosLabel)); } }
        public int Y { get => y; set { if (Set(ref y, value)) Raise(nameof(PosLabel)); } }
        public bool Relative { get => relative; set { if (Set(ref relative, value)) Raise(nameof(PosLabel)); } }
        public bool HasPoint { get => hasPoint; set { if (Set(ref hasPoint, value)) Raise(nameof(PosLabel)); } }

        public string PosLabel =>
            !IsFixedPos ? "" :
            !hasPoint ? "按住 ⊕ 拖到目标位置" :
            (relative ? "窗口内 " : "屏幕 ") + x + ", " + y;

        int minMs = 1000, maxMs = 1000;
        public int MinMs { get => minMs; set => Set(ref minMs, Clamp(value)); }
        public int MaxMs { get => maxMs; set => Set(ref maxMs, Clamp(value)); }
        static int Clamp(int v) => Math.Max(0, Math.Min(MaxMsValue, v));

        // ---------------------------------------------------------------- display / runtime

        public string CapLabel =>
            isCapturing ? "按键…" :
            IsKey ? (vk == 0 ? "按键" : KeyNames.ModsText(Mods) + KeyNames.Label(vk, scan, ext)) :
            Labels.MouseButtons[Math.Max(0, Math.Min(6, button))];

        public string CapTip => IsKey ? "点一下，再按下新的按键（可以带 Ctrl / Shift / Alt）" : "点一下选择鼠标按键";

        public string Describe() =>
            IsKey ? KeyNames.ModsText(Mods) + (vk == 0 ? "未设置" : KeyNames.Label(vk, scan, ext))
                  : Labels.MouseButtons[Math.Max(0, Math.Min(6, button))];

        int index;
        public int Index { get => index; set => Set(ref index, value); }

        long count;
        public long Count { get => count; set { if (Set(ref count, value)) Raise(nameof(CountText)); } }
        public string CountText => count == 0 ? "" : count.ToString("N0");

        bool isFiring;
        public bool IsFiring { get => isFiring; set => Set(ref isFiring, value); }

        bool isCurrent;
        public bool IsCurrent { get => isCurrent; set => Set(ref isCurrent, value); }

        double progress;
        public double Progress { get => progress; set => Set(ref progress, value); }

        bool isCapturing;
        public bool IsCapturing { get => isCapturing; set { if (Set(ref isCapturing, value)) Raise(nameof(CapLabel)); } }

        bool isPicking;
        public bool IsPicking { get => isPicking; set => Set(ref isPicking, value); }

        // ---------------------------------------------------------------- persistence

        public RowDto ToDto() => new RowDto
        {
            Enabled = enabled, Kind = kind, Vk = vk, Scan = scan, Ext = ext, ModsIndex = modsIndex,
            ActionIndex = actionIndex, Button = button, PosIndex = posIndex, X = x, Y = y,
            Relative = relative, HasPoint = hasPoint, MinMs = minMs, MaxMs = maxMs,
        };

        public static ActionRow FromDto(MainViewModel owner, RowDto d)
        {
            var r = new ActionRow(owner)
            {
                enabled = d.Enabled, kind = d.Kind == 1 ? 1 : 0, vk = d.Vk, scan = d.Scan, ext = d.Ext,
                modsIndex = Math.Max(0, Math.Min(KeyNames.ModTable.Length - 1, d.ModsIndex)),
                actionIndex = Math.Max(0, Math.Min(3, d.ActionIndex)),
                button = Math.Max(0, Math.Min(6, d.Button)),
                posIndex = d.PosIndex == 1 ? 1 : 0, x = d.X, y = d.Y,
                relative = d.Relative, hasPoint = d.HasPoint,
                minMs = Clamp(d.MinMs), maxMs = Clamp(d.MaxMs),
            };
            return r;
        }

        internal RowSnap Snap(int uiIndex) => new RowSnap
        {
            UiIndex = uiIndex,
            Label = Describe(),
            IsMouse = IsMouse,
            Vk = vk,
            Scan = scan,
            Ext = ext,
            Mods = Mods,
            Action = actionIndex,
            Button = button,
            FixedPos = IsFixedPos && hasPoint,
            Relative = relative,
            X = x,
            Y = y,
            MinMs = minMs,
            MaxMs = maxMs,
        };
    }
}
