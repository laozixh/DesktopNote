using System;
using System.Windows;

namespace DesktopNote
{
    /// <summary>
    /// Excel 公式与汇率功能现在按便签单独启用（Setting.ExcelRateEnabled）。
    /// 每条便签可以独立选择 Excel 模式或自由排版模式，但同一条便签不能同时开启两者。
    /// 汇率数据本身由 RateFeed 全局维护和更新，供所有启用了 Excel 模式的便签共享。
    /// </summary>
    internal static class ExcelRateModule
    {
        internal static bool IsEnabledFor(MainWindow win)
        {
            return win != null && win.CurrentSetting != null && win.CurrentSetting.ExcelRateEnabled;
        }

        internal static void Initialize()
        {
            // 汇率拉取是全局共享的，不再受某一条便签的开关影响。
            RateFeed.SetModuleEnabled(true);
        }

        /// <summary>
        /// 切换指定便签的 Excel 模式。若该便签正处于自由排版模式则拒绝启用并返回 false。
        /// </summary>
        internal static bool SetEnabledFor(MainWindow win, bool enabled)
        {
            if (win == null || win.CurrentSetting == null) return false;
            if (enabled && (win.IsFreeCanvasModeActive() || win.CurrentSetting.FreeCanvasMode))
                return false;
            if (win.CurrentSetting.ExcelRateEnabled != enabled) {
                win.CurrentSetting.ExcelRateEnabled = enabled;
                win.TriggerAutoSave();
            }
            Application app = Application.Current;
            if (app == null) {
                ApplyUi(win, enabled);
                return true;
            }
            if (app.Dispatcher.CheckAccess()) ApplyUi(win, enabled);
            else app.Dispatcher.BeginInvoke(new Action(delegate { ApplyUi(win, enabled); }));
            return true;
        }

        private static void ApplyUi(MainWindow win, bool enabled)
        {
            if (win == null) return;
            if (!enabled) {
                Win_Formula formula = App.FormulaWindow;
                if (formula != null && formula.MainWin == win) FormulaManager.CloseFormulaWindow();
                win.CancelFormulaEditing();
            }
            else {
                if (FormulaManager.Recalculate(win)) win.TriggerAutoSave();
            }
            win.RefreshModuleState();
            if (App.FormatWindow != null) App.FormatWindow.SyncModuleControls();
        }
    }
}
