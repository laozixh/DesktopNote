using System;
using System.Collections.Generic;
using System.Windows.Documents;
using System.Windows.Input;

namespace DesktopNote
{
    /// <summary>
    /// Caret/selection helpers that keep formula cells (which use zero-width hidden markers)
    /// from being corrupted by keyboard editing, and that map space-delimited selection offsets
    /// between raw paragraph text and visible text. Kept separate from MainWindow so it can be
    /// unit tested directly.
    /// </summary>
    internal static class FormulaInputGuard
    {
        internal static bool TryFindCellAtCaret(TextPointer pos, out Run run, out int offset, out FormulaCodec.FormulaCell cell)
        {
            run = null;
            offset = -1;
            cell = null;
            if (pos == null) return false;
            var candidates = new List<Run>(2);
            Run parent = pos.Parent as Run;
            if (parent != null) candidates.Add(parent);
            else {
                Run back = pos.GetAdjacentElement(LogicalDirection.Backward) as Run;
                if (back != null) candidates.Add(back);
                Run fwd = pos.GetAdjacentElement(LogicalDirection.Forward) as Run;
                if (fwd != null && fwd != back) candidates.Add(fwd);
            }
            foreach (Run cand in candidates) {
                int off;
                try { off = cand.ContentStart.GetOffsetToPosition(pos); }
                catch (ArgumentException) { continue; }
                string text = cand.Text ?? "";
                if (off < 0 || off > text.Length) continue;
                List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(text);
                foreach (FormulaCodec.FormulaCell c in cells) {
                    if (off >= c.Open && off <= c.End) {
                        run = cand;
                        offset = off;
                        cell = c;
                        return true;
                    }
                }
            }
            return false;
        }

        private static FormulaCodec.FormulaCell FindCellContainingIndex(List<FormulaCodec.FormulaCell> cells, int index)
        {
            foreach (FormulaCodec.FormulaCell c in cells)
                if (index >= c.Open && index < c.End) return c;
            return null;
        }

        internal static TextPointer MoveToRunOffset(Run run, int offset)
        {
            if (run == null) return null;
            string text = run.Text ?? "";
            if (offset < 0) offset = 0;
            if (offset > text.Length) offset = text.Length;
            return run.ContentStart.GetPositionAtOffset(offset, LogicalDirection.Forward);
        }

        private static bool IsHiddenIndex(FormulaCodec.FormulaCell cell, int index)
        {
            return index == cell.Open || (index >= cell.DisplayEnd && index < cell.End);
        }

        internal static TextPointer GetSafeEditCaret(TextPointer caret, Key key)
        {
            TextPointer current = caret;
            bool anyMoved = false;
            for (int iter = 0; iter < 32; iter++) {
                Run run;
                int offset;
                FormulaCodec.FormulaCell cell;
                if (!TryFindCellAtCaret(current, out run, out offset, out cell)) break;
                int target = -1;
                string text = run.Text ?? "";
                List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(text);
                if (key == Key.Back) {
                    if (offset == cell.Open + 1) target = cell.Open;
                    else if (offset > cell.DisplayEnd && offset <= cell.End) target = cell.DisplayEnd;
                    else if (offset == cell.Open && offset > 0) {
                        FormulaCodec.FormulaCell prev = FindCellContainingIndex(cells, offset - 1);
                        if (prev != null && IsHiddenIndex(prev, offset - 1)) target = prev.DisplayEnd;
                    }
                }
                else if (key == Key.Delete) {
                    if (offset == cell.Open) target = cell.End;
                    else if (offset == cell.DisplayEnd) target = cell.End;
                    else if (offset > cell.DisplayEnd && offset < cell.End) target = cell.End;
                    else if (offset == cell.End && offset < text.Length) {
                        FormulaCodec.FormulaCell next = FindCellContainingIndex(cells, offset);
                        if (next != null && IsHiddenIndex(next, offset)) target = next.End;
                    }
                }
                else if (key == Key.Left) {
                    if (offset == cell.Open + 1) target = cell.Open;
                    else if (offset > cell.DisplayEnd && offset <= cell.End) target = cell.DisplayEnd;
                    else if (offset == cell.Open && offset > 0) {
                        FormulaCodec.FormulaCell prev = FindCellContainingIndex(cells, offset - 1);
                        if (prev != null && IsHiddenIndex(prev, offset - 1)) target = prev.DisplayEnd;
                    }
                }
                else if (key == Key.Right) {
                    if (offset >= cell.DisplayEnd && offset < cell.End) target = cell.End;
                }
                if (target < 0) break;
                TextPointer np = MoveToRunOffset(run, target);
                if (np == null) break;
                if (np.CompareTo(current) == 0) break;
                current = np;
                anyMoved = true;
            }
            return anyMoved ? current : null;
        }

        internal static TextPointer ExpandSelectionEndpoint(TextPointer pos, bool isEnd)
        {
            Run run;
            int offset;
            FormulaCodec.FormulaCell cell;
            if (!TryFindCellAtCaret(pos, out run, out offset, out cell)) return null;
            if (offset > cell.Open && offset < cell.End)
                return MoveToRunOffset(run, isEnd ? cell.End : cell.Open);
            return null;
        }

        internal static int RawToVisibleOffset(List<FormulaCodec.FormulaCell> cells, int rawOffset, int visibleLength)
        {
            int rawCursor = 0;
            int visCursor = 0;
            foreach (FormulaCodec.FormulaCell cell in cells) {
                int plainLength = cell.Open - rawCursor;
                if (rawOffset <= rawCursor + plainLength) {
                    int v = visCursor + (rawOffset - rawCursor);
                    if (v < 0) v = 0;
                    if (v > visibleLength) v = visibleLength;
                    return v;
                }
                visCursor += plainLength;
                rawCursor = cell.Open;
                if (rawOffset <= cell.End) {
                    int inside = rawOffset - cell.Open;
                    int displayLength = cell.Display == null ? 0 : cell.Display.Length;
                    int delta = inside - 1;
                    if (delta < 0) delta = 0;
                    if (delta > displayLength) delta = displayLength;
                    int v = visCursor + delta;
                    if (v > visibleLength) v = visibleLength;
                    return v;
                }
                visCursor += cell.Display == null ? 0 : cell.Display.Length;
                rawCursor = cell.End;
            }
            int result = visCursor + (rawOffset - rawCursor);
            if (result < 0) result = 0;
            if (result > visibleLength) result = visibleLength;
            return result;
        }

        internal static int VisibleToRawOffset(List<FormulaCodec.FormulaCell> cells, int visOffset, int rawLength)
        {
            int rawCursor = 0;
            int visCursor = 0;
            foreach (FormulaCodec.FormulaCell cell in cells) {
                int plainLength = cell.Open - rawCursor;
                if (visOffset <= visCursor + plainLength) {
                    int raw = rawCursor + (visOffset - visCursor);
                    if (raw < 0) raw = 0;
                    if (raw > rawLength) raw = rawLength;
                    return raw;
                }
                visCursor += plainLength;
                rawCursor = cell.Open;
                int displayLength = cell.Display == null ? 0 : cell.Display.Length;
                if (visOffset < visCursor + displayLength) return cell.Open;
                if (visOffset == visCursor + displayLength) return cell.End;
                visCursor += displayLength;
                rawCursor = cell.End;
            }
            int result = rawCursor + (visOffset - visCursor);
            if (result < 0) result = 0;
            if (result > rawLength) result = rawLength;
            return result;
        }
    }
}
