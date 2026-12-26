using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;

namespace DesktopNote
{
    public partial class Win_Formula : RoundedWindow
    {
        public readonly MainWindow MainWin;
        private readonly Run targetRun;
        private readonly int targetCellIndex;
        private readonly DispatcherTimer varsTimer;
        private bool loading;

        public Win_Formula(MainWindow mainwin, Run run, int cellIndex)
        {
            InitializeComponent();
            Owner = mainwin;
            MainWin = mainwin;
            targetRun = run;
            targetCellIndex = cellIndex;
            App.FormulaWindow = this;

            loading = true;
            TB_Variables.Text = mainwin.CurrentSetting.FormulaVariables;
            if (run != null) {
                List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(run.Text);
                if (cellIndex >= 0 && cellIndex < cells.Count)
                    TB_Formula.Text = cells[cellIndex].Formula;
            }
            loading = false;

            Btn_Insert.Content = run != null ? Str("button_formula_update") : Str("button_formula_insert");

            varsTimer = new DispatcherTimer();
            varsTimer.Interval = TimeSpan.FromMilliseconds(800);
            varsTimer.Tick += VarsTimer_Tick;
        }

        private static string Str(string key)
        {
            ResourceDictionary res = App.Res;
            if (res != null) {
                object o = res[key];
                string s = o as string;
                if (s != null) return s;
            }
            return key;
        }

        protected override void OnClosed(EventArgs e)
        {
            varsTimer.Stop();
            base.OnClosed(e);
            if (App.FormulaWindow == this) App.FormulaWindow = null;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            TB_Formula.Focus();
            TB_Formula.SelectAll();
            UpdatePreview();
        }

        private void TB_Formula_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (loading) return;
            UpdatePreview();
        }

        private void TB_Variables_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (loading) return;
            UpdatePreview();
            varsTimer.Stop();
            varsTimer.Start();
        }

        private void VarsTimer_Tick(object sender, EventArgs e)
        {
            varsTimer.Stop();
            if (IsLoaded) ApplyVariables(false);
        }

        private void UpdatePreview()
        {
            if (TB_Formula == null || TB_Result == null) return;
            string formula = TB_Formula.Text.Trim();
            if (formula.Length == 0) {
                TB_Result.Text = "";
                SetStatus("");
                return;
            }
            Dictionary<string, double> vars;
            string badLine;
            if (!FormulaCodec.TryParseVariables(TB_Variables.Text, out vars, out badLine)) {
                TB_Result.Text = "";
                SetStatus(string.Format(Str("status_formula_var_invalid"), badLine));
                return;
            }
            Dictionary<string, double> noteVars = FormulaCodec.ParseTextVariables(FormulaManager.GetNoteText(MainWin));
            foreach (KeyValuePair<string, double> kv in noteVars) vars[kv.Key] = kv.Value;
            double value;
            string error;
            if (FormulaEngine.TryEvaluate(formula, vars, out value, out error)) {
                TB_Result.Text = FormulaEngine.FormatNumber(value);
                TB_Result.Foreground = FormulaManager.FormulaBrush;
                SetStatus("");
            }
            else {
                TB_Result.Text = error;
                TB_Result.Foreground = FormulaManager.ErrorBrush;
                SetStatus(string.Format(Str("status_formula_error"), error));
            }
        }

        private bool ApplyVariables(bool showResult)
        {
            Dictionary<string, double> vars;
            string badLine;
            if (!FormulaCodec.TryParseVariables(TB_Variables.Text, out vars, out badLine)) {
                SetStatus(string.Format(Str("status_formula_var_invalid"), badLine));
                return false;
            }
            string normalized = TB_Variables.Text.Replace("\r\n", "\n").Replace('\r', '\n');
            if (MainWin.CurrentSetting.FormulaVariables != normalized)
                MainWin.CurrentSetting.FormulaVariables = normalized;
            FormulaManager.Recalculate(MainWin);
            MainWin.TriggerAutoSave();
            UpdatePreview();
            if (showResult) SetStatus(Str("status_formula_recalculated"));
            return true;
        }

        private void Btn_ApplyVars_Click(object sender, RoutedEventArgs e)
        {
            ApplyVariables(true);
        }

        private void Btn_Insert_Click(object sender, RoutedEventArgs e)
        {
            string formula = TB_Formula.Text.Trim();
            if (formula.Length == 0) {
                SetStatus(Str("status_formula_empty"));
                return;
            }
            if (!ApplyVariables(false)) return;
            Dictionary<string, double> vars = FormulaManager.GetVariables(MainWin);
            string error;
            bool ok;
            if (targetRun != null) ok = FormulaManager.TryUpdate(targetRun, targetCellIndex, formula, vars, out error);
            else ok = FormulaManager.TryInsert(MainWin, formula, vars, out error);
            if (!ok) {
                SetStatus(string.Format(Str("status_formula_error"), error));
                return;
            }
            MainWin.TriggerAutoSave();
            Close();
            MainWin.RTB_Main.Focus();
        }

        private void Btn_Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void SetStatus(string text)
        {
            TB_Status.Text = text ?? "";
        }
    }
}
