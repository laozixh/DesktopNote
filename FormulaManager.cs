using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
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
    /// of a single note from that note's own rate variables and from other values in the note.
    /// Every numeric token in a paragraph is addressable like a spreadsheet cell:
    /// paragraph number is the row, numeric order inside the paragraph is the column (A, B, C...).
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

        /// <summary>A number (plain text or formula cell) addressable as a spreadsheet cell.</summary>
        internal sealed class CellToken
        {
            internal int Row;
            internal int Column;
            internal string Address;
            internal int VisibleStart;    // offset in paragraph visible text
            internal int VisibleEnd;
            internal int RunVisibleStart; // offset in Run visible text
            internal int RunVisibleEnd;
            internal string Text;
            internal Run Run;
            internal int CellIndex = -1;  // >= 0 when this token is a formula cell
            internal double Value;
            internal bool HasValue;
        }

        private sealed class RunCellInfo
        {
            internal Run Run;
            internal int CellIndex;
            internal FormulaCodec.FormulaCell Cell;
            internal CellToken Token;
        }

        private sealed class TextEdit
        {
            internal Run Run;
            internal int ActualStart;
            internal int ActualEnd;
            internal string NewText;
        }

        private sealed class SnapshotToken
        {
            internal string Address;
            internal bool IsFormula;
            internal string Formula;
            internal string Text;
        }

        private sealed class SnapshotHolder
        {
            internal List<SnapshotToken> Tokens;
        }

        private static readonly ConditionalWeakTable<MainWindow, SnapshotHolder> snapshots =
            new ConditionalWeakTable<MainWindow, SnapshotHolder>();

        internal static Dictionary<string, double> GetRateVariables(MainWindow win)
        {
            string settingVars = (win != null && win.CurrentSetting != null) ? win.CurrentSetting.FormulaVariables : null;
            return CombineVariables(GetNoteText(win), settingVars);
        }

        /// <summary>Rate variables plus every numeric value in the note as spreadsheet cell addresses.</summary>
        internal static Dictionary<string, double> GetVariables(MainWindow win)
        {
            Dictionary<string, double> vars = GetRateVariables(win);
            Dictionary<string, double> cells = GetCellVariables(win);
            foreach (KeyValuePair<string, double> kv in cells) vars[kv.Key] = kv.Value;
            return vars;
        }

        /// <summary>Variables used by the formula editor preview: editor rates + note rates + note cells.</summary>
        internal static Dictionary<string, double> GetEditorVariables(MainWindow win, string editorVariables)
        {
            var vars = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            RateFeed.AddToVariables(vars);
            Dictionary<string, double> fromEditor;
            string bad;
            if (FormulaCodec.TryParseVariables(editorVariables, out fromEditor, out bad)) {
                foreach (KeyValuePair<string, double> kv in fromEditor) vars[kv.Key] = kv.Value;
            }
            foreach (KeyValuePair<string, double> kv in FormulaCodec.ParseTextVariables(GetNoteText(win)))
                vars[kv.Key] = kv.Value;
            foreach (KeyValuePair<string, double> kv in GetCellVariables(win)) vars[kv.Key] = kv.Value;
            return vars;
        }

        /// <summary>
        /// Variables defined in the note text (NAME=value lines) win over the optional
        /// extra variables saved for the note in the formula window.
        /// </summary>
        internal static Dictionary<string, double> CombineVariables(string noteText, string settingVariables)
        {
            var vars = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            RateFeed.AddToVariables(vars);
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

        #region Cell model

        /// <summary>
        /// Walk a paragraph and assign Excel-style addresses to every number.
        /// A formula cell counts as one number even when it currently displays an error.
        /// </summary>
        private static string BuildParagraphModel(Paragraph p, int row, List<CellToken> tokens, List<RunCellInfo> runCells)
        {
            var runs = new List<Run>();
            CollectInlines(p.Inlines, runs);
            var sb = new StringBuilder();
            var paraTokens = new List<CellToken>();
            foreach (Run run in runs) {
                string raw = run.Text ?? "";
                List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(raw);
                int rawCursor = 0;
                int visCursor = 0;
                for (int ci = 0; ci < cells.Count; ci++) {
                    FormulaCodec.FormulaCell cell = cells[ci];
                    string seg = raw.Substring(rawCursor, cell.Open - rawCursor);
                    AddPlainTokens(seg, row, run, paraTokens, sb.Length, visCursor);
                    sb.Append(seg);
                    visCursor += seg.Length;

                    var tok = new CellToken();
                    tok.Row = row;
                    tok.Run = run;
                    tok.CellIndex = ci;
                    tok.Text = cell.Display;
                    tok.VisibleStart = sb.Length;
                    tok.VisibleEnd = sb.Length + cell.Display.Length;
                    tok.RunVisibleStart = visCursor;
                    tok.RunVisibleEnd = visCursor + cell.Display.Length;
                    double value;
                    if (FormulaCodec.TryParseNumber(cell.Display, out value)) {
                        tok.Value = value;
                        tok.HasValue = true;
                    }
                    sb.Append(cell.Display);
                    visCursor += cell.Display.Length;
                    paraTokens.Add(tok);

                    var rc = new RunCellInfo();
                    rc.Run = run;
                    rc.CellIndex = ci;
                    rc.Cell = cell;
                    rc.Token = tok;
                    runCells.Add(rc);

                    rawCursor = cell.End;
                }
                string tail = raw.Substring(rawCursor);
                AddPlainTokens(tail, row, run, paraTokens, sb.Length, visCursor);
                sb.Append(tail);
            }
            int col = 1;
            foreach (CellToken t in paraTokens) {
                t.Column = col++;
                t.Address = FormulaCodec.MakeAddress(t.Row, t.Column);
                tokens.Add(t);
            }
            return sb.ToString();
        }

        private static void AddPlainTokens(string seg, int row, Run run, List<CellToken> outTokens, int paraVisBase, int runVisBase)
        {
            if (string.IsNullOrEmpty(seg)) return;
            foreach (Match m in FormulaCodec.NumberRegex.Matches(seg)) {
                var t = new CellToken();
                t.Row = row;
                t.Run = run;
                t.CellIndex = -1;
                t.Text = m.Value;
                t.VisibleStart = paraVisBase + m.Index;
                t.VisibleEnd = paraVisBase + m.Index + m.Length;
                t.RunVisibleStart = runVisBase + m.Index;
                t.RunVisibleEnd = runVisBase + m.Index + m.Length;
                double v;
                if (FormulaCodec.TryParseNumber(m.Value, out v)) {
                    t.Value = v;
                    t.HasValue = true;
                }
                outTokens.Add(t);
            }
        }

        private static void BuildDocumentModel(FlowDocument doc, out List<CellToken> tokens,
            out Dictionary<string, CellToken> byAddress, out List<RunCellInfo> runCells)
        {
            tokens = new List<CellToken>();
            runCells = new List<RunCellInfo>();
            List<Paragraph> paragraphs = CollectParagraphs(doc);
            for (int i = 0; i < paragraphs.Count; i++)
                BuildParagraphModel(paragraphs[i], i + 1, tokens, runCells);
            byAddress = new Dictionary<string, CellToken>(StringComparer.OrdinalIgnoreCase);
            foreach (CellToken t in tokens)
                if (t.Address != null) byAddress[t.Address] = t;
        }

        internal static Dictionary<string, double> GetCellVariables(MainWindow win)
        {
            var vars = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (win == null || win.RTB_Main == null || win.RTB_Main.Document == null) return vars;
            List<CellToken> tokens;
            Dictionary<string, CellToken> byAddress;
            List<RunCellInfo> runCells;
            BuildDocumentModel(win.RTB_Main.Document, out tokens, out byAddress, out runCells);
            foreach (CellToken t in tokens)
                if (t.HasValue) vars[t.Address] = t.Value;
            return vars;
        }

        internal static List<CellToken> GetCellTokens(MainWindow win)
        {
            var list = new List<CellToken>();
            if (win == null || win.RTB_Main == null || win.RTB_Main.Document == null) return list;
            List<CellToken> tokens;
            Dictionary<string, CellToken> byAddress;
            List<RunCellInfo> runCells;
            BuildDocumentModel(win.RTB_Main.Document, out tokens, out byAddress, out runCells);
            return tokens;
        }

        internal static string GetCellAddress(MainWindow win, Run run, int cellIndex)
        {
            if (win == null || run == null || win.RTB_Main == null || win.RTB_Main.Document == null) return null;
            List<CellToken> tokens;
            Dictionary<string, CellToken> byAddress;
            List<RunCellInfo> runCells;
            BuildDocumentModel(win.RTB_Main.Document, out tokens, out byAddress, out runCells);
            foreach (CellToken t in tokens)
                if (t.Run == run && t.CellIndex == cellIndex) return t.Address;
            return null;
        }

        internal static string GetCellAddressAtPosition(MainWindow win, TextPointer pos)
        {
            if (win == null || pos == null || win.RTB_Main == null || win.RTB_Main.Document == null) return null;
            Paragraph p = pos.Paragraph;
            if (p == null) return null;
            List<Paragraph> paragraphs = CollectParagraphs(win.RTB_Main.Document);
            int row = -1;
            for (int i = 0; i < paragraphs.Count; i++) {
                if (paragraphs[i] == p) { row = i + 1; break; }
            }
            if (row < 0) return null;
            int offset;
            try {
                offset = FormulaCodec.StripHidden(new TextRange(p.ContentStart, pos).Text).Length;
            }
            catch (ArgumentException) { return null; }
            var tokens = new List<CellToken>();
            var runCells = new List<RunCellInfo>();
            BuildParagraphModel(p, row, tokens, runCells);
            foreach (CellToken t in tokens)
                if (offset >= t.VisibleStart && offset <= t.VisibleEnd) return t.Address;
            return null;
        }

        /// <summary>If a text pointer is inside a NAME=value rate definition, return its variable name.</summary>
        internal static bool TryGetRateNameAtPosition(TextPointer pos, out string name)
        {
            name = null;
            if (pos == null) return false;
            Paragraph p = pos.Paragraph;
            if (p == null) return false;
            string visible;
            int offset;
            try {
                visible = FormulaCodec.StripHidden(new TextRange(p.ContentStart, p.ContentEnd).Text);
                offset = FormulaCodec.StripHidden(new TextRange(p.ContentStart, pos).Text).Length;
            }
            catch (ArgumentException) { return false; }
            return FormulaCodec.TryFindVariableNameAt(visible, offset, out name);
        }

        /// <summary>Find a plain (non formula-cell) number under a text pointer.</summary>
        internal static bool TryGetNumberAtPosition(TextPointer pos, out TextPointer start, out TextPointer end, out string numberText)
        {
            start = null;
            end = null;
            numberText = null;
            if (pos == null) return false;
            Paragraph p = pos.Paragraph;
            if (p == null) return false;
            int offset;
            try {
                offset = FormulaCodec.StripHidden(new TextRange(p.ContentStart, pos).Text).Length;
            }
            catch (ArgumentException) { return false; }
            var tokens = new List<CellToken>();
            var runCells = new List<RunCellInfo>();
            BuildParagraphModel(p, 1, tokens, runCells);
            foreach (CellToken t in tokens) {
                if (t.CellIndex >= 0) continue;
                if (offset < t.VisibleStart || offset > t.VisibleEnd) continue;
                if (t.Run == null) return false;
                int actualStart, actualEnd;
                if (!MapVisibleRangeToActual(t.Run.Text, t.RunVisibleStart, t.RunVisibleEnd, out actualStart, out actualEnd)) return false;
                TextPointer s = t.Run.ContentStart.GetPositionAtOffset(actualStart);
                TextPointer e = t.Run.ContentStart.GetPositionAtOffset(actualEnd);
                if (s == null || e == null) return false;
                start = s;
                end = e;
                numberText = t.Text;
                return true;
            }
            return false;
        }

        /// <summary>Map a visible range inside one Run back to indexes in the raw Run text.</summary>
        private static bool MapVisibleRangeToActual(string raw, int visStart, int visEnd, out int actualStart, out int actualEnd)
        {
            actualStart = -1;
            actualEnd = -1;
            if (raw == null || visStart < 0 || visEnd < visStart) return false;
            List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(raw);
            int rawCursor = 0;
            int visCursor = 0;
            for (int i = 0; i <= cells.Count; i++) {
                int segEnd = (i < cells.Count) ? cells[i].Open : raw.Length;
                int plainLen = segEnd - rawCursor;
                int pvStart = visCursor;
                int pvEnd = visCursor + plainLen;
                if (visStart >= pvStart && visEnd <= pvEnd) {
                    actualStart = rawCursor + (visStart - pvStart);
                    actualEnd = rawCursor + (visEnd - pvStart);
                    return true;
                }
                visCursor = pvEnd;
                rawCursor = segEnd;
                if (i < cells.Count) {
                    FormulaCodec.FormulaCell cell = cells[i];
                    int cvStart = visCursor;
                    int cvEnd = visCursor + cell.Display.Length;
                    if (visStart >= cvStart && visEnd <= cvEnd) return false; // inside formula cell encoding
                    visCursor = cvEnd;
                    rawCursor = cell.End;
                }
            }
            return false;
        }

        private static CellToken FindTokenForRange(List<CellToken> tokens, int row, int visStart, int visEnd)
        {
            foreach (CellToken t in tokens) {
                if (t.Row != row) continue;
                if (t.VisibleStart == visStart && t.VisibleEnd == visEnd) return t;
            }
            foreach (CellToken t in tokens) {
                if (t.Row != row) continue;
                if (t.VisibleStart <= visStart && t.VisibleEnd >= visEnd) return t;
            }
            return null;
        }

        private static readonly Regex AddressRefRegex = new Regex(
            @"(?<![A-Za-z0-9_])[A-Za-z]{1,3}\d+(?![0-9_])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // A deleted reference is kept as "#REF!(A1)" so it can be restored automatically
        // once the original cell gets a value again.
        private static readonly Regex BrokenRefPlaceholderRegex = new Regex(
            @"#REF!\(([A-Za-z]{1,3}\d+)\)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex AddressOrBrokenRefRegex = new Regex(
            @"#REF!\([A-Za-z]{1,3}\d+\)|(?<![A-Za-z0-9_])[A-Za-z]{1,3}\d+(?![0-9_])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // Formula text with "#REF!(A1)" placeholders neutralised, for dependency/self-reference scans.
        private static string ActiveFormulaText(string formula)
        {
            if (string.IsNullOrEmpty(formula)) return "";
            return BrokenRefPlaceholderRegex.Replace(formula, "0");
        }

        internal static bool FormulaReferencesAddress(string formula, string address)
        {
            if (string.IsNullOrEmpty(formula) || string.IsNullOrEmpty(address)) return false;
            foreach (Match m in AddressRefRegex.Matches(ActiveFormulaText(formula)))
                if (string.Equals(m.Value, address, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        #endregion

        #region Formula editor entry points

        internal static void OpenFormulaWindow(MainWindow win, Run run, int cellIndex)
        {
            if (win == null) return;
            if (!ExcelRateModule.IsEnabledFor(win)) return;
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

        internal static void CloseFormulaWindow()
        {
            if (App.FormulaWindow != null) {
                Win_Formula old = App.FormulaWindow;
                App.FormulaWindow = null;
                old.CloseBehavior = RoundedWindow.CloseBehaviors.Close;
                old.Close();
            }
        }

        /// <summary>
        /// Open the formula editor for a single number (start..end is the number in the note).
        /// The edited number becomes a formula cell using its own formula, so it no longer
        /// shares the default "amount / all rates" rule.
        /// </summary>
        internal static void OpenLineFormulaWindow(MainWindow win, TextPointer start, TextPointer end, string amount, string resultText)
        {
            if (win == null || start == null || end == null) return;
            if (!ExcelRateModule.IsEnabledFor(win)) return;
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
            string plain = FormulaCodec.StripHidden(new TextRange(p.ContentStart, p.ContentEnd).Text);
            List<Run> runs = new List<Run>();
            CollectInlines(p.Inlines, runs);
            int clickOffset;
            try {
                clickOffset = FormulaCodec.StripHidden(new TextRange(p.ContentStart, pos).Text).Length;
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
                    string visible = FormulaCodec.StripHidden(run.Text);
                    int runEnd = runStart + visible.Length;
                    if (g.Index >= runStart && g.Index + g.Length <= runEnd) {
                        int actualStart, actualEnd;
                        if (!MapVisibleRangeToActual(run.Text, g.Index - runStart, g.Index - runStart + g.Length, out actualStart, out actualEnd))
                            return false;
                        TextPointer s = run.ContentStart.GetPositionAtOffset(actualStart);
                        TextPointer e = run.ContentStart.GetPositionAtOffset(actualEnd);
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
        /// Replace a number in the note with a formula cell carrying its own formula.
        /// </summary>
        internal static bool TryApplyLineFormula(TextRange target, string expectedText, string formula, IDictionary<string, double> variables, out string error, MainWindow win = null)
        {
            error = null;
            if (win != null && !ExcelRateModule.IsEnabledFor(win)) { error = "#MODULE_OFF"; return false; }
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
            if (!ExcelRateModule.IsEnabledFor(win)) { error = "#MODULE_OFF"; return false; }
            if (win == null || win.RTB_Main == null) { error = "#REF!"; return false; }
            double value;
            if (!FormulaEngine.TryEvaluate(formula, variables, out value, out error)) return false;
            string clean = formula.Trim();
            string cellText = FormulaCodec.EncodeCell(clean, FormulaEngine.FormatNumber(value));
            RichTextBox rtb = win.RTB_Main;
            rtb.Selection.Text = cellText;
            TextPointer end = rtb.Selection.End;
            rtb.Selection.Select(end, end);
            return true;
        }

        /// <summary>
        /// Rewrite an existing formula cell with a new formula and recalculate the whole Run.
        /// </summary>
        internal static bool TryUpdate(Run run, int cellIndex, string formula, IDictionary<string, double> variables, out string error, MainWindow win = null)
        {
            error = null;
            if (win != null && !ExcelRateModule.IsEnabledFor(win)) { error = "#MODULE_OFF"; return false; }
            if (run == null || cellIndex < 0) { error = "#REF!"; return false; }
            List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(run.Text);
            if (cellIndex >= cells.Count) { error = "#REF!"; return false; }
            double value;
            if (!FormulaEngine.TryEvaluate(formula, variables, out value, out error)) return false;
            string clean = formula.Trim();
            run.Text = RebuildRunText(run.Text, cells, cellIndex, clean, variables, true);
            ResetFormulaColor(run);
            return true;
        }

        #endregion

        #region Recalculation

        private static bool recalculating;

        /// <summary>
        /// Recalculate every formula cell of one note using that note's rate variables and
        /// the other numeric values of the note (cell addresses). Iterates until stable so
        /// formulas can reference each other in any order.
        /// Returns true when any displayed text changed.
        /// </summary>
        internal static bool Recalculate(MainWindow win)
        {
            if (recalculating) return false;
            if (win == null || win.RTB_Main == null || win.RTB_Main.Document == null) return false;
            if (!ExcelRateModule.IsEnabledFor(win)) return false;
            recalculating = true;
            try {
                FlowDocument doc = win.RTB_Main.Document;
                Dictionary<string, double> rateVars = GetRateVariables(win);
                Dictionary<string, double> noteVars = FormulaCodec.ParseTextVariables(GetNoteText(win));
                bool changed = false;
                if (UpgradeLegacyCellEncoding(doc)) changed = true;
                // keep formula references pointing to the same cells when text before them
                // is added or removed (cell addresses shift)
                List<CellToken> initialTokens;
                Dictionary<string, CellToken> initialByAddress;
                List<RunCellInfo> initialRunCells;
                BuildDocumentModel(doc, out initialTokens, out initialByAddress, out initialRunCells);
                HashSet<string> insertedAddresses;
                if (RemapReferences(win, initialTokens, initialRunCells, out insertedAddresses)) {
                    changed = true;
                    BuildDocumentModel(doc, out initialTokens, out initialByAddress, out initialRunCells);
                }
                if (RestoreBrokenReferences(initialTokens, initialRunCells, insertedAddresses))
                    changed = true;
                for (int pass = 0; pass < 30; pass++) {
                    bool passChanged = false;
                    List<CellToken> tokens;
                    Dictionary<string, CellToken> byAddress;
                    List<RunCellInfo> runCells;
                    BuildDocumentModel(doc, out tokens, out byAddress, out runCells);

                    if (noteVars.Count > 0 && ApplyUsdtAutoToDocument(doc, tokens, noteVars)) {
                        passChanged = true;
                        BuildDocumentModel(doc, out tokens, out byAddress, out runCells);
                    }
                    if (ApplyCurrencyAutoToDocument(doc, rateVars)) {
                        passChanged = true;
                        BuildDocumentModel(doc, out tokens, out byAddress, out runCells);
                    }
                    if (runCells.Count > 0)
                        passChanged |= EvaluateFormulaCells(tokens, byAddress, runCells, rateVars);

                    if (passChanged) changed = true;
                    else break;
                }
                List<CellToken> finalTokens;
                Dictionary<string, CellToken> finalByAddress;
                List<RunCellInfo> finalRunCells;
                BuildDocumentModel(doc, out finalTokens, out finalByAddress, out finalRunCells);
                SnapshotHolder holder = snapshots.GetOrCreateValue(win);
                holder.Tokens = MakeSnapshot(finalTokens, finalRunCells);
                return changed;
            }
            finally {
                recalculating = false;
            }
        }

        /// <summary>
        /// Rewrites formula cells saved with the old U+200B/U+200C bit encoding so they use
        /// the compact, fast-rendering encoding (dragging a selection over old cells was slow).
        /// </summary>
        private static bool UpgradeLegacyCellEncoding(FlowDocument doc)
        {
            bool changed = false;
            foreach (Run run in CollectRuns(doc)) {
                string raw = run.Text;
                List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(raw);
                if (cells.Count == 0) continue;
                var displays = new Dictionary<int, string>();
                for (int i = 0; i < cells.Count; i++) displays[i] = cells[i].Display;
                string rebuilt = RebuildRunWithDisplays(raw, cells, displays);
                if (!string.Equals(raw, rebuilt, StringComparison.Ordinal)) {
                    run.Text = rebuilt;
                    changed = true;
                }
            }
            return changed;
        }

        private static List<SnapshotToken> MakeSnapshot(List<CellToken> tokens, List<RunCellInfo> runCells)
        {
            var formulas = new Dictionary<Run, Dictionary<int, FormulaCodec.FormulaCell>>();
            foreach (RunCellInfo rc in runCells) {
                if (rc.Run == null) continue;
                Dictionary<int, FormulaCodec.FormulaCell> map;
                if (!formulas.TryGetValue(rc.Run, out map)) {
                    map = new Dictionary<int, FormulaCodec.FormulaCell>();
                    formulas[rc.Run] = map;
                }
                map[rc.CellIndex] = rc.Cell;
            }
            var list = new List<SnapshotToken>();
            foreach (CellToken t in tokens) {
                var snap = new SnapshotToken();
                snap.Address = t.Address;
                snap.IsFormula = t.CellIndex >= 0;
                snap.Text = t.Text;
                if (snap.IsFormula && t.Run != null) {
                    Dictionary<int, FormulaCodec.FormulaCell> map;
                    FormulaCodec.FormulaCell cell;
                    if (formulas.TryGetValue(t.Run, out map) && map.TryGetValue(t.CellIndex, out cell))
                        snap.Formula = cell.Formula;
                }
                list.Add(snap);
            }
            return list;
        }

        private static bool TokensMatch(SnapshotToken a, SnapshotToken b)
        {
            if (a.IsFormula != b.IsFormula) return false;
            if (a.IsFormula) return string.Equals(a.Formula ?? "", b.Formula ?? "", StringComparison.OrdinalIgnoreCase);
            return string.Equals(a.Text, b.Text, StringComparison.Ordinal);
        }

        private static string RewriteFormulaRefs(string formula, Dictionary<string, string> map, HashSet<string> removed)
        {
            if (string.IsNullOrEmpty(formula)) return formula;
            return AddressOrBrokenRefRegex.Replace(formula, delegate(Match m) {
                // keep an existing placeholder untouched (its original address is still preserved)
                if (formula[m.Index] == '#') return m.Value;
                string id = m.Value;
                if (removed.Contains(id)) return "#REF!(" + id + ")";
                string rep;
                if (map.TryGetValue(id, out rep)) return rep;
                return id;
            });
        }

        private static bool RestoreBrokenReferences(List<CellToken> tokens, List<RunCellInfo> runCells, HashSet<string> insertedAddresses)
        {
            if (insertedAddresses == null || insertedAddresses.Count == 0) return false;
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CellToken t in tokens)
                if (t.Address != null && (t.HasValue || t.CellIndex >= 0)) existing.Add(t.Address);
            if (existing.Count == 0) return false;

            var rewrites = new Dictionary<Run, Dictionary<int, string>>();
            foreach (RunCellInfo rc in runCells) {
                if (rc.Run == null || rc.CellIndex < 0) continue;
                string formula = rc.Cell.Formula ?? "";
                if (formula.IndexOf("#REF!", StringComparison.OrdinalIgnoreCase) < 0) continue;
                string ownAddress = rc.Token != null ? rc.Token.Address : null;
                string restored = BrokenRefPlaceholderRegex.Replace(formula, delegate(Match m) {
                    string addr = m.Groups[1].Value;
                    if (string.Equals(addr, ownAddress, StringComparison.OrdinalIgnoreCase)) return m.Value;
                    // 只有该地址这次被新填入/改写时才恢复；删除 A1 后其它格子前移占用的 A1 不算
                    return existing.Contains(addr) && insertedAddresses.Contains(addr) ? addr : m.Value;
                });
                if (string.Equals(restored, formula, StringComparison.Ordinal)) continue;
                Dictionary<int, string> byRun;
                if (!rewrites.TryGetValue(rc.Run, out byRun)) {
                    byRun = new Dictionary<int, string>();
                    rewrites[rc.Run] = byRun;
                }
                byRun[rc.CellIndex] = restored;
            }
            return ApplyFormulaRewrites(rewrites);
        }

        private static bool RemapReferences(MainWindow win, List<CellToken> tokens, List<RunCellInfo> runCells, out HashSet<string> insertedAddresses)
        {
            insertedAddresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            SnapshotHolder holder;
            if (!snapshots.TryGetValue(win, out holder) || holder.Tokens == null || holder.Tokens.Count == 0) return false;
            List<SnapshotToken> oldTokens = holder.Tokens;
            List<SnapshotToken> newTokens = MakeSnapshot(tokens, runCells);
            if (newTokens.Count == 0) return false;
            int n = oldTokens.Count, m = newTokens.Count;
            int[,] dp = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--) {
                for (int j = m - 1; j >= 0; j--) {
                    if (TokensMatch(oldTokens[i], newTokens[j])) dp[i, j] = dp[i + 1, j + 1] + 1;
                    else dp[i, j] = Math.Max(dp[i + 1, j], dp[i, j + 1]);
                }
            }
            var oldToNew = new int[n];
            for (int i = 0; i < n; i++) oldToNew[i] = -1;
            var matchedNew = new bool[m];
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int oi = 0, nj = 0;
            while (oi < n && nj < m) {
                if (TokensMatch(oldTokens[oi], newTokens[nj])) {
                    oldToNew[oi] = nj;
                    matchedNew[nj] = true;
                    string a = oldTokens[oi].Address, b = newTokens[nj].Address;
                    if (!string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) map[a] = b;
                    oi++; nj++;
                }
                else if (dp[oi + 1, nj] >= dp[oi, nj + 1]) oi++;
                else nj++;
            }
            // addresses that existed before and are now taken by a different (shifted) token
            // or are gone entirely. A cell edited in place keeps its own address and is not
            // treated as removed.
            var newUnmatchedAddresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int j = 0; j < m; j++)
                if (!matchedNew[j] && newTokens[j].Address != null) newUnmatchedAddresses.Add(newTokens[j].Address);
            insertedAddresses = newUnmatchedAddresses;
            var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < n; i++) {
                if (oldToNew[i] >= 0) continue;
                string a = oldTokens[i].Address;
                if (a == null) continue;
                if (!newUnmatchedAddresses.Contains(a)) removed.Add(a);
            }
            if (map.Count == 0 && removed.Count == 0) return false;

            var rewrites = new Dictionary<Run, Dictionary<int, string>>();
            for (int i = 0; i < n; i++) {
                if (oldToNew[i] < 0 || !oldTokens[i].IsFormula) continue;
                int j = oldToNew[i];
                CellToken nt = tokens[j];
                if (nt.Run == null || nt.CellIndex < 0) continue;
                string formula = oldTokens[i].Formula ?? "";
                string rewritten = RewriteFormulaRefs(formula, map, removed);
                if (string.Equals(rewritten, formula, StringComparison.Ordinal)) continue;
                Dictionary<int, string> byRun;
                if (!rewrites.TryGetValue(nt.Run, out byRun)) {
                    byRun = new Dictionary<int, string>();
                    rewrites[nt.Run] = byRun;
                }
                byRun[nt.CellIndex] = rewritten;
            }
            if (rewrites.Count == 0) return false;
            return ApplyFormulaRewrites(rewrites);
        }

        private static bool ApplyFormulaRewrites(Dictionary<Run, Dictionary<int, string>> rewrites)
        {
            if (rewrites == null || rewrites.Count == 0) return false;
            bool changed = false;
            foreach (KeyValuePair<Run, Dictionary<int, string>> kv in rewrites) {
                Run run = kv.Key;
                string raw = run.Text;
                List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(raw);
                var sb = new StringBuilder();
                int cursor = 0;
                bool any = false;
                for (int i = 0; i < cells.Count; i++) {
                    FormulaCodec.FormulaCell cell = cells[i];
                    if (cell.Open > cursor) sb.Append(raw, cursor, cell.Open - cursor);
                    string f = cell.Formula;
                    string nf;
                    if (kv.Value.TryGetValue(i, out nf) && nf != null && !string.Equals(nf, f, StringComparison.Ordinal)) {
                        f = nf;
                        any = true;
                    }
                    sb.Append(FormulaCodec.EncodeCell(f, cell.Display));
                    cursor = cell.End;
                }
                if (cursor < raw.Length) sb.Append(raw, cursor, raw.Length - cursor);
                if (any) {
                    string updated = sb.ToString();
                    if (!string.Equals(updated, raw, StringComparison.Ordinal)) {
                        run.Text = updated;
                        changed = true;
                    }
                }
            }
            return changed;
        }

        private static bool EvaluateFormulaCells(List<CellToken> tokens, Dictionary<string, CellToken> byAddress,
            List<RunCellInfo> runCells, IDictionary<string, double> rateVars)
        {
            var nodes = new Dictionary<string, RunCellInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (RunCellInfo rc in runCells) {
                if (rc.Token == null || rc.Token.Address == null) continue;
                nodes[rc.Token.Address] = rc;
            }
            var deps = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, RunCellInfo> kv in nodes) {
                var list = new List<string>();
                string formula = ActiveFormulaText(kv.Value.Cell.Formula ?? "");
                foreach (Match m in AddressRefRegex.Matches(formula)) {
                    string id = m.Value;
                    if (nodes.ContainsKey(id)) list.Add(id);
                }
                deps[kv.Key] = list;
            }
            var cyclic = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var path = new List<string>();
            foreach (string addr in nodes.Keys)
                if (!state.ContainsKey(addr) || state[addr] == 0)
                    VisitNode(addr, deps, state, path, cyclic);

            var newDisplayByRun = new Dictionary<Run, Dictionary<int, string>>();
            foreach (KeyValuePair<string, RunCellInfo> kv in nodes) {
                string addr = kv.Key;
                RunCellInfo rc = kv.Value;
                string formula = rc.Cell.Formula ?? "";
                string display;
                if (cyclic.Contains(addr)) {
                    display = "#CIRC!";
                }
                else {
                    string propagated = null;
                    foreach (Match m in AddressRefRegex.Matches(ActiveFormulaText(formula))) {
                        string id = m.Value;
                        if (string.Equals(id, addr, StringComparison.OrdinalIgnoreCase)) {
                            propagated = "#CIRC!";
                            break;
                        }
                        CellToken target;
                        if (!byAddress.TryGetValue(id, out target)) continue;
                        if (cyclic.Contains(target.Address)) {
                            propagated = "#CIRC!";
                            break;
                        }
                        if (!target.HasValue) {
                            propagated = target.Text;
                            break;
                        }
                    }
                    if (propagated != null) {
                        display = propagated;
                    }
                    else {
                        var vars = new Dictionary<string, double>(rateVars, StringComparer.OrdinalIgnoreCase);
                        vars.Remove(addr);
                        foreach (CellToken tk in tokens) {
                            if (tk.HasValue && !string.Equals(tk.Address, addr, StringComparison.OrdinalIgnoreCase))
                                vars[tk.Address] = tk.Value;
                        }
                        double value;
                        string error;
                        if (FormulaEngine.TryEvaluate(formula, vars, out value, out error))
                            display = FormulaEngine.FormatNumber(value);
                        else
                            display = error;
                    }
                }
                Dictionary<int, string> byRun;
                if (!newDisplayByRun.TryGetValue(rc.Run, out byRun)) {
                    byRun = new Dictionary<int, string>();
                    newDisplayByRun[rc.Run] = byRun;
                }
                byRun[rc.CellIndex] = display;
            }

            bool changed = false;
            foreach (KeyValuePair<Run, Dictionary<int, string>> kv in newDisplayByRun) {
                Run run = kv.Key;
                string raw = run.Text;
                List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(raw);
                string rebuilt = RebuildRunWithDisplays(raw, cells, kv.Value);
                if (UpdateRunDisplay(run, rebuilt)) changed = true;
            }
            return changed;
        }

        /// <summary>Formula results keep the same color as normal text (no blue/red text color).</summary>
        private static void ResetFormulaColor(Run run)
        {
            if (run == null) return;
            if (Equals(run.Foreground, FormulaBrush) || Equals(run.Foreground, ErrorBrush))
                run.ClearValue(TextElement.ForegroundProperty);
        }

        private static bool IsErrorDisplay(string display)
        {
            return !string.IsNullOrEmpty(display) && display.StartsWith("#", StringComparison.Ordinal);
        }

        private static bool UpdateRunDisplay(Run run, string rebuilt)
        {
            List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(rebuilt);
            bool hasError = false;
            foreach (FormulaCodec.FormulaCell c in cells) {
                if (IsErrorDisplay(c.Display)) { hasError = true; break; }
            }
            bool textChanged = !string.Equals(run.Text, rebuilt, StringComparison.Ordinal);
            if (!hasError) {
                if (textChanged) run.Text = rebuilt;
                ResetFormulaColor(run);
                return textChanged;
            }
            if (cells.Count == 1 && cells[0].Open == 0 && cells[0].End == rebuilt.Length) {
                if (textChanged) run.Text = rebuilt;
                run.Foreground = ErrorBrush;
                return textChanged;
            }
            return SplitRunForErrors(run, rebuilt, cells);
        }

        private static bool SplitRunForErrors(Run run, string rebuilt, List<FormulaCodec.FormulaCell> cells)
        {
            InlineCollection siblings = run.SiblingInlines;
            if (siblings == null) {
                if (!string.Equals(run.Text, rebuilt, StringComparison.Ordinal)) run.Text = rebuilt;
                return true;
            }
            var segments = new List<KeyValuePair<string, bool>>();
            int cursor = 0;
            foreach (FormulaCodec.FormulaCell cell in cells) {
                if (cell.Open > cursor)
                    segments.Add(new KeyValuePair<string, bool>(rebuilt.Substring(cursor, cell.Open - cursor), false));
                segments.Add(new KeyValuePair<string, bool>(rebuilt.Substring(cell.Open, cell.End - cell.Open),
                    IsErrorDisplay(cell.Display)));
                cursor = cell.End;
            }
            if (cursor < rebuilt.Length)
                segments.Add(new KeyValuePair<string, bool>(rebuilt.Substring(cursor), false));

            bool srcWasError = Equals(run.Foreground, ErrorBrush);
            var newRuns = new List<Run>();
            foreach (KeyValuePair<string, bool> seg in segments) {
                if (seg.Key.Length == 0) continue;
                Run nr = CloneRunFormat(run, seg.Key, srcWasError);
                if (seg.Value) nr.Foreground = ErrorBrush;
                newRuns.Add(nr);
            }
            foreach (Run nr in newRuns) siblings.InsertBefore(run, nr);
            siblings.Remove(run);
            return true;
        }

        private static Run CloneRunFormat(Run src, string text, bool srcWasError)
        {
            var dst = new Run(text);
            dst.FontFamily = src.FontFamily;
            dst.FontSize = src.FontSize;
            dst.FontStyle = src.FontStyle;
            dst.FontWeight = src.FontWeight;
            dst.FontStretch = src.FontStretch;
            dst.BaselineAlignment = src.BaselineAlignment;
            dst.TextDecorations = src.TextDecorations;
            dst.Background = src.Background;
            if (!srcWasError) dst.Foreground = src.Foreground;
            return dst;
        }

        private static void VisitNode(string addr, Dictionary<string, List<string>> deps,
            Dictionary<string, int> state, List<string> path, HashSet<string> cyclic)
        {
            state[addr] = 1;
            path.Add(addr);
            List<string> list;
            if (deps.TryGetValue(addr, out list)) {
                foreach (string dep in list) {
                    int st;
                    if (!state.TryGetValue(dep, out st) || st == 0) {
                        VisitNode(dep, deps, state, path, cyclic);
                    }
                    else if (st == 1) {
                        int idx = -1;
                        for (int i = 0; i < path.Count; i++) {
                            if (string.Equals(path[i], dep, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
                        }
                        if (idx >= 0)
                            for (int i = idx; i < path.Count; i++) cyclic.Add(path[i]);
                    }
                }
            }
            path.RemoveAt(path.Count - 1);
            state[addr] = 2;
        }

        private static string RebuildRunWithDisplays(string text, List<FormulaCodec.FormulaCell> cells,
            IDictionary<int, string> displays)
        {
            var sb = new StringBuilder();
            int cursor = 0;
            for (int i = 0; i < cells.Count; i++) {
                FormulaCodec.FormulaCell cell = cells[i];
                if (cell.Open > cursor) sb.Append(text, cursor, cell.Open - cursor);
                string display = cell.Display;
                if (displays != null) {
                    string d;
                    if (displays.TryGetValue(i, out d) && d != null) display = d;
                }
                sb.Append(FormulaCodec.EncodeCell(cell.Formula, display));
                cursor = cell.End;
            }
            if (cursor < text.Length) sb.Append(text, cursor, text.Length - cursor);
            return sb.ToString();
        }

        /// <summary>
        /// Handles price lines ("amount usdt result"). Paragraphs without formula cells are
        /// rewritten as plain text; paragraphs with formula cells only get their plain result
        /// number replaced, so formula encodings keep working.
        /// </summary>
        private static bool ApplyUsdtAutoToDocument(FlowDocument doc, List<CellToken> tokens, IDictionary<string, double> noteVars)
        {
            if (noteVars == null || noteVars.Count == 0) return false;
            bool changed = false;
            List<Paragraph> paragraphs = CollectParagraphs(doc);
            for (int pi = 0; pi < paragraphs.Count; pi++) {
                int row = pi + 1;
                Paragraph p = paragraphs[pi];
                var runs = new List<Run>();
                CollectInlines(p.Inlines, runs);
                var sb = new StringBuilder();
                bool hasCell = false;
                foreach (Run r in runs) {
                    string t = r.Text ?? "";
                    if (t.IndexOf(FormulaCodec.Mark) >= 0) hasCell = true;
                    sb.Append(FormulaCodec.StripHidden(t));
                }
                string visible = sb.ToString();
                if (visible.IndexOf("usdt", StringComparison.OrdinalIgnoreCase) < 0) continue;
                MatchCollection matches = UsdtAutoRegex.Matches(visible);
                if (matches.Count == 0) continue;

                if (!hasCell) {
                    string updated = ApplyUsdtAuto(visible, noteVars);
                    if (string.Equals(visible, updated, StringComparison.Ordinal)) continue;
                    if (runs.Count == 1) {
                        runs[0].Text = updated;
                    }
                    else {
                        new TextRange(p.ContentStart, p.ContentEnd).Text = updated;
                    }
                    changed = true;
                    continue;
                }

                var edits = new List<TextEdit>();
                foreach (Match m in matches) {
                    Group gr = m.Groups["result"];
                    CellToken rt = FindTokenForRange(tokens, row, gr.Index, gr.Index + gr.Length);
                    if (rt == null || rt.CellIndex >= 0 || rt.Run == null) continue;
                    Group ga = m.Groups["amount"];
                    CellToken at = FindTokenForRange(tokens, row, ga.Index, ga.Index + ga.Length);
                    double amountValue;
                    if (at != null && at.HasValue) amountValue = at.Value;
                    else if (!FormulaCodec.TryParseNumber(ga.Value, out amountValue)) continue;
                    double v = amountValue;
                    bool rateOk = true;
                    foreach (double rate in noteVars.Values) {
                        if (rate == 0) { rateOk = false; break; }
                        v /= rate;
                    }
                    if (!rateOk || double.IsNaN(v) || double.IsInfinity(v)) continue;
                    v = Math.Round(v, 2, MidpointRounding.AwayFromZero);
                    string newText = FormulaEngine.FormatNumber(v);
                    if (string.Equals(newText, gr.Value, StringComparison.Ordinal)) continue;
                    int actualStart, actualEnd;
                    if (!MapVisibleRangeToActual(rt.Run.Text, rt.RunVisibleStart, rt.RunVisibleEnd, out actualStart, out actualEnd)) continue;
                    var ed = new TextEdit();
                    ed.Run = rt.Run;
                    ed.ActualStart = actualStart;
                    ed.ActualEnd = actualEnd;
                    ed.NewText = newText;
                    edits.Add(ed);
                }
                edits.Sort(delegate(TextEdit a, TextEdit b) { return b.ActualStart.CompareTo(a.ActualStart); });
                foreach (TextEdit ed in edits) {
                    string raw = ed.Run.Text;
                    if (ed.ActualStart < 0 || ed.ActualEnd > raw.Length || ed.ActualEnd < ed.ActualStart) continue;
                    ed.Run.Text = raw.Substring(0, ed.ActualStart) + ed.NewText + raw.Substring(ed.ActualEnd);
                    changed = true;
                }
            }
            return changed;
        }

        private static bool ApplyCurrencyAutoToDocument(FlowDocument doc, IDictionary<string, double> variables)
        {
            bool changed = false;
            List<Paragraph> paragraphs = CollectParagraphs(doc);
            for (int pi = 0; pi < paragraphs.Count; pi++) {
                Paragraph p = paragraphs[pi];
                var runs = new List<Run>();
                CollectInlines(p.Inlines, runs);
                var sb = new StringBuilder();
                bool hasCell = false;
                foreach (Run r in runs) {
                    string t = r.Text ?? "";
                    if (t.IndexOf(FormulaCodec.Mark) >= 0) hasCell = true;
                    sb.Append(FormulaCodec.StripHidden(t));
                }
                string visible = sb.ToString();
                if (visible.IndexOf('兑') < 0) continue;
                string updated = RateFeed.ApplyCurrencyConversion(visible, variables);
                if (string.Equals(visible, updated, StringComparison.Ordinal)) continue;
                if (hasCell) continue;
                if (runs.Count == 1) {
                    runs[0].Text = updated;
                }
                else {
                    new TextRange(p.ContentStart, p.ContentEnd).Text = updated;
                }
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
                Table table = block as Table;
                if (table != null) {
                    foreach (TableRowGroup rowGroup in table.RowGroups)
                        foreach (TableRow row in rowGroup.Rows)
                            foreach (TableCell cell in row.Cells)
                                CollectBlocks(cell.Blocks, paragraphs);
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

        #endregion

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
                Table table = block as Table;
                if (table != null) {
                    foreach (TableRowGroup rowGroup in table.RowGroups)
                        foreach (TableRow row in rowGroup.Rows)
                            foreach (TableCell cell in row.Cells)
                                CollectBlocks(cell.Blocks, runs);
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
