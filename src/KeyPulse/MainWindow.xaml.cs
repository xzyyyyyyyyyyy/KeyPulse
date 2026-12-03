using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;
using KeyPulse.Core;

namespace KeyPulse
{
    public partial class MainWindow : Window
    {
        readonly MainViewModel vm;
        HighlightWindow highlight;
        bool logScrollPending;

        public MainWindow()
        {
            InitializeComponent();
            vm = new MainViewModel(Dispatcher);
            DataContext = vm;
            ApplySavedBounds();

            vm.LogAdded += OnLogAdded;
            vm.RowAdded += r => Dispatcher.BeginInvoke(new Action(() => ScrollRowIntoView(r)), DispatcherPriority.Background);
            vm.HighlightRequested += h => highlight?.ShowOver(h, true);
            vm.PropertyChanged += OnVmPropertyChanged;

            SourceInitialized += OnSourceInitialized;
            Loaded += (s, e) => vm.Initialize();
            Deactivated += (s, e) => vm.CancelCapture();
            StateChanged += (s, e) => UpdateChromeState();
            Closing += OnClosing;
            PreviewMouseDown += (s, e) => { if (vm.IsCapturingAny) vm.CancelCapture(); };
            PreviewKeyDown += OnPreviewKeyDown;

            RowsList.MouseMove += Rows_MouseMove;
            RowsList.MouseLeftButtonUp += (s, e) => EndRowDrag();
            RowsList.LostMouseCapture += (s, e) => EndRowDrag();
        }

        // ------------------------------------------------------------------ window chrome

        void ApplySavedBounds()
        {
            var s = vm.SavedSettings;
            if (s == null || !s.HasBounds || s.Width < MinWidth || s.Height < MinHeight) return;
            if (s.Width > 640) { s.Width = 460; s.Height = 660; } // size saved by the old, larger layout
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                                  SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            var r = new Rect(s.Left, s.Top, s.Width, s.Height);
            bool visible = r.Left < screen.Right - 120 && r.Right > screen.Left + 120 &&
                           r.Top >= screen.Top - 8 && r.Top < screen.Bottom - 80;
            if (visible)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = r.Left;
                Top = r.Top;
                Width = r.Width;
                Height = r.Height;
            }
            if (s.Maximized) WindowState = WindowState.Maximized;
        }

