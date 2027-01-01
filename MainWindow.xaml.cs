using Hardcodet.Wpf.TaskbarNotification;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static DesktopNote.Helpers;

namespace DesktopNote
{
    public class ThicknessConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            Thickness p;
            if (parameter == null) p = new Thickness(1);
            else p = (Thickness)new System.Windows.ThicknessConverter().ConvertFrom(parameter);
            var d = (double)value;
            return new Thickness(d * p.Left, d * p.Top, d * p.Right, d * p.Bottom);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }


    public partial class MainWindow : Window
    {
        internal readonly Setting CurrentSetting;
        internal readonly object lock_save = new object();

        //override CurrentSetting with values loaded from note content file
        private const int SaveCountDownValue = 2000;
        private readonly CancellationTokenSource SaveCountDownCancel = new CancellationTokenSource();
        private readonly object saveDebounceLock = new object();
        private CancellationTokenSource saveDebounceCts;
        private Task SaveNoteTask;
        private Point MousePos;
        // 停靠时左键单击边缘展开后，吞掉随之而来的 MouseLeftButtonUp，避免立即重新停靠
        private bool SuppressDockOnClickRelease;
        private DispatcherTimer DockTimer;
        private DispatcherTimer UndockTimer;
        private bool IsResizing;

        #region Inline formula editor state
        private Run inlineTargetRun;
        private int inlineTargetCellIndex = -1;
        private TextRange inlineLineTarget;
        private string inlineLineAmount;
        private string inlineLineExpectedText;
        private string inlineTargetAddress;
        private bool inlineLoading;
        private bool IsInlineFormulaOpen => Pnl_Formula != null && Pnl_Formula.Visibility == Visibility.Visible;
        #endregion


        public MainWindow(Setting setting)
        {
            InitializeComponent();
            CurrentSetting = setting;
            CurrentSetting.MainWin = this;
            RTB_Main.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, RTB_Main_Copy, RTB_Main_CanCopy));
        }

        //public MainWindow(string path)
        //{
        //    InitializeComponent();
        //    note_path = path;
        //}


        #region Docking
        private DockStatus LastDockedTo;

        public DockStatus DockedTo
        {
            get { return (DockStatus)GetValue(DockedToProperty); }
            set { SetValue(DockedToProperty, value); }
        }
        public static readonly DependencyProperty DockedToProperty =
            DependencyProperty.Register("DockedTo", typeof(DockStatus), typeof(MainWindow), new PropertyMetadata(DockStatus.None, new PropertyChangedCallback(OnDockedToChanged)));


        private static void OnDockedToChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var ds = (DockStatus)e.NewValue;
            var win = (MainWindow)d;
            if (ds == DockStatus.None) {
                win.ResizeMode = ResizeMode.CanResizeWithGrip;
            }
            else {
                win.ResizeMode = ResizeMode.NoResize;
            }
            RefreshExpandedDockedNoteCache();
        }

        /// <summary>
        /// Dock the MainWindow based on its location.
        /// </summary>
        /// <param name="changePos">Update LastDockStatus if set to True.</param>
        internal void DockToSide(bool changePos = false)
        {
            if (DockedTo != DockStatus.None) return;

            double toval;
            DependencyProperty tgtpro;
            double pad = 15d;
            DockStatus dockto;
            if (changePos) {
                App.CurrScrnRect = new GetCurrentMonitor().GetInfo(this);
                if (Left <= App.CurrScrnRect.Left) //dock left
                {
                    toval = App.CurrScrnRect.Left - ActualWidth + pad;
                    tgtpro = LeftProperty;
                    dockto = DockStatus.Left;
                }

                else if (Left + ActualWidth >= App.CurrScrnRect.Right) //dock right
                {
                    toval = App.CurrScrnRect.Right - pad;
                    tgtpro = LeftProperty;
                    dockto = DockStatus.Right;
                }

                else if (Top <= App.CurrScrnRect.Top) //dock top
                {
                    toval = App.CurrScrnRect.Top - ActualHeight + pad;
                    tgtpro = TopProperty;
                    dockto = DockStatus.Top;
                }

                else if (Top + ActualHeight >= App.CurrScrnRect.Bottom) //dock bottom
                {
                    toval = App.CurrScrnRect.Bottom - pad;
                    tgtpro = TopProperty;
                    dockto = DockStatus.Bottom;
                }
                else {
                    LastDockedTo = DockStatus.None;
                    RefreshExpandedDockedNoteCache();
                    return;
                }
                LastDockedTo = dockto;
            }
            else //restore last docking position
            {
                dockto = LastDockedTo;
                switch (LastDockedTo) {
                    case DockStatus.Left:
                        toval = App.CurrScrnRect.Left - ActualWidth + pad;
                        tgtpro = LeftProperty;
                        break;
                    case DockStatus.Right:
                        toval = App.CurrScrnRect.Right - pad;
                        tgtpro = LeftProperty;
                        break;
                    case DockStatus.Top:
                        toval = App.CurrScrnRect.Top - ActualHeight + pad;
                        tgtpro = TopProperty;
                        break;
                    case DockStatus.Bottom:
                        toval = App.CurrScrnRect.Bottom - pad;
                        tgtpro = TopProperty;
                        break;
                    default:
                        return;
                }
            }

            var anim_move = new DoubleAnimation(toval, new Duration(new TimeSpan(0, 0, 0, 0, 500))) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var anim_fade = new DoubleAnimation(0.4, new Duration(new TimeSpan(0, 0, 0, 0, 300))) {
                BeginTime = new TimeSpan(0, 0, 0, 0, 200)
            };
            var anim_prop = new ObjectAnimationUsingKeyFrames();
            anim_prop.KeyFrames.Add(new DiscreteObjectKeyFrame(DockStatus.Docking, KeyTime.FromTimeSpan(new TimeSpan(0, 0, 0))));
            anim_prop.KeyFrames.Add(new DiscreteObjectKeyFrame(dockto, KeyTime.FromTimeSpan(new TimeSpan(0, 0, 0, 0, 500))));
            BeginAnimation(tgtpro, anim_move);
            BeginAnimation(OpacityProperty, anim_fade);
            BeginAnimation(DockedToProperty, anim_prop);
            RefreshExpandedDockedNoteCache();
        }

        internal void UnDock()
        {
            if (!DockedTo.Docked()) return; //not docked

            double toval;
            DependencyProperty tgtpro;
            //double pad = 15d;
            DockStatus dockto;
            if (DockedTo == DockStatus.Left) //Me.Left = App.CurrScrnRect.left - Me.ActualWidth + pad Then
            {
                toval = App.CurrScrnRect.Left;
                tgtpro = LeftProperty;
                dockto = DockStatus.None;
            }
            else if (DockedTo == DockStatus.Right) //Me.Left = App.CurrScrnRect.right - pad Then
            {
                toval = App.CurrScrnRect.Right - ActualWidth;
                tgtpro = LeftProperty;
                dockto = DockStatus.None;
            }
            else if (DockedTo == DockStatus.Top) //Me.Top = App.CurrScrnRect.top - Me.ActualHeight + pad Then
            {
                toval = App.CurrScrnRect.Top;
                tgtpro = TopProperty;
                dockto = DockStatus.None;
            }
            else if (DockedTo == DockStatus.Bottom) //Me.Top = App.CurrScrnRect.bottom - pad Then
            {
                toval = App.CurrScrnRect.Bottom - ActualHeight;
                tgtpro = TopProperty;
                dockto = DockStatus.None;
            }
            else
                return;

            var anim_move = new DoubleAnimation(toval, new Duration(new TimeSpan(0, 0, 0, 0, 300)), FillBehavior.Stop) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var anim_fade = new DoubleAnimationUsingKeyFrames();
            anim_fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(new TimeSpan(0, 0, 0))));
            var anim_prop = new ObjectAnimationUsingKeyFrames();
            anim_prop.KeyFrames.Add(new DiscreteObjectKeyFrame(DockStatus.Docking, KeyTime.FromTimeSpan(new TimeSpan(0, 0, 0))));
            anim_prop.KeyFrames.Add(new DiscreteObjectKeyFrame(dockto, KeyTime.FromTimeSpan(new TimeSpan(0, 0, 0, 0, 500))));

            BeginAnimation(tgtpro, anim_move);
            BeginAnimation(OpacityProperty, anim_fade);
            BeginAnimation(DockedToProperty, anim_prop);

            // 展开后自动聚焦便签画布，无需先点击画布即可输入或使用 Ctrl+F 等快捷键。
            FocusNoteCanvasAfterUndock();

            if (!CurrentSetting.AutoDock) return;
            //create timer if not already created, to dock when conditions met
            if (DockTimer != null && DockTimer.IsEnabled) return;
            DockTimer = new DispatcherTimer() { Interval = TimeSpan.FromSeconds(2) };
            Debug.Print("DockTimer created.");

            DockTimer.Tick += (s1, e1) => {
                //!LastDockedTo.Docked() = not attached to any side
                if (!CurrentSetting.AutoDock || DockedTo.Docked() || !LastDockedTo.Docked()) {
                    DockTimer.Stop();
                    DockTimer = null;
                    Debug.Print("DockTimer stopped.");
                }
                else if (ShouldDock()) {
                    DockToSide();
                    DockTimer.Stop();
                    DockTimer = null;
                    Debug.Print("DockTimer stopped.");
                }
            };
            DockTimer.Start();
            Debug.Print("DockTimer started.");
        }

        /// <summary>
        /// 停靠的便签展开后，激活窗口并把键盘焦点交给便签画布（自由排版模式为当前文本容器），
        /// 这样展开后不用先点击画布，就能直接输入或按 Ctrl+F 搜索。
        /// </summary>
        private void FocusNoteCanvasAfterUndock()
        {
            if (!IsLoaded) return;
            Activated -= Win_Main_ActivatedAfterUndock;
            Activated += Win_Main_ActivatedAfterUndock;
            if (!IsActive) {
                // 悬停展开时本进程不在前台，单纯 Activate() 会被系统的前台锁拦下，先强制切到前台。
                WinAPI.ForceForeground(this);
                Activate();
            }
            if (IsActive) {
                Activated -= Win_Main_ActivatedAfterUndock;
                FocusNoteCanvas();
            }
        }

        private void Win_Main_ActivatedAfterUndock(object sender, EventArgs e)
        {
            Activated -= Win_Main_ActivatedAfterUndock;
            FocusNoteCanvas();
        }

        private void FocusNoteCanvas()
        {
            RichTextBox target = GetFreeCanvasTargetEditor();
            if (target == null) target = RTB_Main;
            if (target != null) target.Focus();
        }

        /// <summary>
        /// 屏幕边缘停靠的笔记展开后，按 ESC 可快速恢复停靠（只对已展开的笔记生效）。
        /// </summary>
        internal bool TryDockBackToEdge()
        {
            if (CurrentSetting == null || !CurrentSetting.AutoDock) return false;
            if (!LastDockedTo.Docked()) return false;
            if (DockedTo != DockStatus.None && DockedTo != DockStatus.Docking) return false;
            if (DockedTo == DockStatus.Docking) {
                BeginAnimation(DockedToProperty, null);
                DockedTo = DockStatus.None;
            }
            if (UndockTimer != null) {
                UndockTimer.Stop();
                UndockTimer = null;
            }
            if (DockTimer != null) {
                DockTimer.Stop();
                DockTimer = null;
            }
            App.CurrScrnRect = new GetCurrentMonitor().GetInfo(this);
            DockToSide(false);
            return true;
        }

        private static void DockAllExpandedNotes()
        {
            if (App.MainWindows == null) return;
            for (int i = 0; i < App.MainWindows.Count; i++) {
                MainWindow win = App.MainWindows[i];
                if (win != null) win.TryDockBackToEdge();
            }
        }

        #region Global Escape dock hook
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int VK_ESCAPE = 0x1B;
        private static IntPtr escapeHook = IntPtr.Zero;
        private static WinAPI.LowLevelKeyboardProc escapeHookProc;
        private static volatile bool anyExpandedDockedNote;

        private static bool ComputeAnyExpandedDockedNote()
        {
            if (App.MainWindows == null) return false;
            for (int i = 0; i < App.MainWindows.Count; i++) {
                MainWindow win = App.MainWindows[i];
                if (win == null || win.CurrentSetting == null || !win.CurrentSetting.AutoDock) continue;
                if (!win.LastDockedTo.Docked()) continue;
                if (win.DockedTo == DockStatus.None || win.DockedTo == DockStatus.Docking) return true;
            }
            return false;
        }

        private static void RefreshExpandedDockedNoteCache()
        {
            anyExpandedDockedNote = ComputeAnyExpandedDockedNote();
            // 全局键鼠钩子只在确实有「已展开的停靠便签」时才安装，全部收起后立即卸载，
            // 避免程序闲置时仍参与全系统每一次鼠标/键盘输入的钩子回调。
            if (anyExpandedDockedNote) {
                InstallEscapeHook();
                InstallOutsideClickDockHook();
            }
            else {
                UninstallEscapeHook();
                UninstallOutsideClickDockHook();
            }
        }

        private static bool AnyExpandedDockedNote()
        {
            if (!anyExpandedDockedNote) return false;
            bool any = ComputeAnyExpandedDockedNote();
            if (!any) anyExpandedDockedNote = false;
            return any;
        }

        internal static void InstallEscapeHook()
        {
            if (escapeHook != IntPtr.Zero) return;
            escapeHookProc = EscapeHookCallback;
            escapeHook = WinAPI.SetWindowsHookEx(WH_KEYBOARD_LL, escapeHookProc, WinAPI.GetModuleHandle(null), 0);
        }

        internal static void UninstallEscapeHook()
        {
            if (escapeHook != IntPtr.Zero) {
                WinAPI.UnhookWindowsHookEx(escapeHook);
                escapeHook = IntPtr.Zero;
            }
            escapeHookProc = null;
        }

        private static IntPtr EscapeHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && wParam == (IntPtr)WM_KEYDOWN && Marshal.ReadInt32(lParam) == VK_ESCAPE && anyExpandedDockedNote) {
                try {
                    IntPtr fg = WinAPI.GetForegroundWindow();
                    uint pid = 0;
                    if (fg != IntPtr.Zero) WinAPI.GetWindowThreadProcessId(fg, out pid);
                    if (pid != (uint)Process.GetCurrentProcess().Id && AnyExpandedDockedNote()) {
                        Application app = Application.Current;
                        if (app != null) app.Dispatcher.BeginInvoke(new Action(DockAllExpandedNotes));
                    }
                }
                catch { }
            }
            return WinAPI.CallNextHookEx(escapeHook, nCode, wParam, lParam);
        }
        #endregion

        #region Global outside-click dock hook
        private const int WH_MOUSE_LL = 14;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_XBUTTONDOWN = 0x020B;
        private static IntPtr dockMouseHook = IntPtr.Zero;
        private static WinAPI.LowLevelMouseProc dockMouseHookProc;

        internal static void InstallOutsideClickDockHook()
        {
            if (dockMouseHook != IntPtr.Zero) return;
            dockMouseHookProc = OutsideClickDockCallback;
            dockMouseHook = WinAPI.SetWindowsHookExMouse(WH_MOUSE_LL, dockMouseHookProc, WinAPI.GetModuleHandle(null), 0);
        }

        internal static void UninstallOutsideClickDockHook()
        {
            if (dockMouseHook != IntPtr.Zero) {
                WinAPI.UnhookWindowsHookEx(dockMouseHook);
                dockMouseHook = IntPtr.Zero;
            }
            dockMouseHookProc = null;
        }

        private static bool IsDockMouseDown(IntPtr wParam)
        {
            int msg = wParam.ToInt32();
            return msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN || msg == WM_XBUTTONDOWN;
        }

        private static IntPtr OutsideClickDockCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && IsDockMouseDown(wParam) && anyExpandedDockedNote && AnyExpandedDockedNote()) {
                try {
                    // 点击落在其他进程的窗口（桌面、其他程序、任务栏等）时，按 ESC 的判定逻辑收起展开的停靠便签；
                    // 落在本进程窗口（便签自身、格式栏、搜索框、菜单等）时不处理。
                    WinAPI.MSLLHOOKSTRUCT info = (WinAPI.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(WinAPI.MSLLHOOKSTRUCT));
                    IntPtr hwnd = WinAPI.WindowFromPoint(info.pt);
                    uint pid = 0;
                    if (hwnd != IntPtr.Zero) WinAPI.GetWindowThreadProcessId(hwnd, out pid);
                    if (hwnd == IntPtr.Zero || pid != (uint)Process.GetCurrentProcess().Id) {
                        Application app = Application.Current;
                        if (app != null) app.Dispatcher.BeginInvoke(new Action(DockAllExpandedNotes));
                    }
                }
                catch { }
            }
            return WinAPI.CallNextHookEx(dockMouseHook, nCode, wParam, lParam);
        }
        #endregion

        #region Undock shortcut
        private const int UndockHotkeyId = 0x4E55;
        private bool undockHotkeyRegistered;

        private static bool TryParseUndockShortcut(string shortcut, out uint mods, out uint vk)
        {
            mods = 0;
            vk = 0;
            if (string.IsNullOrWhiteSpace(shortcut)) return false;
            string[] parts = shortcut.Split('+');
            if (parts.Length == 0) return false;
            string key = parts[parts.Length - 1].Trim();
            for (int i = 0; i < parts.Length - 1; i++) {
                switch (parts[i].Trim().ToUpperInvariant()) {
                    case "ALT": mods |= 0x0001; break;
                    case "CTRL":
                    case "CONTROL": mods |= 0x0002; break;
                    case "SHIFT": mods |= 0x0004; break;
                    case "WIN": mods |= 0x0008; break;
                    default: return false;
                }
            }
            string upperKey = key.ToUpperInvariant();
            if (mods == 0 && upperKey.Length == 2 && upperKey[0] == 'F' && upperKey[1] >= '1' && upperKey[1] <= '8') {
                vk = (uint)(0x70 + (upperKey[1] - '1'));
                return true;
            }
            if (key.Length == 1) {
                char c = char.ToUpperInvariant(key[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) {
                    vk = (uint)c;
                    return mods != 0;
                }
            }
            return false;
        }

        private void UnregisterUndockShortcut()
        {
            if (undockHotkeyRegistered) {
                IntPtr handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (handle != IntPtr.Zero) WinAPI.UnregisterHotKey(handle, UndockHotkeyId);
                undockHotkeyRegistered = false;
            }
        }

        private bool RegisterUndockShortcut(string shortcut)
        {
            if (string.IsNullOrWhiteSpace(shortcut)) return true;
            uint mods;
            uint vk;
            if (!TryParseUndockShortcut(shortcut, out mods, out vk)) return false;
            IntPtr handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return false;
            if (!WinAPI.RegisterHotKey(handle, UndockHotkeyId, mods, vk)) return false;
            undockHotkeyRegistered = true;
            return true;
        }

        private void RefreshUndockShortcut()
        {
            UnregisterUndockShortcut();
            if (CurrentSetting == null) return;
            RegisterUndockShortcut(CurrentSetting.UndockShortcut ?? "");
        }

        /// <summary>
        /// 右键格式窗口内按笔记设置停靠展开快捷键；返回 false 表示注册失败（已被其他程序占用）。
        /// </summary>
        internal bool SetUndockShortcut(string shortcut)
        {
            if (CurrentSetting == null) return false;
            string normalized = shortcut ?? "";
            string old = CurrentSetting.UndockShortcut ?? "";
            if (string.Equals(old, normalized, StringComparison.OrdinalIgnoreCase)) return true;
            UnregisterUndockShortcut();
            if (normalized.Length == 0 || RegisterUndockShortcut(normalized)) {
                CurrentSetting.UndockShortcut = normalized;
                TriggerAutoSave();
                return true;
            }
            // 恢复原快捷键
            CurrentSetting.UndockShortcut = old;
            RegisterUndockShortcut(old);
            return false;
        }

        /// <summary>
        /// 右键格式窗口内按笔记设置“停靠时仅允许快捷键或左键点击边缘展开”。
        /// </summary>
        internal void SetUndockShortcutOnly(bool enabled)
        {
            if (CurrentSetting == null) return;
            if (CurrentSetting.UndockShortcutOnly == enabled) return;
            CurrentSetting.UndockShortcutOnly = enabled;
            TriggerAutoSave();
        }
        #endregion

        /// <summary>
        /// Check whether MainWindow should dock based on various mouse, keyboard and window conditions.
        /// Should be used with DockToSide(false) as when changePos is true, additional conditions will cause LastDockStatus update to be ignored.
        /// </summary>
        private bool ShouldDock()
        {
#if DEBUG
            Debug.Print(
                $@"Snapped: {LastDockedTo != DockStatus.None}; " +
                $@"NoInteraction: {!RTB_Main.IsKeyboardFocusWithin && !Win_Main.IsMouseOver && !Win_Main.IsStylusOver}; " +
                $@"NotResizing: {!IsResizing}; " +
                $@"NoChildWin: {
                    (App.FormatWindow == null || App.FormatWindow.MainWin != this || App.FormatWindow.Opacity == 0) &&
                    (App.SearchWindow == null || App.SearchWindow.MainWin != this || App.SearchWindow.Opacity == 0) &&
                    (App.OptionsWindow == null || App.OptionsWindow.MainWin != this || App.OptionsWindow.Opacity == 0)
                }"
            );
#endif
            if (CurrentSetting.AutoDock &&
                LastDockedTo != DockStatus.None &&
                !RTB_Main.IsKeyboardFocusWithin && !IsAnyFreeCanvasEditorFocused() && !Win_Main.IsMouseOver && !Win_Main.IsStylusOver &&
                !IsResizing &&
                (App.FormatWindow == null || App.FormatWindow.MainWin != this || App.FormatWindow.Opacity == 0) &&
                (App.SearchWindow == null || App.SearchWindow.MainWin != this || App.SearchWindow.Opacity == 0) &&
                (App.OptionsWindow == null || App.OptionsWindow.MainWin != this || App.OptionsWindow.Opacity == 0))
                return true;
            return false;
        }

        private void Win_Main_MouseEnter(object sender, MouseEventArgs e)
        {
            if (!CurrentSetting.AutoDock || !DockedTo.Docked()) return;
            // 开启后，停靠状态不再响应鼠标悬停，只能通过停靠展开快捷键或左键单击停靠边缘展开
            if (CurrentSetting.UndockShortcutOnly) return;

            if (CurrentSetting.UndockDelay > 0) {
                if (UndockTimer != null && UndockTimer.IsEnabled) return;
                UndockTimer = new DispatcherTimer() { Interval = TimeSpan.FromMilliseconds(CurrentSetting.UndockDelay) };
                UndockTimer.Tick += (s1, e1) => {
                    Debug.Print("UndockTimer tick.");
                    UndockTimer.Stop();
                    UndockTimer = null;
                    if (IsMouseOver || IsStylusOver) UnDock();
                };
                UndockTimer.Start();
            }
            else {
                UnDock();
            }
        }

        private void Rec_BG_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            Rec_BG.ReleaseMouseCapture();
            if (SuppressDockOnClickRelease) {
                SuppressDockOnClickRelease = false;
                return;
            }
            if (CurrentSetting.AutoDock) DockToSide(true);
        }

        //private void Win_Main_MouseLeave(object sender, MouseEventArgs e)
        //{
        //    if (ShouldDock()) DockToSide();
        //}

        //private void RTB_Main_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        //{
        //    if (ShouldDock()) DockToSide();
        //}
        #endregion

        #region RichTextBox Events
        private void RTB_Main_CanCopy(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = !RTB_Main.Selection.IsEmpty;
            e.Handled = true;
        }

        private void RTB_Main_Copy(object sender, ExecutedRoutedEventArgs e)
        {
            e.Handled = true;
            if (RTB_Main.Selection.IsEmpty) return;
            string text = FormulaCodec.StripAllHidden(RTB_Main.Selection.Text);
            try {
                Clipboard.SetText(text);
            }
            catch (System.Runtime.InteropServices.COMException) {
                // clipboard is temporarily locked by another process; ignore
            }
        }

        private void RTB_Main_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (RTB_Main.IsFocused) {
                ScheduleSave();
                TB_Status.Visibility = Visibility.Hidden;
                //rate lines typed in the note text recalculate every formula below automatically
                FormulaManager.Recalculate(this);
            }
        }

        private void RTB_Main_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (ProtectFormulaCellEditing(e)) return;
            if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control)
                App.FormatWindow.ToggleStrike(null, null);
            else if (e.Key == Key.V && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
                App.FormatWindow.PasteAsText(null, null);
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                ToggleSearchPanel();
            else if (e.Key == Key.H && Keyboard.Modifiers == ModifierKeys.Control)
                App.FormatWindow.ToggleHighlight(null, null);
        }

        private void Win_Main_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) {
                e.Handled = true;
                ToggleSearchPanel();
            }
        }

        private void Win_Main_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && !e.Handled) {
                DockAllExpandedNotes();
            }
        }

        /// <summary>
        /// 画布右上角内嵌搜索框：Ctrl+F 打开/关闭，所有模式共用。
        /// </summary>
        internal void ToggleSearchPanel()
        {
            if (Pnl_Search == null || TB_SearchBox == null) return;
            if (Pnl_Search.Visibility == Visibility.Visible) {
                Pnl_Search.Visibility = Visibility.Collapsed;
                UpdateSearchHighlights(false);
                return;
            }
            if (App.FormatWindow != null && App.FormatWindow.MainWin == this && App.FormatWindow.Opacity == 1)
                App.FormatWindow.FadeOut();
            Pnl_Search.Visibility = Visibility.Visible;
            TB_SearchBox.Focus();
            TB_SearchBox.SelectAll();
            UpdateSearchHighlights(true);
        }

        private void TB_SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (Pnl_Search != null && Pnl_Search.Visibility == Visibility.Visible)
                UpdateSearchHighlights(true);
        }

        private void Btn_SearchClose_Click(object sender, RoutedEventArgs e)
        {
            if (Pnl_Search != null) Pnl_Search.Visibility = Visibility.Collapsed;
            UpdateSearchHighlights(false);
        }

        private void UpdateSearchHighlights(bool scrollFirst)
        {
            if (TB_SearchBox == null || Pnl_Search == null) return;
            string term = TB_SearchBox.Text ?? "";
            bool active = Pnl_Search.Visibility == Visibility.Visible && term.Trim().Length > 0;
            bool freeMode = IsFreeCanvasModeActive();
            if (freeMode) {
                NoteSearch.Clear(RTB_Main);
                List<RichTextBox> editors = GetFreeCanvasEditors();
                foreach (RichTextBox ed in editors) {
                    if (active) NoteSearch.SetTerm(ed, term, scrollFirst);
                    else NoteSearch.Clear(ed);
                }
            }
            else {
                if (freeCanvasController != null) {
                    foreach (RichTextBox ed in freeCanvasController.GetEditors()) NoteSearch.Clear(ed);
                }
                if (active) NoteSearch.SetTerm(RTB_Main, term, scrollFirst);
                else NoteSearch.Clear(RTB_Main);
            }
        }

        internal void OpenFormulaEditor()
        {
            if (!IsExcelRateEnabled) return;
            if (App.FormatWindow != null && App.FormatWindow.Opacity == 1) App.FormatWindow.FadeOut();
            Run hitRun;
            int hitIndex;
            string hitFormula;
            TextPointer check = RTB_Main.Selection.IsEmpty ? RTB_Main.CaretPosition : RTB_Main.Selection.Start;
            if (FormulaManager.FindFormulaCellAtPosition(check, out hitRun, out hitIndex, out hitFormula)) {
                BeginInlineFormula(hitRun, hitIndex, null, null, null);
                return;
            }
            if (!RTB_Main.Selection.IsEmpty) {
                string selected = RTB_Main.Selection.Text;
                string trimmed = selected == null ? "" : selected.Trim();
                if (FormulaManager.IsPlainNumberText(trimmed)) {
                    BeginInlineFormula(null, -1, new TextRange(RTB_Main.Selection.Start, RTB_Main.Selection.End), trimmed, trimmed);
                    return;
                }
            }
            else {
                TextPointer numStart;
                TextPointer numEnd;
                string numText;
                if (FormulaManager.TryGetNumberAtPosition(check, out numStart, out numEnd, out numText)) {
                    BeginInlineFormula(null, -1, new TextRange(numStart, numEnd), numText, numText);
                    return;
                }
            }
            BeginInlineFormula(null, -1, null, null, null);
        }

        internal void AddPartition()
        {
            PartitionManager.AddPartition(RTB_Main);
            double targetWidth = Width + 220;
            double maxWidth = SystemParameters.WorkArea.Width;
            if (targetWidth < maxWidth) Width = targetWidth;
            RTB_Main.Focus();
            TriggerAutoSave();
        }

        internal bool ClosePartition()
        {
            if (!PartitionManager.ClosePartition(RTB_Main)) return false;
            RTB_Main.Focus();
            TriggerAutoSave();
            return true;
        }

        internal bool AdjustPartitionWidth(int direction)
        {
            if (!PartitionManager.AdjustWidth(RTB_Main, direction)) return false;
            RTB_Main.Focus();
            TriggerAutoSave();
            return true;
        }

        private void OpenFormulaAtPosition(TextPointer pos)
        {
            if (!IsExcelRateEnabled) return;
            if (App.FormatWindow != null && App.FormatWindow.Opacity == 1) App.FormatWindow.FadeOut();
            // 优先使用当前选中的内容（选中的数字或公式格子）
            if (!RTB_Main.Selection.IsEmpty) {
                Run selRun;
                int selIndex;
                string selFormula;
                if (FormulaManager.FindFormulaCellAtPosition(RTB_Main.Selection.Start, out selRun, out selIndex, out selFormula)) {
                    BeginInlineFormula(selRun, selIndex, null, null, null);
                    return;
                }
                TextPointer selNumStart;
                TextPointer selNumEnd;
                string selNumText;
                if (FormulaManager.TryGetNumberAtPosition(RTB_Main.Selection.Start, out selNumStart, out selNumEnd, out selNumText)) {
                    BeginInlineFormula(null, -1, new TextRange(selNumStart, selNumEnd), selNumText, selNumText);
                    return;
                }
            }
            if (pos != null) {
                Run hitRun;
                int hitIndex;
                string hitFormula;
                if (FormulaManager.FindFormulaCellAtPosition(pos, out hitRun, out hitIndex, out hitFormula)) {
                    BeginInlineFormula(hitRun, hitIndex, null, null, null);
                    return;
                }
                TextPointer numStart;
                TextPointer numEnd;
                string numText;
                if (FormulaManager.TryGetNumberAtPosition(pos, out numStart, out numEnd, out numText)) {
                    BeginInlineFormula(null, -1, new TextRange(numStart, numEnd), numText, numText);
                    return;
                }
            }
            if (pos != null) RTB_Main.CaretPosition = pos;
            OpenFormulaEditor();
        }

        private static string StrRes(string key)
        {
            ResourceDictionary res = App.Res;
            if (res != null) {
                object o = res[key];
                string s = o as string;
                if (s != null) return s;
            }
            return key;
        }

        /// <summary>Open the inline formula bar docked at the bottom of this note (no popup window).</summary>
        internal void BeginInlineFormula(Run run, int cellIndex, TextRange lineTarget, string lineAmount, string lineExpected)
        {
            if (!IsExcelRateEnabled) return;
            if (Pnl_Formula == null || TB_InlineFormula == null) return;
            FormulaManager.CloseFormulaWindow();
            inlineTargetRun = run;
            inlineTargetCellIndex = cellIndex;
            inlineLineTarget = lineTarget;
            inlineLineAmount = lineAmount;
            inlineLineExpectedText = lineExpected;
            inlineTargetAddress = null;
            if (run != null && cellIndex >= 0)
                inlineTargetAddress = FormulaManager.GetCellAddress(this, run, cellIndex);
            else if (lineTarget != null)
                inlineTargetAddress = FormulaManager.GetCellAddressAtPosition(this, lineTarget.Start);
            TB_InlineCell.Text = inlineTargetAddress == null ? "" : StrRes("label_formula_cell") + " " + inlineTargetAddress;
            string prefilled = "";
            if (run != null && cellIndex >= 0) {
                List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(run.Text ?? "");
                if (cellIndex < cells.Count) prefilled = cells[cellIndex].Formula;
            }
            else if (lineTarget != null) {
                prefilled = BuildDefaultLineFormula(lineAmount);
            }
            inlineLoading = true;
            TB_InlineFormula.Text = prefilled;
            inlineLoading = false;
            Pnl_Formula.Visibility = Visibility.Visible;
            TB_InlineFormula.Focus();
            TB_InlineFormula.CaretIndex = (TB_InlineFormula.Text ?? "").Length;
            TB_InlineFormula.SelectionLength = 0;
            UpdateInlinePreview();
        }

        private string BuildDefaultLineFormula(string amount)
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string n in FormulaCodec.GetTextVariableNames(FormulaManager.GetNoteText(this)))
                if (seen.Add(n)) names.Add(n);
            Dictionary<string, double> extra;
            string bad;
            string editorVars = CurrentSetting == null ? null : CurrentSetting.FormulaVariables;
            if (FormulaCodec.TryParseVariables(editorVars, out extra, out bad)) {
                foreach (string n in extra.Keys)
                    if (seen.Add(n)) names.Add(n);
            }
            string amt = (amount ?? "").Trim();
            if (amt.Length == 0) amt = "0";
            var parts = new List<string> { amt };
            parts.AddRange(names);
            return string.Join("/", parts.ToArray());
        }

        /// <summary>Insert a cell address or rate variable name at the formula text caret.</summary>
        private void InsertInlineReference(string reference)
        {
            if (!IsInlineFormulaOpen || string.IsNullOrEmpty(reference)) return;
            string text = TB_InlineFormula.Text ?? "";
            int start = TB_InlineFormula.SelectionStart;
            int len = TB_InlineFormula.SelectionLength;
            if (start < 0) start = text.Length;
            if (start > text.Length) start = text.Length;
            if (len < 0 || len > text.Length - start) len = 0;
            string insert = reference;
            if (start > 0 && IsReferenceWordChar(text[start - 1]) && IsReferenceWordChar(reference[0]))
                insert = " " + reference;
            TB_InlineFormula.Text = text.Remove(start, len).Insert(start, insert);
            TB_InlineFormula.CaretIndex = start + insert.Length;
            TB_InlineFormula.SelectionLength = 0;
            TB_InlineFormula.Focus();
            UpdateInlinePreview();
        }

        private static bool IsReferenceWordChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_';
        }

        private string ResolveInlineReferenceAt(TextPointer pos)
        {
            if (pos == null) return null;
            string rateName;
            if (FormulaManager.TryGetRateNameAtPosition(pos, out rateName) && !string.IsNullOrEmpty(rateName))
                return rateName;
            return FormulaManager.GetCellAddressAtPosition(this, pos);
        }

        private void TB_InlineFormula_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (inlineLoading) return;
            UpdateInlinePreview();
        }

        private void TB_InlineFormula_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) {
                e.Handled = true;
                ApplyInlineFormula();
            }
            else if (e.Key == Key.Escape) {
                e.Handled = true;
                EndInlineFormula();
                RTB_Main.Focus();
            }
        }

        private void Btn_InlineOk_Click(object sender, RoutedEventArgs e)
        {
            ApplyInlineFormula();
        }

        private void Btn_InlineCancel_Click(object sender, RoutedEventArgs e)
        {
            EndInlineFormula();
            RTB_Main.Focus();
        }

        private void EndInlineFormula()
        {
            if (Pnl_Formula != null) Pnl_Formula.Visibility = Visibility.Collapsed;
            inlineTargetRun = null;
            inlineTargetCellIndex = -1;
            inlineLineTarget = null;
            inlineLineAmount = null;
            inlineLineExpectedText = null;
            inlineTargetAddress = null;
            inlineLoading = true;
            if (TB_InlineFormula != null) TB_InlineFormula.Text = "";
            inlineLoading = false;
            if (TB_InlineInfo != null) TB_InlineInfo.Text = StrRes("hint_inline_formula");
        }

        private void UpdateInlinePreview()
        {
            if (TB_InlineInfo == null || TB_InlineFormula == null) return;
            string formula = TB_InlineFormula.Text == null ? "" : TB_InlineFormula.Text.Trim();
            if (formula.StartsWith("=", StringComparison.Ordinal)) formula = formula.Substring(1).Trim();
            if (formula.Length == 0) {
                TB_InlineInfo.Text = StrRes("hint_inline_formula");
                TB_InlineInfo.Foreground = SystemColors.GrayTextBrush;
                return;
            }
            string currentAddress = ResolveInlineTargetAddress();
            if (currentAddress != null && FormulaManager.FormulaReferencesAddress(formula, currentAddress)) {
                TB_InlineInfo.Text = string.Format(StrRes("status_formula_error"), "#CIRC!");
                TB_InlineInfo.Foreground = FormulaManager.ErrorBrush;
                return;
            }
            Dictionary<string, double> vars = FormulaManager.GetVariables(this);
            double value;
            string error;
            if (FormulaEngine.TryEvaluate(formula, vars, out value, out error)) {
                TB_InlineInfo.Text = StrRes("label_formula_result") + " " + FormulaEngine.FormatNumber(value);
                TB_InlineInfo.Foreground = FormulaManager.FormulaBrush;
            }
            else {
                TB_InlineInfo.Text = string.Format(StrRes("status_formula_error"), error);
                TB_InlineInfo.Foreground = FormulaManager.ErrorBrush;
            }
        }

        private string ResolveInlineTargetAddress()
        {
            string address = inlineTargetAddress;
            if (inlineTargetRun != null && inlineTargetCellIndex >= 0) {
                string now = FormulaManager.GetCellAddress(this, inlineTargetRun, inlineTargetCellIndex);
                if (now != null) address = now;
            }
            else if (inlineLineTarget != null) {
                string now = FormulaManager.GetCellAddressAtPosition(this, inlineLineTarget.Start);
                if (now != null) address = now;
            }
            return address;
        }

        private void ShowInlineError(string code)
        {
            string error = code ?? "#ERROR";
            if (TB_InlineInfo != null) {
                TB_InlineInfo.Text = string.Format(StrRes("status_formula_error"), error);
                TB_InlineInfo.Foreground = FormulaManager.ErrorBrush;
            }
        }

        private void ApplyInlineFormula()
        {
            if (!IsExcelRateEnabled) { EndInlineFormula(); return; }
            string formula = TB_InlineFormula.Text == null ? "" : TB_InlineFormula.Text.Trim();
            if (formula.StartsWith("=", StringComparison.Ordinal)) formula = formula.Substring(1).Trim();
            if (formula.Length == 0) {
                if (TB_InlineInfo != null) {
                    TB_InlineInfo.Text = StrRes("status_formula_empty");
                    TB_InlineInfo.Foreground = FormulaManager.ErrorBrush;
                }
                return;
            }
            string targetAddress = ResolveInlineTargetAddress();
            if (targetAddress != null && FormulaManager.FormulaReferencesAddress(formula, targetAddress)) {
                ShowInlineError("#CIRC!");
                return;
            }
            FormulaManager.CloseFormulaWindow();
            if (inlineLineTarget != null) {
                Dictionary<string, double> lineVars = FormulaManager.GetVariables(this);
                string lineError;
                if (!FormulaManager.TryApplyLineFormula(inlineLineTarget, inlineLineExpectedText, formula, lineVars, out lineError, this)) {
                    ShowInlineError(lineError);
                    return;
                }
                FormulaManager.Recalculate(this);
                TriggerAutoSave();
                EndInlineFormula();
                RTB_Main.Focus();
                return;
            }
            Dictionary<string, double> vars = FormulaManager.GetVariables(this);
            string error;
            bool ok;
            if (inlineTargetRun != null) ok = FormulaManager.TryUpdate(inlineTargetRun, inlineTargetCellIndex, formula, vars, out error, this);
            else ok = FormulaManager.TryInsert(this, formula, vars, out error);
            if (!ok) {
                ShowInlineError(error);
                return;
            }
            FormulaManager.Recalculate(this);
            TriggerAutoSave();
            EndInlineFormula();
            RTB_Main.Focus();
        }

        internal void TriggerAutoSave()
        {
            ScheduleSave();
        }

        private void ScheduleSave()
        {
            CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(SaveCountDownCancel.Token);
            lock (saveDebounceLock) {
                if (SaveCountDownCancel.IsCancellationRequested) {
                    cts.Dispose();
                    return;
                }
                if (saveDebounceCts != null) {
                    saveDebounceCts.Cancel();
                    saveDebounceCts.Dispose();
                }
                saveDebounceCts = cts;
                SaveNoteTask = DebouncedSaveAsync(cts.Token);
            }
        }

        private async Task DebouncedSaveAsync(CancellationToken token)
        {
            try {
                await Task.Delay(SaveCountDownValue, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) {
                return;
            }
            if (token.IsCancellationRequested) return;
            await Dispatcher.InvokeAsync(() => SaveNote(this));
        }

        /// <summary>Drop any in-progress formula edits (used when the Excel/rate module is switched off).</summary>
        internal void CancelFormulaEditing()
        {
            EndInlineFormula();
            FormulaManager.CloseFormulaWindow();
        }

        /// <summary>Refresh UI dependent on the Excel/rate module switch.</summary>
        internal void RefreshModuleState()
        {
            UpdateTrayRateNoticeMenu();
        }

        private void HandleMouseDoubleClick(TextPointer pos)
        {
            if (pos == null) return;
            if (!IsExcelRateEnabled) {
                SelectSpaceDelimited(pos);
                return;
            }
            if (!CurrentSetting.DoubleClickEdit) {
                SelectSpaceDelimited(pos);
                return;
            }
            if (App.FormatWindow != null && App.FormatWindow.Opacity == 1) App.FormatWindow.FadeOut();
            Run run;
            int cellIndex;
            string formula;
            if (FormulaManager.FindFormulaCellAtPosition(pos, out run, out cellIndex, out formula)) {
                BeginInlineFormula(run, cellIndex, null, null, null);
                return;
            }
            TextPointer start;
            TextPointer end;
            string amount;
            string resultText;
            if (FormulaManager.TryGetUsdtValueAtPosition(pos, out start, out end, out amount, out resultText)) {
                BeginInlineFormula(null, -1, new TextRange(start, end), amount, resultText);
                return;
            }
            if (FormulaManager.TryGetNumberAtPosition(pos, out start, out end, out resultText)) {
                BeginInlineFormula(null, -1, new TextRange(start, end), resultText, resultText);
                return;
            }
            // not a number: select the whitespace-delimited chunk instead of a single word
            SelectSpaceDelimited(pos);
        }

        private static bool IsWhitespaceOnly(string text)
        {
            if (string.IsNullOrEmpty(text)) return true;
            for (int i = 0; i < text.Length; i++)
                if (!char.IsWhiteSpace(text[i])) return false;
            return true;
        }

        /// <summary>
        /// Select everything between two whitespace boundaries around the given pointer.
        /// Works on the paragraph's visible text instead of walking TextPointer character by character,
        /// which is slow when formula cells (with plenty of zero-width encoding) are around.
        /// </summary>
        private void SelectSpaceDelimited(TextPointer pos)
        {
            if (pos == null) return;
            // Fast path: the common case is a chunk fully contained in the clicked Run; avoid
            // building a paragraph-wide TextRange and scanning the whole paragraph on every click.
            if (TrySelectSpaceDelimitedInRun(pos)) return;
            Paragraph paragraph = pos.Paragraph;
            if (paragraph == null) {
                RTB_Main.Selection.Select(pos, pos);
                return;
            }
            string raw;
            int rawOffset;
            try {
                raw = new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text ?? "";
                rawOffset = new TextRange(paragraph.ContentStart, pos).Text.Length;
            }
            catch (ArgumentException) {
                RTB_Main.Selection.Select(pos, pos);
                return;
            }
            if (rawOffset < 0) rawOffset = 0;
            if (rawOffset > raw.Length) rawOffset = raw.Length;
            List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(raw);
            string visible = FormulaCodec.StripHidden(raw);
            int visOffset = RawToVisibleOffset(cells, rawOffset, visible.Length);
            int vStart = visOffset;
            while (vStart > 0 && !char.IsWhiteSpace(visible[vStart - 1])) vStart--;
            int vEnd = visOffset;
            while (vEnd < visible.Length && !char.IsWhiteSpace(visible[vEnd])) vEnd++;
            int rStart = VisibleToRawOffset(cells, vStart, raw.Length);
            int rEnd = VisibleToRawOffset(cells, vEnd, raw.Length);
            TextPointer start = GetParagraphPointerAtRawOffset(paragraph, rStart);
            TextPointer end = GetParagraphPointerAtRawOffset(paragraph, rEnd);
            RTB_Main.Selection.Select(start ?? paragraph.ContentStart, end ?? paragraph.ContentEnd);
        }

        private bool TrySelectSpaceDelimitedInRun(TextPointer pos)
        {
            Run run = pos.Parent as Run;
            if (run == null) return false;
            string raw = run.Text ?? "";
            int rawOffset;
            try { rawOffset = new TextRange(run.ContentStart, pos).Text.Length; }
            catch (ArgumentException) { return false; }
            if (rawOffset < 0 || rawOffset > raw.Length) return false;
            List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(raw);
            string visible = FormulaCodec.StripHidden(raw);
            int visOffset = RawToVisibleOffset(cells, rawOffset, visible.Length);
            int vStart = visOffset;
            while (vStart > 0 && !char.IsWhiteSpace(visible[vStart - 1])) vStart--;
            int vEnd = visOffset;
            while (vEnd < visible.Length && !char.IsWhiteSpace(visible[vEnd])) vEnd++;
            // If the chunk reaches a Run edge it may continue in an adjacent Run; let the
            // paragraph-level path handle that rare case.
            bool leftComplete = vStart > 0 || !HasNonWhitespaceBefore(run);
            bool rightComplete = vEnd < visible.Length || !HasNonWhitespaceAfter(run);
            if (!leftComplete || !rightComplete) return false;
            int rStart = VisibleToRawOffset(cells, vStart, raw.Length);
            int rEnd = VisibleToRawOffset(cells, vEnd, raw.Length);
            TextPointer start, end;
            try {
                start = run.ContentStart.GetPositionAtOffset(rStart, LogicalDirection.Forward);
                end = run.ContentStart.GetPositionAtOffset(rEnd, LogicalDirection.Forward);
            }
            catch (ArgumentException) { return false; }
            if (start == null || end == null) return false;
            RTB_Main.Selection.Select(start, end);
            return true;
        }

        private static bool HasNonWhitespaceBefore(Run run)
        {
            InlineCollection siblings = run.SiblingInlines;
            if (siblings == null) return true;
            Inline previous = null;
            foreach (Inline inline in siblings) {
                if (ReferenceEquals(inline, run)) break;
                previous = inline;
            }
            if (previous == null) return false;
            Run prevRun = previous as Run;
            if (prevRun == null) return true;
            string text = FormulaCodec.StripHidden(prevRun.Text ?? "");
            return text.Length > 0 && !char.IsWhiteSpace(text[text.Length - 1]);
        }

        private static bool HasNonWhitespaceAfter(Run run)
        {
            InlineCollection siblings = run.SiblingInlines;
            if (siblings == null) return true;
            bool found = false;
            Inline next = null;
            foreach (Inline inline in siblings) {
                if (found) { next = inline; break; }
                if (ReferenceEquals(inline, run)) found = true;
            }
            if (!found) return true;
            if (next == null) return false;
            Run nextRun = next as Run;
            if (nextRun == null) return true;
            string text = FormulaCodec.StripHidden(nextRun.Text ?? "");
            return text.Length > 0 && !char.IsWhiteSpace(text[0]);
        }

        // paragraph.ContentStart.GetPositionAtOffset counts inline element boundaries as symbols,
        // so it drifts by one per Run. Walk the inline tree and use each Run's own ContentStart instead.
        private static TextPointer GetParagraphPointerAtRawOffset(Paragraph paragraph, int rawOffset)
        {
            if (paragraph == null) return null;
            int remaining = Math.Max(0, rawOffset);
            TextPointer pointer = FindPointerInInlineCollection(paragraph.Inlines, ref remaining);
            if (pointer != null) return pointer;
            return remaining == 0 ? paragraph.ContentStart : paragraph.ContentEnd;
        }

        private static TextPointer FindPointerInInlineCollection(InlineCollection inlines, ref int remaining)
        {
            if (inlines == null) return null;
            foreach (Inline inline in inlines) {
                Run run = inline as Run;
                if (run != null) {
                    string text = run.Text ?? "";
                    if (remaining <= text.Length)
                        return run.ContentStart.GetPositionAtOffset(remaining, LogicalDirection.Forward);
                    remaining -= text.Length;
                    continue;
                }
                Span span = inline as Span;
                if (span != null) {
                    TextPointer nested = FindPointerInInlineCollection(span.Inlines, ref remaining);
                    if (nested != null) return nested;
                    continue;
                }
                LineBreak lineBreak = inline as LineBreak;
                if (lineBreak != null) {
                    int length = new TextRange(lineBreak.ContentStart, lineBreak.ContentEnd).Text.Length;
                    if (length <= 0) length = 1;
                    if (remaining <= length)
                        return remaining == 0 ? lineBreak.ContentStart : lineBreak.ContentEnd;
                    remaining -= length;
                }
            }
            return null;
        }

        private static int RawToVisibleOffset(List<FormulaCodec.FormulaCell> cells, int rawOffset, int visibleLength)
        {
            return FormulaInputGuard.RawToVisibleOffset(cells, rawOffset, visibleLength);
        }

        private static int VisibleToRawOffset(List<FormulaCodec.FormulaCell> cells, int visOffset, int rawLength)
        {
            return FormulaInputGuard.VisibleToRawOffset(cells, visOffset, rawLength);
        }

        private static bool TryFindCellAtCaret(TextPointer pos, out Run run, out int offset, out FormulaCodec.FormulaCell cell)
        {
            return FormulaInputGuard.TryFindCellAtCaret(pos, out run, out offset, out cell);
        }

        private bool ProtectFormulaCellEditing(KeyEventArgs e)
        {
            bool back = e.Key == Key.Back && Keyboard.Modifiers == ModifierKeys.None;
            bool del = e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None;
            bool left = e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.None;
            bool right = e.Key == Key.Right && Keyboard.Modifiers == ModifierKeys.None;
            bool cut = e.Key == Key.X && Keyboard.Modifiers == ModifierKeys.Control;
            bool paste = e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control;
            if (!back && !del && !left && !right && !cut && !paste) return false;
            if (!RTB_Main.Selection.IsEmpty) {
                if (back || del || cut || paste) AlignSelectionAroundFormulaCells();
                return false;
            }
            TextPointer caret = RTB_Main.CaretPosition;
            TextPointer moved = null;
            if (back) moved = GetSafeEditCaret(caret, Key.Back);
            else if (del) moved = GetSafeEditCaret(caret, Key.Delete);
            else if (left) moved = GetSafeEditCaret(caret, Key.Left);
            else if (right) moved = GetSafeEditCaret(caret, Key.Right);
            if (moved == null) return false;
            try { RTB_Main.CaretPosition = moved; }
            catch (ArgumentException) { return false; }
            if (left || right) {
                e.Handled = true;
                return true;
            }
            return false;
        }

        private static TextPointer MoveToRunOffset(Run run, int offset)
        {
            return FormulaInputGuard.MoveToRunOffset(run, offset);
        }

        private static TextPointer GetSafeEditCaret(TextPointer caret, Key key)
        {
            return FormulaInputGuard.GetSafeEditCaret(caret, key);
        }

        private static TextPointer ExpandSelectionEndpoint(TextPointer pos, bool isEnd)
        {
            return FormulaInputGuard.ExpandSelectionEndpoint(pos, isEnd);
        }

        private void AlignSelectionAroundFormulaCells()
        {
            if (RTB_Main.Selection.IsEmpty) return;
            TextPointer start = RTB_Main.Selection.Start;
            TextPointer end = RTB_Main.Selection.End;
            TextPointer newStart = ExpandSelectionEndpoint(start, false);
            TextPointer newEnd = ExpandSelectionEndpoint(end, true);
            if (newStart == null && newEnd == null) return;
            try { RTB_Main.Selection.Select(newStart ?? start, newEnd ?? end); }
            catch (ArgumentException) { }
        }

        private bool fixingFormulaCaret;

        private void RTB_Main_SelectionChanged(object sender, RoutedEventArgs e)
        {
            if (fixingFormulaCaret) return;
            if (!RTB_Main.Selection.IsEmpty) return;
            Run run;
            int offset;
            FormulaCodec.FormulaCell cell;
            if (!TryFindCellAtCaret(RTB_Main.CaretPosition, out run, out offset, out cell)) return;
            if (offset > cell.DisplayEnd && offset < cell.End) {
                TextPointer np = MoveToRunOffset(run, cell.End);
                if (np == null) return;
                fixingFormulaCaret = true;
                try { RTB_Main.CaretPosition = np; }
                finally { fixingFormulaCaret = false; }
            }
        }

        private void RTB_Main_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (!RTB_Main.Selection.IsEmpty) AlignSelectionAroundFormulaCells();
        }

        private void RTB_Main_ToolTipOpening(object sender, ToolTipEventArgs e)
        {
            TextPointer pos = RTB_Main.GetPositionFromPoint(Mouse.GetPosition(RTB_Main), true);
            Run run;
            int cellIndex;
            string formula;
            if (pos != null && FormulaManager.FindFormulaCellAtPosition(pos, out run, out cellIndex, out formula)) {
                RTB_Main.ToolTip = FormulaManager.BuildToolTip(formula);
            }
            else {
                RTB_Main.ToolTip = null;
                e.Handled = true;
            }
        }

        private void RTB_Main_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            //when padding is set on list, changing font size results in incorrect bullet position.
            if (Keyboard.Modifiers == ModifierKeys.Control) {
                e.Handled = true;
                if (e.Delta > 0) //wheel up
                    App.FormatWindow.IncreaseSize(null, null);
                else
                    App.FormatWindow.DecreaseSize(null, null);
            }
        }

        private void RTB_Main_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            App.FormatWindow.UpdateTargets(this);
        }

        private void RTB_Main_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            e.Handled = true;
            //update caller
            App.FormatWindow.UpdateTargets(this);
            App.FormatWindow.FadeIn();
            if (App.FormatWindow.Opacity == 1)//refresh values manually when the window is already visible.
                App.FormatWindow.LoadValues();
        }

        private void RTB_Main_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left && e.ClickCount == 1 &&
                Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt) && !IsInlineFormulaOpen &&
                IsExcelRateEnabled) {
                TextPointer pos = RTB_Main.GetPositionFromPoint(e.GetPosition(RTB_Main), true);
                e.Handled = true;
                OpenFormulaAtPosition(pos);
                return;
            }
            if (e.ChangedButton == MouseButton.Left && App.FormatWindow?.Opacity == 1) {
                App.FormatWindow.FadeOut();
            }
            if (e.ChangedButton == MouseButton.Left && IsInlineFormulaOpen) {
                if (e.ClickCount == 1) {
                    TextPointer pos = RTB_Main.GetPositionFromPoint(e.GetPosition(RTB_Main), true);
                    string reference = ResolveInlineReferenceAt(pos);
                    if (reference != null) {
                        InsertInlineReference(reference);
                        e.Handled = true;
                    }
                }
                else {
                    e.Handled = true;
                }
            }
            else if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2) {
                // Handle double-click on the second mouse-down, before RichTextBox's built-in word
                // selection runs over the zero-width formula encoding (which made it feel sluggish).
                TextPointer pos = RTB_Main.GetPositionFromPoint(e.GetPosition(RTB_Main), true);
                if (pos != null) {
                    e.Handled = true;
                    HandleMouseDoubleClick(pos);
                }
            }
        }

        private void RTB_Main_PreviewDrag(object sender, DragEventArgs e)
        {
            e.Effects = DragDropEffects.Copy;
            UnDock();

            e.Handled = true;
        }

        private void RTB_Main_PreviewDrop(object sender, DragEventArgs e)
        {
            var paths = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (paths == null || paths.Length == 0) return;

            foreach (var path in paths) {
                BitmapSource bs;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read)) {
                    bs = GetImageSource(fs);
                }
                if (bs == null) continue;

                var ele = RTB_Main.CaretPosition.GetAdjacentElement(LogicalDirection.Forward);
                GetParent<Paragraph>(ele, true)?.Inlines.Add(new Image() {
                    Source = bs,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    HorizontalAlignment = HorizontalAlignment.Left,
                });
            }
        }
        #endregion

        #region Rect Events
        private void Rec_BG_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 开启“仅快捷键或左键点击边缘展开”时，停靠状态下鼠标左键单击停靠边缘展开（不进入拖动）
            if (e.ChangedButton == MouseButton.Left && DockedTo.Docked() &&
                CurrentSetting != null && CurrentSetting.UndockShortcutOnly) {
                e.Handled = true;
                SuppressDockOnClickRelease = true;
                UnDock();
                return;
            }
            SuppressDockOnClickRelease = false;
            Rec_BG.CaptureMouse();
            if (e.ClickCount == 2) {
                if (WindowState == WindowState.Normal)
                    WindowState = WindowState.Maximized;
                else if (WindowState == WindowState.Maximized)
                    WindowState = WindowState.Normal;
            }
            else
                MousePos = e.GetPosition(this);
        }

        private void Rec_BG_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed && MousePos != null) {
                var pos = e.GetPosition(this);
                Left += pos.X - MousePos.X;
                Top += pos.Y - MousePos.Y;
            }
        }
        #endregion

        public async Task Close(bool dontSave = false)
        {
            if (!dontSave) {
                //update window size and position
                CurrentSetting.Win_Pos = new Point(Left, Top);
                CurrentSetting.Win_Size = new Size(Width, Height);
                CurrentSetting.DockedTo = (int)LastDockedTo;

                //save per-note, app settings and contents to file
                var exMsg = SaveNote(this);
                if (exMsg != null &&
                    MsgBox(
                        body: exMsg + "\r\n" + (string)App.Res["msgbox_not_saved_confirm"],
                        button: MessageBoxButton.YesNo,
                        image: MessageBoxImage.Exclamation) != MessageBoxResult.Yes) {
                    return;
                }
            }

            //cleaning up
            UnregisterUndockShortcut();
            NoteSearch.Unregister(RTB_Main);
            if (freeCanvasController != null) {
                foreach (RichTextBox editor in freeCanvasController.GetEditors())
                    NoteSearch.Unregister(editor);
            }
            SaveCountDownCancel.Cancel();
            CurrentSetting.PropertyChanged -= CurrentSetting_PropertyChanged;
            App.MainWindows.Remove(this);
            if (App.FormatWindow != null && App.FormatWindow.MainWin == this) App.FormatWindow.UpdateTargets(null);
            RefreshExpandedDockedNoteCache();
            if (SaveNoteTask != null) await SaveNoteTask;
            base.Close();
        }

        private void Win_Main_Loaded(object sender, RoutedEventArgs e)
        {
            // Setting.Upgrade() 已移到 App.RunCheck 中、读取 Setting.NoteList 之前调用
            UpdateTrayRateNoticeMenu();

            //create tray icon so you can still use the app when notes fail to load
            if (App.TrayIcon == null) {
                using (var stream = Application.GetResourceStream(new Uri("pack://application:,,,/DesktopNote;component/Resources/stickynote.ico")).Stream) {
                    App.TrayIcon = new TaskbarIcon {
                        Icon = new System.Drawing.Icon(stream),
                        ToolTipText = nameof(DesktopNote),
                        ContextMenu = (ContextMenu)Resources["TrayMenu"],
                    };
                }

                //tray icon double click
                App.TrayIcon.TrayMouseDoubleClick += TrayIcon_TrayMouseDoubleClick;
            }
            UpdateTrayRateNoticeMenu();

            //load settings and content
            if (CurrentSetting.Flags.HasFlag(Setting.NoteFlag.Existing) && !LoadNote(this)) {
                Close(true); return;
            }

            // 同一条便签不能同时开启自由排版和 Excel 模式；旧数据以自由排版模式优先。
            if (CurrentSetting.FreeCanvasMode && CurrentSetting.ExcelRateEnabled)
                CurrentSetting.ExcelRateEnabled = false;

            //save when settings changed
            CurrentSetting.PropertyChanged += CurrentSetting_PropertyChanged;

            //apply settings
            Width = CurrentSetting.Win_Size.Width;
            Height = CurrentSetting.Win_Size.Height;
            Left = CurrentSetting.Win_Pos.X;
            Top = CurrentSetting.Win_Pos.Y;
            Topmost = CurrentSetting.AutoDock;

            LastDockedTo = (DockStatus)CurrentSetting.DockedTo;
            //DockedTo = DockStatus.None;
            RTB_Main.FontFamily = new FontFamily(CurrentSetting.Font);
            RTB_Main.Foreground = new SolidColorBrush(CurrentSetting.FontColor);
            RTB_Main.CaretBrush = new SolidColorBrush(CurrentSetting.FontColor);
            RTB_Main.Background = new SolidColorBrush(CurrentSetting.BackColor);
            Rec_BG.Fill = new SolidColorBrush(CurrentSetting.PaperColor);
            EmojiAdorner.Ensure(RTB_Main);

            if (App.FormatWindow == null) {
                App.FormatWindow = new Win_Format(this);
                ((Xceed.Wpf.Toolkit.ColorPicker)App.FormatWindow.CP_Font.Content).SelectedColor = CurrentSetting.FontColor;
                ((Xceed.Wpf.Toolkit.ColorPicker)App.FormatWindow.CP_Back.Content).SelectedColor = CurrentSetting.BackColor;

                //add fonts to menu
                foreach (var f in Fonts.SystemFontFamilies) {
                    var mi = new ComboBoxItem {
                        Content = f.Source,
                        FontFamily = f,
                        FontSize = FontSize + 4,
                        ToolTip = f.Source
                    };
                    App.FormatWindow.CB_Font.Items.Add(mi);
                    if (f.Source == CurrentSetting.Font) mi.IsSelected = true;
                }
                App.FormatWindow.CB_Font.Items.SortDescriptions.Add(new SortDescription("Content", ListSortDirection.Ascending));
            }

            //reset dependency property values saved explicitly
            //this is to reduce format inconsistency across reloads
            if (RTB_Main.Document.Blocks.Count > 0) {
                RTB_Main.FontSize = RTB_Main.Document.Blocks.FirstBlock.FontSize;
                foreach (var b in RTB_Main.Document.Blocks) {
                    //unify font for new paragraghs. otherwise wont be able to change fonts after reload.
                    //doesnt affect specifically set font sizes in Inlines & Run.
                    b.ClearValue(TextElement.FontSizeProperty);
                    b.ClearValue(TextElement.FontFamilyProperty);
                    b.ClearValue(TextElement.ForegroundProperty);
                    b.ClearValue(TextElement.BackgroundProperty);
                }

                //reset Padding on List
                foreach (var block in RTB_Main.Document.Blocks) {
                    resetPadding(block);
                }
            }

            //without the below two lines, Load actions can be undone.
            RTB_Main.IsUndoEnabled = false;
            RTB_Main.IsUndoEnabled = true;

            //trigger dock after 2s
            if (CurrentSetting.AutoDock)
                Task.Run(() => { Thread.Sleep(2000); Dispatcher.Invoke(() => DockToSide(true)); });

            //recalculate formulas using this note's own rate variables
            if (FormulaManager.Recalculate(this)) ScheduleSave();

            //add hook
            var source = PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource;
            source.AddHook(WndProc);
            RefreshUndockShortcut();

            //update stuff
            if (!Setting.NoteList.Contains(CurrentSetting.Doc_Location)) {
                Setting.NoteList.Add(CurrentSetting.Doc_Location);
                Setting.Save();
            }
            App.MainWindows.Add(this);
            RefreshExpandedDockedNoteCache();
            InitializeFreeCanvasFromSetting();
            NoteSearch.Register(RTB_Main, SearchHighlightLayer);
            UpdateSearchHighlights(false);
        }

        private void CurrentSetting_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            ScheduleSave();
            if (e.PropertyName == nameof(Setting.AutoDock)) {
                DockTimer?.Stop(); DockTimer = null;
                UndockTimer?.Stop(); UndockTimer = null;
                RefreshExpandedDockedNoteCache();
            }
        }

        private void resetPadding(TextElement ele)
        {
            switch (ele) {
                case List lst:
                    lst.ClearValue(Block.PaddingProperty);
                    foreach (var lstItem in lst.ListItems) {
                        resetPadding(lstItem);
                    }
                    break;
                case ListItem lstItem:
                    foreach (var blk in lstItem.Blocks) {
                        resetPadding(blk);
                    }
                    break;
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == SingleInstance.RegisteredWM) {
                //activate and reset dock status when a second instance is requested
                //in case of resolution changes etc that might cause the main window to be "lost".
                Activate();
                //App.CurrScrnRect = new GetCurrentMonitor().GetInfo(this);
                //BeginAnimation(DockedToProperty, null); //required to modify the DockedTo property.
                //Top = App.CurrScrnRect.Top; //in case it was docked to bottom or top.
                //lastdockstatus = DockStatus.Left;
                //DockedTo = DockStatus.Left;
                //resetting position was moved to tray menu.
                UnDock();
            }
            else if (msg == 0x231) //WM_ENTERSIZEMOVE
                IsResizing = true;
            else if (msg == 0x232) //WM_EXITSIZEMOVE
                IsResizing = false;
            else if (msg == 0x0011) //WM_QUERYENDSESSION
            {
                //系统关机/重启前同步保存并强制落盘，避免未保存或写入中断导致笔记损坏
                try { SaveNote(this); }
                catch { }
                handled = true;
                return new IntPtr(1);
            }
            else if (msg == 0x0312) //WM_HOTKEY
            {
                if (wParam.ToInt32() == UndockHotkeyId) {
                    if (DockedTo.Docked()) UnDock();
                    else TryDockBackToEdge();
                    handled = true;
                }
            }

            return IntPtr.Zero;
        }


        #region TrayIcon Events
        private void TM_Exit_Click(object sender, RoutedEventArgs e)
        {
            App.Quit();
        }

        private void TM_ResetPos_Click(object sender, RoutedEventArgs e)
        {
            App.CurrScrnRect = new GetCurrentMonitor().GetInfo(this);
            var i = 0;
            foreach (var win in App.MainWindows) {
                var delta = i * 20;
                win.BeginAnimation(LeftProperty, null); //might be required to change position.
                win.BeginAnimation(TopProperty, null);
                win.BeginAnimation(DockedToProperty, null);
                win.BeginAnimation(OpacityProperty, null);
                win.Top = App.CurrScrnRect.Top + delta;
                win.Left = App.CurrScrnRect.Left + +delta;
                win.DockedTo = DockStatus.None;
                win.LastDockedTo = DockStatus.None;
                i += 1;
            }
            RefreshExpandedDockedNoteCache();
        }

        private void TM_RateNotice_Click(object sender, RoutedEventArgs e)
        {
            global::DesktopNote.Properties.Settings.Default.RateNoticeEnabled = !global::DesktopNote.Properties.Settings.Default.RateNoticeEnabled;
            global::DesktopNote.Properties.Settings.Default.Save();
            UpdateTrayRateNoticeMenu();
        }

        private void UpdateTrayRateNoticeMenu()
        {
            bool noticesEnabled = global::DesktopNote.Properties.Settings.Default.RateNoticeEnabled;
            RateFeed.NoticesEnabled = noticesEnabled;
            if (App.TrayIcon != null && App.TrayIcon.ContextMenu != null) {
                foreach (object item in App.TrayIcon.ContextMenu.Items) {
                    MenuItem mi = item as MenuItem;
                    if (mi != null && string.Equals(mi.Tag as string, "rate_notice", StringComparison.Ordinal)) {
                        mi.Header = StrRes(noticesEnabled ? "menu_rate_notice_off" : "menu_rate_notice_on");
                        mi.IsEnabled = true;
                    }
                }
            }
        }

        private void TM_NewNote_Click(object sender, RoutedEventArgs e)
        {
            NewNote();
        }

        private void TM_OpenNote_Click(object sender, RoutedEventArgs e)
        {
            //OpenFileDialog needs at least one loaded parent window
            if (App.MainWindows.Count == 0) return;
            var visWin = App.MainWindows.Find(w => PresentationSource.FromVisual(w) != null);
            if (visWin == null) return;
            //using the last opened location
            var path = OpenFileDialog(visWin, false);
            if (path == null) return;
            OpenNote(path)?.Show();
        }

        private void TrayIcon_TrayMouseDoubleClick(object sender, RoutedEventArgs e)
        {
            foreach (var win in App.MainWindows) {
                win.Activate();
                win.UnDock();
            }
        }
        #endregion
    }
}
