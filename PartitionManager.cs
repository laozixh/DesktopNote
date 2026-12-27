using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace DesktopNote
{
    /// <summary>
    /// Keep each note's side-by-side partitions as one single-row Table inside its FlowDocument.
    /// Every TableCell is one independent partition and the column width can be changed separately.
    /// </summary>
    internal static class PartitionManager
    {
        private static Table GetPartitionTable(FlowDocument doc)
        {
            if (doc == null || doc.Blocks.Count != 1) return null;
            Table table = doc.Blocks.FirstBlock as Table;
            if (table == null || table.RowGroups.Count != 1 || table.RowGroups[0].Rows.Count != 1) return null;
            return table;
        }

        internal static bool TryGetPartitionAtCaret(RichTextBox rtb, out Table table, out TableRow row,
            out TableCell cell, out int cellIndex)
        {
            table = null;
            row = null;
            cell = null;
            cellIndex = -1;
            if (rtb == null) return false;
            table = GetPartitionTable(rtb.Document);
            if (table == null) return false;
            row = table.RowGroups[0].Rows[0];
            TextPointer pos = (rtb.Selection == null || rtb.Selection.IsEmpty) ? rtb.CaretPosition : rtb.Selection.Start;
            if (pos == null) return false;
            for (int i = 0; i < row.Cells.Count; i++) {
                TableCell c = row.Cells[i];
                if (pos.CompareTo(c.ContentStart) >= 0 && pos.CompareTo(c.ContentEnd) <= 0) {
                    cell = c;
                    cellIndex = i;
                    return true;
                }
            }
            return false;
        }

        internal static void AddPartition(RichTextBox rtb)
        {
            if (rtb == null) return;
            FlowDocument doc = rtb.Document;
            Table table = GetPartitionTable(doc);
            Paragraph focusParagraph;
            if (table == null) {
                var oldBlocks = new List<Block>();
                foreach (Block block in doc.Blocks) oldBlocks.Add(block);
                table = new Table { CellSpacing = 0 };
                table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
                table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
                var row = new TableRow();
                var group = new TableRowGroup();
                group.Rows.Add(row);
                table.RowGroups.Add(group);
                var cellOld = new TableCell { Padding = new Thickness(0, 0, 12, 0) };
                var cellNew = new TableCell { Padding = new Thickness(12, 0, 0, 0) };
                focusParagraph = new Paragraph();
                cellNew.Blocks.Add(focusParagraph);
                row.Cells.Add(cellOld);
                row.Cells.Add(cellNew);
                doc.Blocks.Add(table);
                foreach (Block block in oldBlocks) {
                    doc.Blocks.Remove(block);
                    cellOld.Blocks.Add(block);
                }
                if (cellOld.Blocks.Count == 0) cellOld.Blocks.Add(new Paragraph());
                rtb.CaretPosition = focusParagraph.ContentStart;
                return;
            }
            var existingRow = table.RowGroups[0].Rows[0];
            table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
            var newCell = new TableCell { Padding = new Thickness(12, 0, 0, 0) };
            focusParagraph = new Paragraph();
            newCell.Blocks.Add(focusParagraph);
            existingRow.Cells.Add(newCell);
            rtb.CaretPosition = focusParagraph.ContentStart;
        }

        internal static bool ClosePartition(RichTextBox rtb)
        {
            Table table;
            TableRow row;
            TableCell cell;
            int cellIndex;
            if (!TryGetPartitionAtCaret(rtb, out table, out row, out cell, out cellIndex)) return false;
            if (row.Cells.Count <= 1) return false;
            int targetIndex = cellIndex > 0 ? cellIndex - 1 : cellIndex + 1;
            TableCell target = row.Cells[targetIndex];
            // Keep the closing cell non-empty until it has been removed from the row.
            cell.Blocks.Add(new Paragraph());
            while (cell.Blocks.Count > 1) {
                Block block = cell.Blocks.FirstBlock;
                cell.Blocks.Remove(block);
                target.Blocks.Add(block);
            }
            if (table.Columns.Count > cellIndex) table.Columns.RemoveAt(cellIndex);
            row.Cells.Remove(cell);
            if (row.Cells.Count == 1) {
                TableCell last = row.Cells[0];
                var blocks = new List<Block>();
                foreach (Block block in last.Blocks) blocks.Add(block);
                last.Blocks.Add(new Paragraph());
                foreach (Block block in blocks) {
                    last.Blocks.Remove(block);
                    rtb.Document.Blocks.Add(block);
                }
                rtb.Document.Blocks.Remove(table);
                rtb.CaretPosition = blocks.Count > 0 ? blocks[blocks.Count - 1].ContentEnd : rtb.Document.ContentEnd;
            }
            else {
                rtb.CaretPosition = target.Blocks.Count > 0 ? target.Blocks.LastBlock.ContentEnd : target.ContentEnd;
            }
            return true;
        }

        internal static bool AdjustWidth(RichTextBox rtb, int direction)
        {
            Table table;
            TableRow row;
            TableCell cell;
            int cellIndex;
            if (!TryGetPartitionAtCaret(rtb, out table, out row, out cell, out cellIndex)) return false;
            int count = table.Columns.Count;
            if (count <= 1) return false;
            double[] ratios = new double[count];
            for (int i = 0; i < count; i++) {
                double w = table.Columns[i].Width.IsStar ? table.Columns[i].Width.Value : 1.0;
                if (double.IsNaN(w) || double.IsInfinity(w) || w <= 0) w = 1.0;
                ratios[i] = w;
            }
            double factor = direction >= 0 ? 1.25 : 0.8;
            ratios[cellIndex] *= factor;
            for (int i = 0; i < count; i++)
                if (ratios[i] < 0.15) ratios[i] = 0.15;
            double sum = 0;
            for (int i = 0; i < count; i++) sum += ratios[i];
            for (int i = 0; i < count; i++)
                table.Columns[i].Width = new GridLength(ratios[i] / sum * count, GridUnitType.Star);
            return true;
        }
    }
}
