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
        private readonly TextRange lineTarget;
        private readonly string lineAmount;
        private readonly string lineExpectedText;
        private readonly string targetAddress;
        private readonly DispatcherTimer varsTimer;
        private bool loading;

        public Win_Formula(MainWindow mainwin, Run run, int cellIndex)
            : this(mainwin, run, cellIndex, null, null, null)
        {
        }

        public Win_Formula(MainWindow mainwin, Run run, int cellIndex, TextRange lineTarget, string lineAmount, string lineExpectedText)
        {
            InitializeComponent();
            Owner = mainwin;
            MainWin = mainwin;
            targetRun = run;
            targetCellIndex = cellIndex;
            this.lineTarget = lineTarget;
            this.lineAmount = lineAmount;
            this.lineExpectedText = lineExpectedText;
            App.FormulaWindow = this;
            if (run != null && cellIndex >= 0 && mainwin != null)
                targetAddress = FormulaManager.GetCellAddress(mainwin, run, cellIndex);
            else if (lineTarget != null && mainwin != null)
                targetAddress = FormulaManager.GetCellAddressAtPosition(mainwin, lineTarget.Start);
            TB_CellInfo.Text = targetAddress == null ? "" : Str("label_formula_cell") + " " + targetAddress;

            loading = true;
            TB_Variables.Text = mainwin.CurrentSetting.FormulaVariables;
            if (run != null) {
                List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(run.Text);
                if (cellIndex >= 0 && cellIndex < cells.Count)
                    TB_Formula.Text = cells[cellIndex].Formula;
            }
            if (lineTarget != null) {
                BuildTemplates();
                if (CB_Template.Items.Count > 0) {
                    CB_Template.SelectedIndex = 0;
                    string first = CB_Template.Items[0] as string;
                    if (first != null) TB_Formula.Text = first;
                }
            }
            else {
                LBL_Template.Visibility = Visibility.Collapsed;
                CC_Template.Visibility = Visibility.Collapsed;
            }
            BuildReferenceItems();
            loading = false;

            Btn_Insert.Content = (run != null || lineTarget != null) ? Str("button_formula_update") : Str("button_formula_insert");

            varsTimer = new DispatcherTimer();
            varsTimer.Interval = TimeSpan.FromMilliseconds(800);
            varsTimer.Tick += VarsTimer_Tick;
        }

        private void BuildTemplates()
        {
            var vars = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string n in FormulaCodec.GetTextVariableNames(FormulaManager.GetNoteText(MainWin)))
                if (seen.Add(n)) vars.Add(n);
            Dictionary<string, double> extra;
            string bad;
            if (FormulaCodec.TryParseVariables(TB_Variables.Text, out extra, out bad)) {
                foreach (string n in extra.Keys)
                    if (seen.Add(n)) vars.Add(n);
            }
            string amount = (lineAmount ?? "").Trim();
            if (amount.Length == 0) amount = "0";
            int count = vars.Count;
            if (count <= 4) {
                for (int mask = (1 << count) - 1; mask >= 0; mask--) {
                    var parts = new List<string> { amount };
                    for (int i = 0; i < count; i++)
                        if ((mask & (1 << i)) != 0) parts.Add(vars[i]);
                    CB_Template.Items.Add(string.Join("/", parts));
                }
            }
            else {
                var all = new List<string> { amount };
                all.AddRange(vars);
                CB_Template.Items.Add(string.Join("/", all));
                foreach (string v in vars) CB_Template.Items.Add(amount + "/" + v);
                CB_Template.Items.Add(amount);
            }
        }

        private void CB_Template_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (loading) return;
            string f = CB_Template.SelectedItem as string;
            if (f != null) TB_Formula.Text = f;
        }

        private void BuildReferenceItems()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, double> vars;
            string bad;
            if (FormulaCodec.TryParseVariables(TB_Variables.Text, out vars, out bad)) {
                foreach (KeyValuePair<string, double> kv in vars) {
                    if (!seen.Add(kv.Key)) continue;
                    CB_Refs.Items.Add(kv.Key + " = " + FormulaEngine.FormatNumber(kv.Value));
                }
            }
            string noteText = FormulaManager.GetNoteText(MainWin);
            Dictionary<string, double> noteVars = FormulaCodec.ParseTextVariables(noteText);
            foreach (string name in FormulaCodec.GetTextVariableNames(noteText)) {
                if (!seen.Add(name)) continue;
                double d;
                if (noteVars.TryGetValue(name, out d))
                    CB_Refs.Items.Add(name + " = " + FormulaEngine.FormatNumber(d));
            }
            foreach (FormulaManager.CellToken token in FormulaManager.GetCellTokens(MainWin)) {
                if (targetAddress != null && string.Equals(token.Address, targetAddress, StringComparison.OrdinalIgnoreCase)) continue;
                string valueText = token.HasValue ? FormulaEngine.FormatNumber(token.Value) : token.Text;
                CB_Refs.Items.Add(token.Address + " = " + valueText);
            }
        }

        private void CB_Refs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (loading) return;
            string item = CB_Refs.SelectedItem as string;
            if (item == null) return;
            int sp = item.IndexOf(' ');
            string id = sp > 0 ? item.Substring(0, sp) : item;
            int start = TB_Formula.SelectionStart;
            int len = TB_Formula.SelectionLength;
            string text = TB_Formula.Text ?? "";
            string insert = id;
            if (start > 0 && start <= text.Length &&
                (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_') &&
                id.Length > 0 && (char.IsLetterOrDigit(id[0]) || id[0] == '_'))
                insert = " " + id;
            TB_Formula.Text = text.Remove(start, len).Insert(start, insert);
            TB_Formula.CaretIndex = start + insert.Length;
            TB_Formula.SelectionLength = 0;
            TB_Formula.Focus();
            loading = true;
            CB_Refs.SelectedIndex = -1;
            loading = false;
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
            if (CB_Template != null && CB_Template.SelectedItem != null) {
                string sel = CB_Template.SelectedItem as string;
                if (sel != null && sel != TB_Formula.Text) {
                    loading = true;
                    CB_Template.SelectedIndex = -1;
                    loading = false;
                }
            }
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
            var mergedVars = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            RateFeed.AddToVariables(mergedVars);
            foreach (KeyValuePair<string, double> kv in vars) mergedVars[kv.Key] = kv.Value;
            vars = mergedVars;
            Dictionary<string, double> noteVars = FormulaCodec.ParseTextVariables(FormulaManager.GetNoteText(MainWin));
            foreach (KeyValuePair<string, double> kv in noteVars) vars[kv.Key] = kv.Value;
            Dictionary<string, double> cellVars = FormulaManager.GetCellVariables(MainWin);
            foreach (KeyValuePair<string, double> kv in cellVars) vars[kv.Key] = kv.Value;
            if (targetAddress != null && FormulaManager.FormulaReferencesAddress(formula, targetAddress)) {
                TB_Result.Text = "#CIRC!";
                TB_Result.Foreground = FormulaManager.ErrorBrush;
                SetStatus(string.Format(Str("status_formula_error"), "#CIRC!"));
                return;
            }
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

        private bool ApplyVariables(bool showResult, bool recalc = true)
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
            if (recalc) FormulaManager.Recalculate(MainWin);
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
            if (targetAddress != null && FormulaManager.FormulaReferencesAddress(formula, targetAddress)) {
                SetStatus(string.Format(Str("status_formula_error"), "#CIRC!"));
                return;
            }
            if (lineTarget != null) {
                if (!ApplyVariables(false, false)) return;
                Dictionary<string, double> lineVars = FormulaManager.GetVariables(MainWin);
                string lineError;
                if (!FormulaManager.TryApplyLineFormula(lineTarget, lineExpectedText, formula, lineVars, out lineError, MainWin)) {
                    SetStatus(string.Format(Str("status_formula_error"), lineError));
                    return;
                }
                FormulaManager.Recalculate(MainWin);
                MainWin.TriggerAutoSave();
                Close();
                MainWin.RTB_Main.Focus();
                return;
            }
            if (!ApplyVariables(false)) return;
            Dictionary<string, double> vars = FormulaManager.GetVariables(MainWin);
            string error;
            bool ok;
            if (targetRun != null) ok = FormulaManager.TryUpdate(targetRun, targetCellIndex, formula, vars, out error, MainWin);
            else ok = FormulaManager.TryInsert(MainWin, formula, vars, out error);
            if (!ok) {
                SetStatus(string.Format(Str("status_formula_error"), error));
                return;
            }
            FormulaManager.Recalculate(MainWin);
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
