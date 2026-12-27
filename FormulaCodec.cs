using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DesktopNote
{
    /// <summary>
    /// Formula cells are stored as plain (invisibly marked) text inside a Run, so the formula
    /// travels with the note content across XamlPackage save/load
    /// (Run.Tag/ToolTip are not persisted by XamlPackage).
    /// Cell layout: U+2063 + displayed result + U+2063 + bits(UTF-8 formula) + U+2063
    /// New cells pack the formula bits 2 bits per character using only fast-rendering
    /// invisible separators (U+200B, U+2060, U+FEFF, U+2064), which keeps mouse-drag
    /// selection responsive without bidi marks or soft hyphens. Cells saved by older versions
    /// (U+200B = 0 / U+200C = 1, 8 bits per byte) are still decoded and are upgraded
    /// automatically on the next recalculation.
    /// </summary>
    internal static class FormulaCodec
    {
        internal const char Mark = '\u2063';
        internal const string MarkText = "\u2063";
        private const char ZeroChar = '\u200B';
        private const char LegacyOneChar = '\u200C';
        // 2 bits per character. None of these is U+200C, so a legacy stream (which always
        // contains at least one U+200C for non-empty formulas) is unambiguous.
        private static readonly char[] Symbols = {
            '\u200B', '\u2060', '\uFEFF', '\u2064'
        };

        internal sealed class FormulaCell
        {
            internal int Open;        // index of the opening mark in the run text
            internal int DisplayEnd;  // index of the middle mark (display is Open+1 .. DisplayEnd-1)
            internal int End;         // index just after the closing mark
            internal string Formula;
            internal string Display;
        }

        internal static string EncodeCell(string formula, string display)
        {
            if (formula == null) formula = "";
            if (display == null) display = "";
            display = display.Replace(MarkText, "");
            byte[] bytes = Encoding.UTF8.GetBytes(formula);
            var bits = new StringBuilder(bytes.Length * 8 + 4);
            for (int i = 0; i < bytes.Length; i++) {
                int b = bytes[i];
                for (int bit = 7; bit >= 0; bit--)
                    bits.Append(((b >> bit) & 1) == 1 ? '1' : '0');
            }
            bits.Append('1'); // sentinel so trailing zero padding can be removed safely
            while (bits.Length % 2 != 0) bits.Append('0');
            var sb = new StringBuilder(display.Length + bits.Length / 2 + 3);
            sb.Append(Mark);
            sb.Append(display);
            sb.Append(Mark);
            for (int i = 0; i < bits.Length; i += 2) {
                int index = ((bits[i] - '0') << 1) | (bits[i + 1] - '0');
                sb.Append(Symbols[index]);
            }
            sb.Append(Mark);
            return sb.ToString();
        }

        private static bool TryDecodeBits(string bits, out string formula)
        {
            formula = null;
            if (string.IsNullOrEmpty(bits)) return false;
            bool legacy = bits.IndexOf(LegacyOneChar) >= 0;
            if (legacy) {
                if (bits.Length % 8 != 0) return false;
                byte[] legacyBytes = new byte[bits.Length / 8];
                for (int i = 0; i < bits.Length; i += 8) {
                    int value = 0;
                    for (int j = 0; j < 8; j++) {
                        char c = bits[i + j];
                        if (c == ZeroChar) value <<= 1;
                        else if (c == LegacyOneChar) value = (value << 1) | 1;
                        else return false;
                    }
                    legacyBytes[i / 8] = (byte)value;
                }
                formula = Encoding.UTF8.GetString(legacyBytes);
                return true;
            }
            var bitText = new StringBuilder(bits.Length * 2);
            for (int i = 0; i < bits.Length; i++) {
                int index = Array.IndexOf(Symbols, bits[i]);
                if (index < 0) return false;
                bitText.Append((index >> 1) & 1);
                bitText.Append(index & 1);
            }
            int len = bitText.Length;
            while (len > 0 && bitText[len - 1] == '0') len--;
            if (len == 0 || bitText[len - 1] != '1') return false;
            len--; // remove sentinel
            if (len % 8 != 0) return false;
            byte[] bytes = new byte[len / 8];
            for (int i = 0; i < len; i += 8) {
                int value = 0;
                for (int j = 0; j < 8; j++)
                    value = (value << 1) | (bitText[i + j] - '0');
                bytes[i / 8] = (byte)value;
            }
            formula = Encoding.UTF8.GetString(bytes);
            return true;
        }

        /// <summary>
        /// Find every formula cell inside a Run text (a Run can contain text typed before,
        /// between and after multiple cells).
        /// </summary>
        internal static List<FormulaCell> FindCells(string text)
        {
            var cells = new List<FormulaCell>();
            if (string.IsNullOrEmpty(text)) return cells;
            int pos = 0;
            while (pos < text.Length) {
                int open = text.IndexOf(Mark, pos);
                if (open < 0) break;
                int mid = text.IndexOf(Mark, open + 1);
                if (mid < 0) break;
                int close = text.IndexOf(Mark, mid + 1);
                if (close < 0) break;
                string bits = text.Substring(mid + 1, close - mid - 1);
                string decoded;
                if (!TryDecodeBits(bits, out decoded)) {
                    pos = mid + 1;
                    continue;
                }
                var cell = new FormulaCell();
                cell.Open = open;
                cell.DisplayEnd = mid;
                cell.End = close + 1;
                cell.Display = text.Substring(open + 1, mid - open - 1);
                cell.Formula = decoded;
                cells.Add(cell);
                pos = close + 1;
            }
            return cells;
        }

        internal static bool ContainsFormula(string text)
        {
            return FindCells(text).Count > 0;
        }

        /// <summary>
        /// Remove formula-cell encodings, leaving only what the user sees.
        /// </summary>
        internal static string StripHidden(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            List<FormulaCell> cells = FindCells(text);
            if (cells.Count == 0) return text;
            var sb = new StringBuilder(text.Length);
            int cursor = 0;
            foreach (FormulaCell cell in cells) {
                if (cell.Open > cursor) sb.Append(text, cursor, cell.Open - cursor);
                sb.Append(cell.Display);
                cursor = cell.End;
            }
            if (cursor < text.Length) sb.Append(text, cursor, text.Length - cursor);
            return sb.ToString();
        }

        /// <summary>
        /// Remove every hidden formula encoding character, including partial or damaged
        /// encodings that no longer form a valid cell, so copied text stays clean in other apps.
        /// </summary>
        internal static string StripAllHidden(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++) {
                char c = text[i];
                if (c == Mark || c == ZeroChar || c == LegacyOneChar) continue;
                bool hidden = false;
                for (int j = 0; j < Symbols.Length; j++) {
                    if (Symbols[j] == c) { hidden = true; break; }
                }
                if (!hidden) sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>Excel-style column name: 1 -> A, 26 -> Z, 27 -> AA.</summary>
        internal static string ColumnName(int column)
        {
            if (column < 1) column = 1;
            var sb = new StringBuilder();
            while (column > 0) {
                int rem = (column - 1) % 26;
                sb.Insert(0, (char)('A' + rem));
                column = (column - 1) / 26;
            }
            return sb.ToString();
        }

        internal static string MakeAddress(int row, int column)
        {
            return ColumnName(column) + row.ToString(CultureInfo.InvariantCulture);
        }

        internal static readonly Regex NumberRegex = new Regex(
            @"\d[\d,]*(?:\.\d+)?", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal static bool TryParseNumber(string text, out double value)
        {
            value = 0;
            if (string.IsNullOrEmpty(text)) return false;
            string clean = text.Replace(",", "").Trim();
            if (clean.Length == 0) return false;
            return double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                   double.TryParse(clean, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
        }

        /// <summary>
        /// Parse per-note rate variables: one NAME=value per line (or separated by ';').
        /// Lines starting with '#' are ignored.
        /// </summary>
        internal static bool TryParseVariables(string text, out Dictionary<string, double> variables, out string badLine)
        {
            variables = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            badLine = null;
            if (string.IsNullOrWhiteSpace(text)) return true;
            string[] lines = text.Replace('\r', '\n').Replace(';', '\n').Split('\n');
            foreach (string raw in lines) {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) {
                    badLine = raw.Trim();
                    return false;
                }
                string name = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();
                if (!IsValidName(name)) {
                    badLine = raw.Trim();
                    return false;
                }
                double d;
                if (!double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out d) &&
                    !double.TryParse(val, NumberStyles.Float, CultureInfo.CurrentCulture, out d)) {
                    badLine = raw.Trim();
                    return false;
                }
                variables[name] = d;
            }
            return true;
        }

        internal static bool IsValidName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (!(char.IsLetter(name[0]) || name[0] == '_')) return false;
            for (int i = 1; i < name.Length; i++)
                if (!(char.IsLetterOrDigit(name[i]) || name[i] == '_')) return false;
            return true;
        }

        /// <summary>
        /// Extract rate variables defined directly inside the note text.
        /// A line made only of NAME=number definitions (e.g. "奶=220 、 U=6") becomes
        /// variables; every other line is ignored, so ordinary note text never
        /// invalidates formulas.
        /// </summary>
        internal static Dictionary<string, double> ParseTextVariables(string text)
        {
            var variables = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(text)) return variables;
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (string raw in lines) {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                MatchCollection matches = VariableDefRegex.Matches(line);
                if (matches.Count == 0) continue;
                int cursor = 0;
                bool ok = true;
                var parsed = new List<KeyValuePair<string, double>>();
                foreach (Match m in matches) {
                    if (!IsOnlySeparators(line.Substring(cursor, m.Index - cursor))) { ok = false; break; }
                    string name = m.Groups[1].Value;
                    string val = m.Groups[2].Value;
                    double d;
                    if (!IsValidName(name) ||
                        (!double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out d) &&
                         !double.TryParse(val, NumberStyles.Float, CultureInfo.CurrentCulture, out d))) {
                        ok = false;
                        break;
                    }
                    parsed.Add(new KeyValuePair<string, double>(name, d));
                    cursor = m.Index + m.Length;
                }
                if (!ok || !IsOnlySeparators(line.Substring(cursor))) continue;
                foreach (KeyValuePair<string, double> kv in parsed) variables[kv.Key] = kv.Value;
            }
            return variables;
        }

        private static readonly Regex VariableDefRegex = new Regex(
            @"([\p{L}_][\p{L}\p{N}_]*)\s*[=＝]\s*([^\s、，,;=＝]+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>
        /// If <paramref name="offset"/> is inside a NAME=value definition in a rate line,
        /// return the variable name so clicking a rate in the note inserts its name.
        /// </summary>
        internal static bool TryFindVariableNameAt(string visibleText, int offset, out string name)
        {
            name = null;
            if (string.IsNullOrEmpty(visibleText) || offset < 0) return false;
            if (ParseTextVariables(visibleText).Count == 0) return false;
            foreach (Match m in VariableDefRegex.Matches(visibleText)) {
                if (offset < m.Index || offset > m.Index + m.Length) continue;
                string candidate = m.Groups[1].Value;
                if (!IsValidName(candidate)) return false;
                name = candidate;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Names of the rate variables defined in the note text, in the order they first appear.
        /// </summary>
        internal static List<string> GetTextVariableNames(string text)
        {
            var names = new List<string>();
            if (string.IsNullOrEmpty(text)) return names;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (string raw in lines) {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                MatchCollection matches = VariableDefRegex.Matches(line);
                if (matches.Count == 0) continue;
                int cursor = 0;
                bool ok = true;
                var parsed = new List<string>();
                foreach (Match m in matches) {
                    if (!IsOnlySeparators(line.Substring(cursor, m.Index - cursor))) { ok = false; break; }
                    string name = m.Groups[1].Value;
                    string val = m.Groups[2].Value;
                    double d;
                    if (!IsValidName(name) ||
                        (!double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out d) &&
                         !double.TryParse(val, NumberStyles.Float, CultureInfo.CurrentCulture, out d))) {
                        ok = false;
                        break;
                    }
                    parsed.Add(name);
                    cursor = m.Index + m.Length;
                }
                if (!ok || !IsOnlySeparators(line.Substring(cursor))) continue;
                foreach (string name in parsed) {
                    if (seen.Add(name)) names.Add(name);
                }
            }
            return names;
        }

        private static bool IsOnlySeparators(string s)
        {
            for (int i = 0; i < s.Length; i++) {
                char c = s[i];
                if (char.IsWhiteSpace(c) || c == '、' || c == '，' || c == ',' || c == ';') continue;
                return false;
            }
            return true;
        }
    }
}
