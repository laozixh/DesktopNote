using System;
using System.Windows;

namespace DesktopNote
{
    /// <summary>
    /// Master switch for the Excel formulas + global currency rate module.
    /// When disabled, formula editing, recalculation, currency conversion and live rate
    /// refreshes are paused; existing encoded formula cells and cached rates are preserved.
    /// </summary>
    internal static class ExcelRateModule
    {
        internal static event Action<bool> EnabledChanged;

        internal static bool Enabled
        {
            get { return global::DesktopNote.Properties.Settings.Default.ExcelRateModuleEnabled; }
        }

        internal static void Initialize()
        {
            RateFeed.SetModuleEnabled(Enabled);
        }

        internal static void SetEnabled(bool enabled)
        {
            if (Enabled != enabled) {
                global::DesktopNote.Properties.Settings.Default.ExcelRateModuleEnabled = enabled;
                global::DesktopNote.Properties.Settings.Default.Save();
            }
            Apply(enabled);
        }

        private static void Apply(bool enabled)
        {
            RateFeed.SetModuleEnabled(enabled);
            Application app = Application.Current;
            if (app == null) {
                ApplyUi(enabled);
                return;
            }
            if (app.Dispatcher.CheckAccess()) ApplyUi(enabled);
            else app.Dispatcher.BeginInvoke(new Action(delegate { ApplyUi(enabled); }));
        }

        private static void ApplyUi(bool enabled)
        {
            if (!enabled) FormulaManager.CloseFormulaWindow();
            if (App.MainWindows != null) {
                foreach (MainWindow win in App.MainWindows.ToArray()) {
                    if (win == null) continue;
                    if (!enabled) win.CancelFormulaEditing();
                    else if (FormulaManager.Recalculate(win)) win.TriggerAutoSave();
                    win.RefreshModuleState();
                }
            }
            if (App.FormatWindow != null) App.FormatWindow.SyncModuleControls();
            Action<bool> handler = EnabledChanged;
            if (handler != null) handler(enabled);
        }
    }
}
