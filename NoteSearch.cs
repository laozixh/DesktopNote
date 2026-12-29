using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DesktopNote
{
    /// <summary>
    /// In-note search highlighter. Draws yellow rectangles in an overlay canvas placed
    /// underneath each RichTextBox, so the document (and its formula encodings) is never modified.
    /// </summary>
    internal static class NoteSearch
    {
        private sealed class Session
        {
            internal RichTextBox Rtb;
            internal Canvas Overlay;
            internal string Term = "";
            internal TextChangedEventHandler TextChangedHandler;
            internal SizeChangedEventHandler SizeChangedHandler;
            internal ScrollChangedEventHandler ScrollChangedHandler;
        }

        private static readonly Dictionary<RichTextBox, Session> sessions = new Dictionary<RichTextBox, Session>();
        private static readonly Brush HighlightBrush = CreateHighlightBrush();

        private static Brush CreateHighlightBrush()
        {
            var brush = new SolidColorBrush(Color.FromRgb(0xFF, 0xF0, 0x59));
            brush.Freeze();
            return brush;
        }

        internal static void Register(RichTextBox rtb, Canvas overlay)
        {
            if (rtb == null || overlay == null) return;
            Session existing;
            if (sessions.TryGetValue(rtb, out existing)) {
                existing.Overlay = overlay;
                return;
            }
            var s = new Session { Rtb = rtb, Overlay = overlay };
            sessions[rtb] = s;
            overlay.IsHitTestVisible = false;
            overlay.ClipToBounds = true;

            s.TextChangedHandler = new TextChangedEventHandler(delegate { RefreshSession(s, false); });
            s.SizeChangedHandler = new SizeChangedEventHandler(delegate { RefreshSession(s, false); });
            s.ScrollChangedHandler = new ScrollChangedEventHandler(delegate { RefreshSession(s, false); });
            rtb.TextChanged += s.TextChangedHandler;
            rtb.SizeChanged += s.SizeChangedHandler;
            rtb.AddHandler(ScrollViewer.ScrollChangedEvent, s.ScrollChangedHandler);
        }

        internal static void Unregister(RichTextBox rtb)
        {
            if (rtb == null) return;
            Session s;
            if (!sessions.TryGetValue(rtb, out s)) return;
            sessions.Remove(rtb);
            if (s.TextChangedHandler != null) rtb.TextChanged -= s.TextChangedHandler;
            if (s.SizeChangedHandler != null) rtb.SizeChanged -= s.SizeChangedHandler;
            if (s.ScrollChangedHandler != null) rtb.RemoveHandler(ScrollViewer.ScrollChangedEvent, s.ScrollChangedHandler);
            if (s.Overlay != null) s.Overlay.Children.Clear();
            s.Term = "";
            s.Rtb = null;
            s.Overlay = null;
        }

        internal static void SetTerm(RichTextBox rtb, string term, bool scrollFirst)
        {
            if (rtb == null) return;
            Session s;
            if (!sessions.TryGetValue(rtb, out s)) return;
            s.Term = term ?? "";
            Redraw(s, scrollFirst);
        }

        internal static void Clear(RichTextBox rtb)
        {
            SetTerm(rtb, "", false);
        }

        private static void RefreshSession(Session s, bool scrollFirst)
        {
            if (s.Rtb == null || string.IsNullOrEmpty(s.Term)) return;
            Redraw(s, scrollFirst);
        }

        private static void Redraw(Session s, bool scrollFirst)
        {
            Canvas overlay = s.Overlay;
            if (overlay == null) return;
            overlay.Children.Clear();
            string term = s.Term;
            if (string.IsNullOrEmpty(term) || term.Trim().Length == 0) return;

            RichTextBox rtb = s.Rtb;
            if (rtb.Document == null) return;
            double viewW = rtb.ActualWidth;
            double viewH = rtb.ActualHeight;
            if (viewW <= 0 || viewH <= 0) return;

            List<Run> runs = FormulaManager.CollectRuns(rtb.Document);
            TextPointer firstPointer = null;
            foreach (Run run in runs) {
                string raw = run.Text;
                if (string.IsNullOrEmpty(raw)) continue;
                string visible;
                List<int> map;
                BuildVisible(raw, out visible, out map);
                if (visible.Length == 0) continue;

                int pos = 0;
                while (pos <= visible.Length - term.Length) {
                    int idx = visible.IndexOf(term, pos, StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) break;
                    int rawStart = map[idx];
                    TextPointer startPtr = run.ContentStart.GetPositionAtOffset(rawStart, LogicalDirection.Forward);
                    if (startPtr == null) {
                        pos = idx + Math.Max(1, term.Length);
                        continue;
                    }
                    if (firstPointer == null) firstPointer = startPtr;

                    Rect? merge = null;
                    for (int k = 0; k < term.Length; k++) {
                        int vi = idx + k;
                        if (vi >= map.Count) break;
                        int rawIdx = map[vi];
                        Rect rc = GetVisibleCharRect(run, raw, rawIdx);
                        if (rc.IsEmpty || rc.Width <= 0.1 || rc.Height <= 0.1) continue;
                        if (rc.Bottom < -0.5 || rc.Top > viewH + 0.5) continue;
                        if (rc.Right < -0.5 || rc.Left > viewW + 0.5) continue;
                        if (merge.HasValue &&
                            Math.Abs(merge.Value.Top - rc.Top) < 0.75 &&
                            Math.Abs(merge.Value.Height - rc.Height) < 0.75 &&
                            rc.Left <= merge.Value.Right + 0.75) {
                            Rect m = merge.Value;
                            m.Union(rc);
                            merge = m;
                        }
                        else {
                            if (merge.HasValue) AddRect(overlay, merge.Value);
                            merge = rc;
                        }
                    }
                    if (merge.HasValue) AddRect(overlay, merge.Value);
                    pos = idx + Math.Max(1, term.Length);
                }
            }

            if (scrollFirst && firstPointer != null) {
                try {
                    FrameworkContentElement fce = firstPointer.Parent as FrameworkContentElement;
                    if (fce != null) fce.BringIntoView();
                }
                catch { }
            }
        }

        private static void AddRect(Canvas canvas, Rect rc)
        {
            var rect = new System.Windows.Shapes.Rectangle {
                Width = Math.Max(0.5, rc.Width),
                Height = Math.Max(1.0, rc.Height),
                Fill = HighlightBrush,
                IsHitTestVisible = false,
                RadiusX = 1,
                RadiusY = 1
            };
            Canvas.SetLeft(rect, rc.Left);
            Canvas.SetTop(rect, rc.Top);
            canvas.Children.Add(rect);
        }

        // TextPointer.GetCharacterRect returns a zero-width caret rect on this WPF version;
        // character width is derived from the next pointer's position (or measured as a fallback).
        private static Rect GetVisibleCharRect(Run run, string raw, int rawIdx)
        {
            TextPointer p = run.ContentStart.GetPositionAtOffset(rawIdx, LogicalDirection.Forward);
            if (p == null) return Rect.Empty;
            Rect r0 = p.GetCharacterRect(LogicalDirection.Forward);
            if (r0.IsEmpty || r0.Height <= 0.1) return Rect.Empty;

            double width = 0;
            if (rawIdx + 1 < raw.Length) {
                TextPointer p1 = run.ContentStart.GetPositionAtOffset(rawIdx + 1, LogicalDirection.Forward);
                if (p1 != null) {
                    Rect r1 = p1.GetCharacterRect(LogicalDirection.Forward);
                    if (Math.Abs(r1.Top - r0.Top) < 0.75 && r1.Left > r0.Left + 0.1)
                        width = r1.Left - r0.Left;
                }
            }
            if (width <= 0.1) {
                string ch = raw.Substring(rawIdx, 1);
                if (char.IsHighSurrogate(raw[rawIdx]) && rawIdx + 1 < raw.Length && char.IsLowSurrogate(raw[rawIdx + 1]))
                    ch = raw.Substring(rawIdx, 2);
                if (ch == "\t") width = 14;
                else {
                    try {
                        var ft = new FormattedText(ch, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                            new Typeface(run.FontFamily, run.FontStyle, run.FontWeight, run.FontStretch),
                            run.FontSize, Brushes.Black);
                        width = ft.Width;
                    }
                    catch { width = run.FontSize * 0.55; }
                }
            }
            return new Rect(r0.Left, r0.Top, Math.Max(0.5, width), r0.Height);
        }

        /// <summary>
        /// Returns the user-visible text of a run (hidden formula markers removed) and a map
        /// from visible index to raw run index.
        /// </summary>
        private static void BuildVisible(string raw, out string visible, out List<int> rawIndex)
        {
            List<FormulaCodec.FormulaCell> cells = FormulaCodec.FindCells(raw);
            var sb = new StringBuilder(raw.Length);
            rawIndex = new List<int>(raw.Length);
            int cursor = 0;
            foreach (FormulaCodec.FormulaCell cell in cells) {
                if (cell.Open < cursor) continue;
                for (int i = cursor; i < cell.Open; i++) {
                    sb.Append(raw[i]);
                    rawIndex.Add(i);
                }
                for (int i = cell.Open + 1; i < cell.DisplayEnd; i++) {
                    sb.Append(raw[i]);
                    rawIndex.Add(i);
                }
                cursor = cell.End;
            }
            for (int i = cursor; i < raw.Length; i++) {
                sb.Append(raw[i]);
                rawIndex.Add(i);
            }
            visible = sb.ToString();
        }
    }
}