        void OnSourceInitialized(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            vm.OwnerHwnd = hwnd;
            try
            {
                int border = 0x00E7E4E4; // COLORREF (BGR) of #E4E4E7
                Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_BORDER_COLOR, ref border, 4);
                // Windows 11: ask DWM for rounded corners (ignored on Windows 10).
                int corner = Native.DWMWCP_ROUND;
                Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, 4);
            }
            catch { }
            highlight = new HighlightWindow();
            UpdateChromeState();
        }

        void UpdateChromeState()
        {
            RootGrid.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        }

        void SetCaption(double height)
        {
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = height,
                ResizeBorderThickness = new Thickness(5),
                GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false,
            });
        }

        // ------------------------------------------------------------------ mini mode

        Rect normalBounds = Rect.Empty;

        void Mini_Click(object sender, RoutedEventArgs e) => SetMini(!vm.MiniMode);

        void Link_Navigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
            catch { }
            e.Handled = true;
        }

        void SetMini(bool on)
        {
            if (on == vm.MiniMode) return;
            if (on)
            {
                if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
                normalBounds = new Rect(Left, Top, ActualWidth, ActualHeight);
                vm.CancelCapture();
                vm.MiniMode = true;
                MinWidth = 240;
                MinHeight = 90;
                SetCaption(30);
                Width = 300;
                Height = 104;
                Left = normalBounds.Right - Width;
                Top = normalBounds.Top;
            }
            else
            {
                vm.MiniMode = false;
                SetCaption(40);
                MinWidth = 420;
                MinHeight = 520;
                if (!normalBounds.IsEmpty)
                {
                    Width = normalBounds.Width;
                    Height = normalBounds.Height;
                    Left = Math.Max(SystemParameters.VirtualScreenLeft, Left + 300 - normalBounds.Width);
                    Top = Top;
                }
            }
        }

        void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        void Close_Click(object sender, RoutedEventArgs e) => Close();

        void OnClosing(object sender, CancelEventArgs e)
        {
            Rect b = vm.MiniMode && !normalBounds.IsEmpty ? normalBounds
                   : WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            vm.SetBounds(b, WindowState == WindowState.Maximized);
            vm.Shutdown();
            try { highlight?.Close(); } catch { }
        }

        // ------------------------------------------------------------------ view-model hooks

        void OnVmPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.BatchOpen) && vm.BatchOpen)
            {
                Dispatcher.BeginInvoke(new Action(() => { BatchBox.Focus(); BatchBox.SelectAll(); }), DispatcherPriority.Input);
            }
            else if (e.PropertyName == nameof(MainViewModel.PromptOpen) && vm.PromptOpen)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (vm.PromptHasInput) { PromptBox.Focus(); PromptBox.SelectAll(); }
                    else Keyboard.Focus(this);
                }), DispatcherPriority.Input);
            }
            else if (e.PropertyName == nameof(MainViewModel.SelectedTab) && vm.TabLog)
            {
                OnLogAdded();
            }
        }

        void OnLogAdded()
        {
            if (!vm.TabLog || logScrollPending) return;
            logScrollPending = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                logScrollPending = false;
                int n = LogList.Items.Count;
                if (n > 0) LogList.ScrollIntoView(LogList.Items[n - 1]);
            }), DispatcherPriority.Background);
        }

        void ScrollRowIntoView(ActionRow row)
        {
            if (RowsList.ItemContainerGenerator.ContainerFromItem(row) is FrameworkElement c) c.BringIntoView();
        }

        void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (vm.OverlayOpen)
            {
                if (e.Key == Key.Escape)
                {
                    vm.BatchOpen = false;
                    vm.PromptOpen = false;
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter || e.Key == Key.Return)
                {
                    if (Keyboard.FocusedElement is ComboBox cb && cb.IsDropDownOpen) return;
                    if (Keyboard.FocusedElement is ComboBoxItem) return;
                    if (vm.BatchOpen) vm.ConfirmBatchCommand.Execute(null);
                    else if (vm.PromptOpen) vm.ConfirmPromptCommand.Execute(null);
                    e.Handled = true;
                }
                return;
            }

            if (vm.WindowListOpen && (e.Key == Key.Enter || e.Key == Key.Return))
            {
                if (vm.WindowItems.Count > 0) vm.SelectWindow(vm.WindowItems[0]);
                e.Handled = true;
            }
        }

        // ------------------------------------------------------------------ window list popup

        void WindowPopup_Opened(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() => WindowFilterBox.Focus()), DispatcherPriority.Input);
        }

        void WindowList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (WindowList.SelectedItem is WinInfo w)
            {
                WindowList.SelectedItem = null;
                vm.SelectWindow(w);
            }
        }

        // ------------------------------------------------------------------ crosshair: pick target window

        bool pickingWindow;
        IntPtr pickCandidate;

        void Crosshair_Down(object sender, MouseButtonEventArgs e)
        {
            if (!vm.IsIdle) return;
            vm.CancelCapture();
            pickingWindow = true;
            pickCandidate = IntPtr.Zero;
            Crosshair.CaptureMouse();
            Mouse.OverrideCursor = Cursors.Cross;
            vm.PickPreview = "拖到要操作的窗口上";
            e.Handled = true;
        }

        void Crosshair_Move(object sender, MouseEventArgs e)
        {
            if (!pickingWindow) return;
            Native.GetCursorPos(out var p);
            IntPtr h = WindowUtil.TopLevelAt(p);
            if (h == pickCandidate) return;
            pickCandidate = h;
            if (h != IntPtr.Zero)
            {
                highlight?.ShowOver(h, false);
                string t = WindowUtil.GetTitle(h);
                vm.PickPreview = string.IsNullOrEmpty(t) ? "(无标题窗口)" : t;
            }
            else
            {
                highlight?.HideNow();
                vm.PickPreview = "拖到要操作的窗口上";
            }
        }

        void Crosshair_Up(object sender, MouseButtonEventArgs e) => EndWindowPick(true);

        void Crosshair_Lost(object sender, MouseEventArgs e) => EndWindowPick(false);

        void EndWindowPick(bool commit)
        {
            if (!pickingWindow) return;
            pickingWindow = false;
            Mouse.OverrideCursor = null;
            if (Crosshair.IsMouseCaptured) Crosshair.ReleaseMouseCapture();
            vm.PickPreview = null;
            IntPtr h = pickCandidate;
            pickCandidate = IntPtr.Zero;
            if (commit && h != IntPtr.Zero) vm.SetTarget(h);
            else highlight?.HideNow();
        }

        // ------------------------------------------------------------------ crosshair: pick a click point

        ActionRow pointRow;
        FrameworkElement pointEl;

        void Pick_Down(object sender, MouseButtonEventArgs e)
        {
            if (!vm.IsIdle) return;
            var el = (FrameworkElement)sender;
            if (!(el.DataContext is ActionRow row)) return;
            vm.CancelCapture();
            pointRow = row;
            pointEl = el;
            vm.BeginDrag();
            row.IsPicking = true;
            el.CaptureMouse();
            Mouse.OverrideCursor = Cursors.Cross;
            UpdatePoint();
            e.Handled = true;
        }

        void Pick_Move(object sender, MouseEventArgs e)
        {
            if (pointRow != null) UpdatePoint();
        }

        void Pick_Up(object sender, MouseButtonEventArgs e) => EndPointPick();

        void Pick_Lost(object sender, MouseEventArgs e) => EndPointPick();

        void UpdatePoint()
        {
            Native.GetCursorPos(out var p);
            vm.SetRowPoint(pointRow, p, true);
        }

        void EndPointPick()
        {
            if (pointRow == null) return;
            var row = pointRow;
            var el = pointEl;
            pointRow = null;
            pointEl = null;
            Mouse.OverrideCursor = null;
            if (el != null && el.IsMouseCaptured) el.ReleaseMouseCapture();
            row.IsPicking = false;
            vm.EndDrag();
            vm.AddLog("第 " + row.Index + " 行点击位置：" + row.PosLabel, 4);
        }

        // ------------------------------------------------------------------ keycap click

        void Keycap_Click(object sender, RoutedEventArgs e)
        {
            var el = (FrameworkElement)sender;
            if (!(el.DataContext is ActionRow row) || !vm.IsIdle) return;
            if (row.IsKey)
            {
                vm.BeginCapture(row);
                return;
            }
            var menu = new ContextMenu { PlacementTarget = el, Placement = PlacementMode.Bottom, HorizontalOffset = -8, VerticalOffset = -4 };
            for (int i = 0; i < Labels.MouseButtons.Length; i++)
            {
                int b = i;
                var item = new MenuItem { Header = Labels.MouseButtons[i], IsChecked = row.Button == i };
                item.Click += (s, a) => row.Button = b;
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }

        // ------------------------------------------------------------------ row "more" menu

        static readonly string[] ModNames = { "无", "Ctrl", "Shift", "Alt", "Win", "Ctrl + Shift", "Ctrl + Alt", "Shift + Alt", "Ctrl + Shift + Alt" };

        void RowMenu_Click(object sender, RoutedEventArgs e)
        {
            var el = (FrameworkElement)sender;
            if (!(el.DataContext is ActionRow row) || !vm.IsIdle) return;
            var menu = new ContextMenu { PlacementTarget = el, Placement = PlacementMode.Bottom, HorizontalOffset = -8, VerticalOffset = -6 };
            void Header(string t) => menu.Items.Add(new MenuItem { Header = t, IsEnabled = false, FontSize = 11.5 });
            void Item(string t, bool check, Action a)
            {
                var mi = new MenuItem { Header = t, IsChecked = check };
                mi.Click += (s, x) => a();
                menu.Items.Add(mi);
            }

            if (row.IsKey)
            {
                Item("更换按键…", false, () => vm.BeginCapture(row));
                menu.Items.Add(new Separator());
                Header("组合键");
                for (int i = 0; i < ModNames.Length; i++)
                {
                    int m = i;
                    Item(ModNames[i], row.ModsIndex == i, () => row.ModsIndex = m);
                }
            }
            else
            {
                Header("鼠标按键");
                for (int i = 0; i < Labels.MouseButtons.Length; i++)
                {
                    int b = i;
                    Item(Labels.MouseButtons[i], row.Button == i, () => row.Button = b);
                }
                menu.Items.Add(new Separator());
                Header("点击位置");
                Item("鼠标当前位置", row.PosIndex == 0, () => row.PosIndex = 0);
                Item("指定坐标（拖动黑色准星取点）", row.PosIndex == 1, () => row.PosIndex = 1);
            }
            menu.Items.Add(new Separator());
            Item("试一下", false, () => vm.TestRow(row));
            Item("删除这一行", false, () => vm.DeleteRow(row));
            menu.IsOpen = true;
        }

        // ------------------------------------------------------------------ profile menu

        void ProfileMenu_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu { PlacementTarget = ProfileMenuButton, Placement = PlacementMode.Bottom, HorizontalOffset = -8, VerticalOffset = -4 };
            void Add(string header, ICommand cmd) => menu.Items.Add(new MenuItem { Header = header, Command = cmd });
            Add("新建方案", vm.NewProfileCommand);
            Add("复制为新方案", vm.DuplicateProfileCommand);
            Add("重命名", vm.RenameProfileCommand);
            Add("删除方案", vm.DeleteProfileCommand);
            menu.Items.Add(new Separator());
            Add("导出到文件…", vm.ExportProfileCommand);
            Add("从文件导入…", vm.ImportProfileCommand);
            menu.IsOpen = true;
        }

        // ------------------------------------------------------------------ drag to reorder rows

        ActionRow dragRow;

        void Drag_Down(object sender, MouseButtonEventArgs e)
        {
            if (!vm.IsIdle) return;
            if (!(((FrameworkElement)sender).DataContext is ActionRow row)) return;
            dragRow = row;
            vm.BeginDrag();
            // Capture on the list itself: the row's own elements get re-parented while it moves.
            RowsList.CaptureMouse();
            Mouse.OverrideCursor = Cursors.SizeNS;
            e.Handled = true;
        }

        void Rows_MouseMove(object sender, MouseEventArgs e)
        {
            if (dragRow == null) return;
            int from = vm.Rows.IndexOf(dragRow);
            int to = IndexAt(e.GetPosition(RowsList).Y);
            if (from >= 0 && to >= 0 && to != from) vm.MoveRow(from, to);

            double y = e.GetPosition(RowsScroll).Y;
            if (y < 28) RowsScroll.LineUp();
            else if (y > RowsScroll.ActualHeight - 28) RowsScroll.LineDown();
        }

        int IndexAt(double y)
        {
            int n = vm.Rows.Count;
            for (int i = 0; i < n; i++)
            {
                if (!(RowsList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement c)) continue;
                Point top = c.TranslatePoint(new Point(0, 0), RowsList);
                if (y < top.Y + c.ActualHeight) return i;
            }
            return n - 1;
        }

        void EndRowDrag()
        {
            if (dragRow == null) return;
            dragRow = null;
            Mouse.OverrideCursor = null;
            if (RowsList.IsMouseCaptured) RowsList.ReleaseMouseCapture();
            vm.EndDrag();
        }
    }
}
