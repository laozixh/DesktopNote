using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace DesktopNote
{
    /// <summary>
    /// Finds formula cells in a note, inserts/updates formulas and recalculates every formula
    /// of a single note from that note's own rate variables.
    /// </summary>
    internal static class FormulaManager
    {
        internal static readonly Brush FormulaBrush = MakeBrush("#FF1E6FD9");
        internal static readonly Brush ErrorBrush = MakeBrush("#FFD93025");

        private static Brush MakeBrush(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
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

        internal static string BuildToolTip(string formula)
        {
            return Str("formula_tooltip_prefix") + formula;
        }

        internal static Dictionary<string, double> GetVariables(MainWindow win)
        {
            string settingVars = (win != null && win.CurrentSetting != null) ? win.CurrentSetting.FormulaVariables : null;
            return CombineVariables(GetNoteText(win), settingVars);
        }

        /// <summary>
        /// Variables defined in the note text (NAME=value lines) win over the optional
        /// extra variables saved for the note in the formula window.
        /// </summary>
        internal static Dictionary<string, double> CombineVariables(string noteText, string settingVariables)
        {
            var vars = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, double> fromSettings;
            string bad;
            if (FormulaCodec.TryParseVariables(settingVariables, out fromSettings, out bad)) {
                foreach (KeyValuePair<string, double> kv in fromSettings) vars[kv.Key] = kv.Value;
            }
            Dictionary<string, double> fromText = FormulaCodec.ParseTextVariables(noteText);
            foreach (KeyValuePair<string, double> kv in fromText) vars[kv.Key] = kv.Value;
            return vars;
        }

        internal static string GetNoteText(MainWindow win)
        {
            if (win == null || win.RTB_Main == null || win.RTB_Main.Document == null) return "";
            var range = new TextRange(win.RTB_Main.Document.ContentStart, win.RTB_Main.Document.ContentEnd);
            return range.Text;
        }

        internal static void OpenFormulaWindow(MainWindow win, Run run, int cellIndex)
        {
            if (win == null) return;
            if (run == null && win.RTB_Main != null) {
                string ignored;
                if (!FindFormulaCellAtPosition(win.RTB_Main.CaretPosition, out run, out cellIndex, out ignored)) {
                    run = null;
                    cellIndex = -1;
                    if (!FindFormulaCellAtPosition(win.RTB_Main.Selection.Start, out run, out cellIndex, out ignored)) {
                        run = null;
                        cellIndex = -1;
                    }
                }
            }
            CloseFormulaWindow();
            var window = new Win_Formula(win, run, cellIndex);
            App.FormulaWindow = window;
            window.FadeIn();
        }

        private static void CloseFormulaWindow()
        {
            if (App.FormulaWindow != null) {
                Win_Formula old = App.FormulaWindow;
                App.FormulaWindow = null;
                old.CloseBehavior = RoundedWindow.CloseBehaviors.Close;
                old.Close();
            }
        }

        /// <summary>
        /// Open the formula editor for a single usdt-line value (start..end is the result number
        /// in the note). The edited number becomes a formula cell using its own formula, so it
        /// no longer shares the default "amount / all rates" rule.
        /// </summary>
        internal static void OpenLineFormulaWindow(MainWindow win, TextPointer start, TextPointer end, string amount, string resultText)
        {
            if (win == null || start == null || end == null) return;
            CloseFormulaWindow();
            var range = new TextRange(start, end);
            var window = new Win_Formula(win, null, -1, range, amount, resultText);
            App.FormulaWindow = window;
            window.FadeIn();
        }

        /// <summary>
        /// Find the result number of a "amount usdt result" line under a text pointer.
        /// Only plain (non formula-cell) numbers are returned.
        /// </summary>
        internal static bool TryGetUsdtValueAtPosition(TextPointer pos, out TextPointer start, out TextPointer end, out string amount, out string resultText)
        {
            start = null;
            end = null;
            amount = null;
            resultText = null;
            if (pos == null) return false;
            Paragraph p = pos.Paragraph;
            if (p == null) return false;
            string plain = new TextRange(p.ContentStart, p.ContentEnd).Text;
            List<Run> runs = new List<Run>();
            CollectInlines(p.Inlines, runs);
            var sb = new StringBuilder();
            foreach (Run r in runs) sb.Append(r.Text);
            if (!string.Equals(sb.ToString(), plain, StringComparison.Ordinal)) return false;
            int clickOffset;
            try {
                clickOffset = new TextRange(p.ContentStart, pos).Text.Length;
            }
            catch (ArgumentException) {
                return false;
            }
            MatchCollection matches = UsdtAutoRegex.Matches(plain);
            foreach (Match m in matches) {
                Group g = m.Groups["result"];
                if (clickOffset < g.Index || clickOffset > g.Index + g.Length) continue;
                int runStart = 0;
                foreach (Run run in runs) {
                    string t = run.Text;
                    int runEnd = runStart + t.Length;
                    if (g.Index >= runStart && g.Index + g.Length <= runEnd) {
                        TextPointer s = run.ContentStart.GetPositionAtOffset(g.Index - runStart);
                        TextPointer e = run.ContentStart.GetPositionAtOffset(g.Index - runStart + g.Length);
                        if (s == null || e == null) return false;
                        start = s;
                        end = e;
                        amount = m.Groups["amount"].Value.Replace(",", "");
                        resultText = g.Value;
                        return true;
                    }
                    runStart = runEnd;
                }
                return false;
            }
            return false;
        }

        internal static bool IsPlainNumberText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return Regex.IsMatch(text, @"^\d[\d,]*(?:\.\d+)?$", RegexOptions.CultureInvariant);
        }

        /// <summary>
        /// Replace the result number of a usdt line with a formula cell carrying its own formula.
        /// </summary>
        internal static bool TryApplyLineFormula(TextRange target, string expectedText, string formula, IDictionary<string, double> variables, out string error)
        {
            error = null;
            if (target == null) { error = "#REF!"; return false; }
            string current;
            try {
                current = target.Text;
            }
            catch (Exception) {
                error = "#REF!";
                return false;
            }
            if (!IsPlainNumberText(current)) { error = "#REF!"; return false; }
            double value;
            if (!FormulaEngine.TryEvaluate(formula, variables, out value, out error)) return false;
            string clean = formula.Trim();
            string cellText = FormulaCodec.EncodeCell(clean, FormulaEngine.FormatNumber(value));
            try {
                target.Text = cellText;
                target.ApplyPropertyValue(TextElement.ForegroundProperty, FormulaBrush);
            }
            catch (Exception) {
                error = "#REF!";
                return false;
            }
            return true;
        }

        /// <summary>
        /// Replace the current selection with a formula cell (visible result + hidden formula).
        /// </summary>
        internal static bool TryInsert(MainWindow win, string formula, IDictionary<string, double> variables, out string error)
        {
            error = null;
            if (win == null || win.RTB_Main == null) { error = "#REF!"; return false; }
            double value;
            if (!FormulaEngine.TryEvaluate(formula, variables, out value, out error)) return false;
            string clean = formula.Trim();
            string cellText = FormulaCodec.EncodeCell(clean, FormulaEngine.FormatNumber(value));
            RichTextBox rtb = win.RTB_Main;
            rtb.Selection.Text = cellText;
            rtb.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, FormulaBrush);
            TextPointer end = rtb.Selection.End;
            rtb.Selection.Select(end, end);
            return true;
        }

        /// <summary>
        /// Rewrite an existing formula cell with a new formula and recalculate the whole Run.
        /// </summary>
        internal static bool TryUpdate(Run run, int cellIndex, string formula, IDictionary<string, double> variables, out string error)
        {
            error = null;
            if (run == null || cellIndex < 0) { error = "#REF!"; return false; }
            List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(run.Text);
            if (cellIndex >= cells.Count) { error = "#REF!"; return false; }
            double value;
            if (!FormulaEngine.TryEvaluate(formula, variables, out value, out error)) return false;
            string clean = formula.Trim();
            run.Text = RebuildRunText(run.Text, cells, cellIndex, clean, variables, true);
            run.Foreground = FormulaBrush;
            return true;
        }

        /// <summary>
        /// Recalculate every formula cell of one note using that note's rate variables.
        /// Returns true when any displayed text changed.
        /// </summary>
        private static bool recalculating;

        internal static bool Recalculate(MainWindow win)
        {
            if (recalculating) return false;
            if (win == null || win.RTB_Main == null || win.RTB_Main.Document == null) return false;
            recalculating = true;
            try {
                Dictionary<string, double> vars = GetVariables(win);
                Dictionary<string, double> noteVars = FormulaCodec.ParseTextVariables(GetNoteText(win));
                bool changed = false;
                if (noteVars.Count > 0)
                    changed |= ApplyUsdtToParagraphs(win.RTB_Main.Document, noteVars);
                List<Run> runs = CollectRuns(win.RTB_Main.Document);
                foreach (Run run in runs) {
                    string text = run.Text;
                    string updated = text;
                    List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(text);
                    if (cells.Count > 0) {
                        updated = RebuildRunText(text, cells, -1, null, vars, true);
                        if (!Equals(run.Foreground, FormulaBrush)) run.Foreground = FormulaBrush;
                    }
                    if (noteVars.Count > 0)
                        updated = ApplyUsdtAuto(updated, noteVars);
                    if (!string.Equals(text, updated, StringComparison.Ordinal)) {
                        run.Text = updated;
                        changed = true;
                    }
                }
                return changed;
            }
            finally {
                recalculating = false;
            }
        }

        /// <summary>
        /// Handles a price line whose number is split across several Runs inside one
        /// Paragraph (e.g. the result typed while some formatting differs): rewrite
        /// the paragraph as plain text so the cross-Run pattern can be recalculated.
        /// Paragraphs containing formula cells are left untouched here.
        /// </summary>
        private static bool ApplyUsdtToParagraphs(FlowDocument doc, IDictionary<string, double> noteVars)
        {
            bool changed = false;
            List<Paragraph> paragraphs = CollectParagraphs(doc);
            foreach (Paragraph p in paragraphs) {
                var runs = new List<Run>();
                CollectInlines(p.Inlines, runs);
                if (runs.Count < 2) continue;
                bool hasMark = false;
                foreach (Run r in runs) {
                    if (r.Text.IndexOf(FormulaCodec.Mark) >= 0) { hasMark = true; break; }
                }
                if (hasMark) continue;
                string plain = new TextRange(p.ContentStart, p.ContentEnd).Text;
                if (plain.IndexOf("usdt", StringComparison.OrdinalIgnoreCase) < 0) continue;
                string updated = ApplyUsdtAuto(plain, noteVars);
                if (string.Equals(plain, updated, StringComparison.Ordinal)) continue;
                new TextRange(p.ContentStart, p.ContentEnd).Text = updated;
                changed = true;
            }
            return changed;
        }

        private static List<Paragraph> CollectParagraphs(FlowDocument doc)
        {
            var result = new List<Paragraph>();
            CollectBlocks(doc.Blocks, result);
            return result;
        }

        private static void CollectBlocks(BlockCollection blocks, List<Paragraph> paragraphs)
        {
            foreach (Block block in blocks) {
                Paragraph p = block as Paragraph;
                if (p != null) { paragraphs.Add(p); continue; }
                List list = block as List;
                if (list != null) {
                    foreach (ListItem item in list.ListItems) CollectBlocks(item.Blocks, paragraphs);
                    continue;
                }
                Section section = block as Section;
                if (section != null) CollectBlocks(section.Blocks, paragraphs);
            }
        }

        private static readonly Regex UsdtAutoRegex = new Regex(
            @"(?<amount>\d[\d,]*(?:\.\d+)?)\s*usdt\s+(?<result>\d[\d,]*(?:\.\d+)?)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>
        /// Lines like "121500 usdt 82": the result after "usdt" becomes the amount
        /// before it divided by every rate variable typed directly in the note text.
        /// This lets daily rate edits update the plain numbers written in the note.
        /// </summary>
        internal static string ApplyUsdtAuto(string text, IDictionary<string, double> noteVariables)
        {
            if (string.IsNullOrEmpty(text) || noteVariables == null || noteVariables.Count == 0) return text;
            if (text.IndexOf("usdt", StringComparison.OrdinalIgnoreCase) < 0) return text;
            return UsdtAutoRegex.Replace(text, delegate(Match m) {
                double amount;
                string amountText = m.Groups["amount"].Value.Replace(",", "");
                if (!double.TryParse(amountText, NumberStyles.Float, CultureInfo.InvariantCulture, out amount))
                    return m.Value;
                double v = amount;
                foreach (double rate in noteVariables.Values) {
                    if (rate == 0) return m.Value;
                    v /= rate;
                }
                if (double.IsNaN(v) || double.IsInfinity(v)) return m.Value;
                v = Math.Round(v, 2, MidpointRounding.AwayFromZero);
                string head = m.Value.Substring(0, m.Groups["result"].Index - m.Index);
                return head + FormulaEngine.FormatNumber(v);
            });
        }

        internal static string RebuildRunText(string text, List<FormulaCodec.FormulaCell> cells,
            int overrideIndex, string overrideFormula, IDictionary<string, double> variables, bool varsValid)
        {
            var sb = new StringBuilder();
            int cursor = 0;
            for (int i = 0; i < cells.Count; i++) {
                FormulaCodec.FormulaCell cell = cells[i];
                if (cell.Open > cursor) sb.Append(text, cursor, cell.Open - cursor);
                string formula = (i == overrideIndex && overrideFormula != null) ? overrideFormula : cell.Formula;
                string display;
                if (!varsValid) {
                    display = "#VALUE!";
                }
                else {
                    double value;
                    string error;
                    if (FormulaEngine.TryEvaluate(formula, variables, out value, out error))
                        display = FormulaEngine.FormatNumber(value);
                    else
                        display = error;
                }
                sb.Append(FormulaCodec.EncodeCell(formula, display));
                cursor = cell.End;
            }
            if (cursor < text.Length) sb.Append(text, cursor, text.Length - cursor);
            return sb.ToString();
        }

        /// <summary>
        /// Find the formula cell under a text pointer (click / caret).
        /// Returns the Run and the cell's ordinal inside that Run.
        /// </summary>
        internal static bool FindFormulaCellAtPosition(TextPointer pos, out Run run, out int cellIndex, out string formula)
        {
            run = null;
            cellIndex = -1;
            formula = null;
            if (pos == null) return false;
            var candidates = new List<Run>(2);
            Run parentRun = pos.Parent as Run;
            if (parentRun != null) {
                candidates.Add(parentRun);
            }
            else {
                Run back = pos.GetAdjacentElement(LogicalDirection.Backward) as Run;
                if (back != null) candidates.Add(back);
                Run fwd = pos.GetAdjacentElement(LogicalDirection.Forward) as Run;
                if (fwd != null && fwd != back) candidates.Add(fwd);
            }
            foreach (Run cand in candidates) {
                List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(cand.Text);
                if (cells.Count == 0) continue;
                int offset;
                try {
                    offset = cand.ContentStart.GetOffsetToPosition(pos);
                }
                catch (ArgumentException) {
                    continue;
                }
                for (int i = 0; i < cells.Count; i++) {
                    if (offset >= cells[i].Open && offset <= cells[i].End) {
                        run = cand;
                        cellIndex = i;
                        formula = cells[i].Formula;
                        return true;
                    }
                }
            }
            return false;
        }

        internal static List<Run> CollectRuns(FlowDocument doc)
        {
            var runs = new List<Run>();
            CollectBlocks(doc.Blocks, runs);
            return runs;
        }

        private static void CollectBlocks(BlockCollection blocks, List<Run> runs)
        {
            foreach (Block block in blocks) {
                Paragraph p = block as Paragraph;
                if (p != null) {
                    CollectInlines(p.Inlines, runs);
                    continue;
                }
                List list = block as List;
                if (list != null) {
                    foreach (ListItem item in list.ListItems) CollectBlocks(item.Blocks, runs);
                    continue;
                }
                Section section = block as Section;
                if (section != null) CollectBlocks(section.Blocks, runs);
            }
        }

        private static void CollectInlines(InlineCollection inlines, List<Run> runs)
        {
            foreach (Inline inline in inlines) {
                Run run = inline as Run;
                if (run != null) {
                    runs.Add(run);
                    continue;
                }
                Span span = inline as Span;
                if (span != null) CollectInlines(span.Inlines, runs);
            }
        }
    }
}
