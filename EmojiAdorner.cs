using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace DesktopNote
{
    /// <summary>
    /// Draws colored emoji images over the RichTextBox content (all notes and
    /// free-layout text containers). The document itself still stores plain
    /// emoji characters, so saving, copying, searching and editing stay intact.
    /// </summary>
    internal sealed class EmojiAdorner : Adorner
    {
        private readonly RichTextBox rtb;
        private bool invalidatePending;
        private bool eventsHooked;
        private TextChangedEventHandler textChangedHandler;
        private SizeChangedEventHandler sizeChangedHandler;
        private ScrollChangedEventHandler scrollChangedHandler;
        private EventHandler fontSizeChangedHandler;
        private EventHandler fontFamilyChangedHandler;
        private DependencyPropertyDescriptor fontSizeDescriptor;
        private DependencyPropertyDescriptor fontFamilyDescriptor;

        private EmojiAdorner(RichTextBox rtb) : base(rtb)
        {
            this.rtb = rtb;
            IsHitTestVisible = false;
        }

        internal static void Ensure(RichTextBox rtb)
        {
            if (rtb == null) return;
            if (rtb.GetValue(AttachedProperty) != null) return;

            if (rtb.IsLoaded) {
                TryAttach(rtb);
            } else {
                rtb.Loaded += RichTextBox_Loaded;
            }
        }

        internal static readonly DependencyProperty AttachedProperty =
            DependencyProperty.RegisterAttached("EmojiAdornerAttached", typeof(object), typeof(EmojiAdorner),
                new PropertyMetadata(null));

        private static void RichTextBox_Loaded(object sender, RoutedEventArgs e)
        {
            RichTextBox rtb = sender as RichTextBox;
            if (rtb == null) return;
            rtb.Loaded -= RichTextBox_Loaded;
            TryAttach(rtb);
        }

        private static void TryAttach(RichTextBox rtb)
        {
            if (rtb == null) return;
            if (rtb.GetValue(AttachedProperty) != null) return;
            try {
                AdornerLayer layer = AdornerLayer.GetAdornerLayer(rtb);
                if (layer == null) return;
                var adorner = new EmojiAdorner(rtb);
                layer.Add(adorner);
                rtb.SetValue(AttachedProperty, adorner);
                adorner.HookEvents();
            }
            catch {
            }
        }

        private void HookEvents()
        {
            if (eventsHooked) return;
            eventsHooked = true;
            textChangedHandler = delegate { RequestInvalidate(); };
            sizeChangedHandler = delegate { RequestInvalidate(); };
            scrollChangedHandler = delegate { RequestInvalidate(); };
            rtb.TextChanged += textChangedHandler;
            rtb.SizeChanged += sizeChangedHandler;
            rtb.AddHandler(ScrollViewer.ScrollChangedEvent, scrollChangedHandler);
            fontSizeDescriptor = DependencyPropertyDescriptor.FromProperty(Control.FontSizeProperty, typeof(RichTextBox));
            fontFamilyDescriptor = DependencyPropertyDescriptor.FromProperty(Control.FontFamilyProperty, typeof(RichTextBox));
            fontSizeChangedHandler = delegate { RequestInvalidate(); };
            fontFamilyChangedHandler = delegate { RequestInvalidate(); };
            if (fontSizeDescriptor != null) fontSizeDescriptor.AddValueChanged(rtb, fontSizeChangedHandler);
            if (fontFamilyDescriptor != null) fontFamilyDescriptor.AddValueChanged(rtb, fontFamilyChangedHandler);
            rtb.Unloaded += RichTextBox_Unloaded;
        }

        private void UnhookEvents()
        {
            if (!eventsHooked) return;
            eventsHooked = false;
            rtb.Unloaded -= RichTextBox_Unloaded;
            if (textChangedHandler != null) rtb.TextChanged -= textChangedHandler;
            if (sizeChangedHandler != null) rtb.SizeChanged -= sizeChangedHandler;
            if (scrollChangedHandler != null) rtb.RemoveHandler(ScrollViewer.ScrollChangedEvent, scrollChangedHandler);
            if (fontSizeDescriptor != null && fontSizeChangedHandler != null)
                fontSizeDescriptor.RemoveValueChanged(rtb, fontSizeChangedHandler);
            if (fontFamilyDescriptor != null && fontFamilyChangedHandler != null)
                fontFamilyDescriptor.RemoveValueChanged(rtb, fontFamilyChangedHandler);
            textChangedHandler = null;
            sizeChangedHandler = null;
            scrollChangedHandler = null;
            fontSizeChangedHandler = null;
            fontFamilyChangedHandler = null;
            fontSizeDescriptor = null;
            fontFamilyDescriptor = null;
        }

        private void RichTextBox_Unloaded(object sender, RoutedEventArgs e)
        {
            UnhookEvents();
            rtb.Loaded -= RichTextBox_Reloaded;
            rtb.Loaded += RichTextBox_Reloaded;
        }

        private void RichTextBox_Reloaded(object sender, RoutedEventArgs e)
        {
            rtb.Loaded -= RichTextBox_Reloaded;
            HookEvents();
            RequestInvalidate();
        }

        private void RequestInvalidate()
        {
            if (invalidatePending) return;
            invalidatePending = true;
            rtb.Dispatcher.BeginInvoke(new Action(delegate {
                invalidatePending = false;
                InvalidateVisual();
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private Brush GetBackgroundBrush()
        {
            try {
                MainWindow win = Window.GetWindow(rtb) as MainWindow;
                if (win != null && win.Rec_BG != null && win.Rec_BG.Fill != null) {
                    return win.Rec_BG.Fill;
                }
            }
            catch {
            }
            if (rtb.Background != null && !rtb.Background.Equals(Brushes.Transparent)) {
                return rtb.Background;
            }
            return Brushes.White;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            FlowDocument doc = rtb.Document;
            if (doc == null) return;
            Brush background = GetBackgroundBrush();
            ScanBlocks(doc.Blocks, dc, background);
        }

        private void ScanBlocks(BlockCollection blocks, DrawingContext dc, Brush background)
        {
            if (blocks == null) return;
            foreach (Block block in blocks) {
                Paragraph para = block as Paragraph;
                if (para != null) {
                    ScanInlines(para.Inlines, dc, background);
                    continue;
                }
                Section section = block as Section;
                if (section != null) {
                    ScanBlocks(section.Blocks, dc, background);
                    continue;
                }
                List list = block as List;
                if (list != null) {
                    foreach (ListItem item in list.ListItems) {
                        ScanBlocks(item.Blocks, dc, background);
                    }
                    continue;
                }
                Table table = block as Table;
                if (table != null) {
                    foreach (TableRowGroup group in table.RowGroups) {
                        foreach (TableRow row in group.Rows) {
                            foreach (TableCell cell in row.Cells) {
                                ScanBlocks(cell.Blocks, dc, background);
                            }
                        }
                    }
                    continue;
                }
            }
        }

        private void ScanInlines(InlineCollection inlines, DrawingContext dc, Brush background)
        {
            if (inlines == null) return;
            foreach (Inline inline in inlines) {
                Run run = inline as Run;
                if (run != null) {
                    DrawRun(run, dc, background);
                    continue;
                }
                Span span = inline as Span;
                if (span != null) {
                    ScanInlines(span.Inlines, dc, background);
                }
            }
        }

        private static bool IsEmojiModifier(int cp)
        {
            return cp >= 0x1F3FB && cp <= 0x1F3FF;
        }

        private static bool IsCjk(int cp)
        {
            // Skip CJK text ranges that cannot contain color emoji. Keep CJK symbols/enclosed
            // characters (0x3000-0x303F, 0x3200-0x32FF) so symbols such as 〰 and ㊗ still render.
            return (cp >= 0x2E80 && cp <= 0x2FDF) ||
                   (cp >= 0x3040 && cp <= 0x31FF) ||
                   (cp >= 0x3400 && cp <= 0x4DBF) ||
                   (cp >= 0x4E00 && cp <= 0x9FFF) ||
                   (cp >= 0xA000 && cp <= 0xA4CF) ||
                   (cp >= 0xAC00 && cp <= 0xD7AF) ||
                   (cp >= 0xF900 && cp <= 0xFAFF) ||
                   (cp >= 0x20000 && cp <= 0x2A6DF) ||
                   (cp >= 0x2A700 && cp <= 0x2B73F) ||
                   (cp >= 0x2B740 && cp <= 0x2B81F) ||
                   (cp >= 0x2B820 && cp <= 0x2EBEF) ||
                   (cp >= 0x2F800 && cp <= 0x2FA1F) ||
                   (cp >= 0x30000 && cp <= 0x323AF);
        }

        private void DrawRun(Run run, DrawingContext dc, Brush background)
        {
            string text = run.Text;
            if (string.IsNullOrEmpty(text)) return;
            double fontSize = run.FontSize;
            if (double.IsNaN(fontSize) || fontSize <= 0) return;

            int i = 0;
            while (i < text.Length) {
                int cp;
                int len;
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) {
                    cp = char.ConvertToUtf32(text[i], text[i + 1]);
                    len = 2;
                } else {
                    cp = text[i];
                    len = 1;
                }

                // Skip complex emoji sequences (ZWJ, skin tone, keycap, regional indicators).
                bool complex = (cp >= 0x1F1E6 && cp <= 0x1F1FF) || IsEmojiModifier(cp);
                int seqLen = len;
                if (!complex) {
                    int stack = i + len;
                    while (stack < text.Length) {
                        int ncp;
                        int nlen;
                        if (char.IsHighSurrogate(text[stack]) && stack + 1 < text.Length && char.IsLowSurrogate(text[stack + 1])) {
                            ncp = char.ConvertToUtf32(text[stack], text[stack + 1]);
                            nlen = 2;
                        } else {
                            ncp = text[stack];
                            nlen = 1;
                        }
                        if (ncp == 0xFE0F || ncp == 0xFE0E) {
                            seqLen += nlen;
                            stack += nlen;
                            continue;
                        }
                        break;
                    }
                    if (stack < text.Length) {
                        int ncp;
                        if (char.IsHighSurrogate(text[stack]) && stack + 1 < text.Length && char.IsLowSurrogate(text[stack + 1])) {
                            ncp = char.ConvertToUtf32(text[stack], text[stack + 1]);
                        } else {
                            ncp = text[stack];
                        }
                        if (ncp == 0x200D || ncp == 0x20E3 || IsEmojiModifier(ncp)) complex = true;
                    }
                }

                if (!complex && cp > 0x7F && !IsCjk(cp) && ColorEmoji.HasColorGlyph(cp)) {
                    EmojiBitmap emoji = ColorEmoji.GetImage(cp, fontSize);
                    if (emoji != null) {
                        TextPointer start = run.ContentStart.GetPositionAtOffset(i, LogicalDirection.Forward);
                        TextPointer end = run.ContentStart.GetPositionAtOffset(i + seqLen, LogicalDirection.Forward);
                        if (start != null && end != null) {
                            Rect r1 = start.GetCharacterRect(LogicalDirection.Forward);
                            Rect r2 = end.GetCharacterRect(LogicalDirection.Forward);
                            double lineH = r1.Height;
                            if (lineH <= 0) lineH = fontSize * 1.32;
                            double width = r2.X - r1.X;
                            if (width <= 0) width = fontSize * 1.2;
                            // cover the monochrome outline with the note paper color.
                            dc.DrawRectangle(background, null, new Rect(r1.X, r1.Y, width, lineH));
                            double scale = 2.0;
                            double drawW = emoji.Image.PixelWidth / scale;
                            double drawH = emoji.Image.PixelHeight / scale;
                            double dx = r1.X + emoji.Bounds.Left - 2.0 / scale;
                            double dy = r1.Y + (lineH - emoji.Bounds.Height) / 2.0 - 2.0 / scale;
                            dc.DrawImage(emoji.Image, new Rect(dx, dy, drawW, drawH));
                        }
                    }
                }
                i += len;
            }
        }
    }
}
