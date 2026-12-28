using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;

namespace DesktopNote
{
    /// <summary>Data model for one free-layout text container.</summary>
    internal sealed class FreeCanvasBoxData
    {
        internal double Left;
        internal double Top;
        internal double Width;
        internal double Height;
        internal string Content;
    }

    /// <summary>Serializes free-layout containers to XML. Each container's rich text is stored as a XamlPackage (base64).</summary>
    internal static class FreeCanvasCodec
    {
        internal const double MinWidth = 60;
        internal const double MinHeight = 32;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        internal static string SaveDocument(FlowDocument doc)
        {
            if (doc == null) return "";
            try {
                using (var ms = new MemoryStream()) {
                    var tr = new TextRange(doc.ContentStart, doc.ContentEnd);
                    tr.Save(ms, DataFormats.XamlPackage, true);
                    return Convert.ToBase64String(ms.ToArray());
                }
            }
            catch {
                return "";
            }
        }

        internal static void LoadDocument(FlowDocument doc, string base64)
        {
            if (doc == null) return;
            doc.Blocks.Clear();
            doc.Blocks.Add(new Paragraph());
            if (string.IsNullOrEmpty(base64)) return;
            try {
                byte[] bytes = Convert.FromBase64String(base64);
                using (var ms = new MemoryStream(bytes)) {
                    var tr = new TextRange(doc.ContentStart, doc.ContentEnd);
                    tr.Load(ms, DataFormats.XamlPackage);
                }
            }
            catch {
                doc.Blocks.Clear();
                doc.Blocks.Add(new Paragraph());
            }
        }

        internal static string Serialize(IEnumerable<FreeCanvasBoxData> boxes)
        {
            var root = new XElement("FreeCanvas", new XAttribute("Version", "1"));
            if (boxes != null) {
                foreach (FreeCanvasBoxData b in boxes) {
                    if (b == null) continue;
                    root.Add(new XElement("Box",
                        new XAttribute("x", b.Left.ToString("R", Inv)),
                        new XAttribute("y", b.Top.ToString("R", Inv)),
                        new XAttribute("w", b.Width.ToString("R", Inv)),
                        new XAttribute("h", b.Height.ToString("R", Inv)),
                        new XAttribute("c", b.Content ?? "")));
                }
            }
            return root.ToString(SaveOptions.DisableFormatting);
        }

        internal static bool TryDeserialize(string xml, out List<FreeCanvasBoxData> boxes)
        {
            boxes = new List<FreeCanvasBoxData>();
            if (string.IsNullOrWhiteSpace(xml)) return false;
            try {
                XElement root = XElement.Parse(xml);
                if (root == null || root.Name.LocalName != "FreeCanvas") return false;
                foreach (XElement el in root.Elements("Box")) {
                    double x = 0, y = 0, w = 180, h = 50;
                    if (!double.TryParse((string)el.Attribute("x"), NumberStyles.Float, Inv, out x)) x = 0;
                    if (!double.TryParse((string)el.Attribute("y"), NumberStyles.Float, Inv, out y)) y = 0;
                    if (!double.TryParse((string)el.Attribute("w"), NumberStyles.Float, Inv, out w) || w <= 0) w = 180;
                    if (!double.TryParse((string)el.Attribute("h"), NumberStyles.Float, Inv, out h) || h <= 0) h = 50;
                    var box = new FreeCanvasBoxData();
                    box.Left = x;
                    box.Top = y;
                    box.Width = Math.Max(MinWidth, w);
                    box.Height = Math.Max(MinHeight, h);
                    box.Content = (string)el.Attribute("c") ?? "";
                    boxes.Add(box);
                }
                return true;
            }
            catch {
                boxes.Clear();
                return false;
            }
        }
    }

    /// <summary>A draggable, resizable text container shown in free-layout mode.</summary>
    internal sealed class FreeCanvasItem
    {
        internal readonly Border Root;
        internal readonly RichTextBox Editor;
        internal readonly FreeCanvasBoxData Model;

        private readonly Canvas host;
        private readonly Action changed;
        private readonly Action<FreeCanvasItem> activateRequested;
        private readonly Action<FreeCanvasItem> deleteRequested;
        private readonly Grid rootGrid;
        private readonly Border dragBar;
        private readonly TextBlock closeButton;
        private readonly Thumb[] thumbs = new Thumb[8];
        private readonly Brush accentBrush;
        private readonly Brush accentDarkBrush;
        private bool loading;
        private bool dragging;
        private Point dragStartPoint;
        private double dragStartLeft;
        private double dragStartTop;

        internal FreeCanvasItem(Canvas host, FreeCanvasBoxData data, Action changed,
            Action<FreeCanvasItem> activateRequested, Action<FreeCanvasItem> deleteRequested, Action openFormatWindow, string deleteTooltip)
        {
            this.host = host;
            this.Model = data;
            this.changed = changed;
            this.activateRequested = activateRequested;
            this.deleteRequested = deleteRequested;
            if (this.Model.Width < FreeCanvasCodec.MinWidth) this.Model.Width = FreeCanvasCodec.MinWidth;
            if (this.Model.Height < FreeCanvasCodec.MinHeight) this.Model.Height = FreeCanvasCodec.MinHeight;
            accentBrush = MakeFrozenBrush(Color.FromRgb(0x4A, 0x90, 0xD9));
            accentDarkBrush = MakeFrozenBrush(Color.FromRgb(0x2F, 0x6F, 0xB5));

            loading = true;

            Root = new Border {
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Width = this.Model.Width,
                Height = this.Model.Height
            };
            Canvas.SetLeft(Root, this.Model.Left);
            Canvas.SetTop(Root, this.Model.Top);

            rootGrid = new Grid();
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Root.Child = rootGrid;

            dragBar = new Border {
                Background = MakeFrozenBrush(Color.FromArgb(110, 0x4A, 0x90, 0xD9)),
                Cursor = Cursors.SizeAll,
                Opacity = 0
            };
            Grid.SetRow(dragBar, 0);
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var grip = new TextBlock {
                Text = "⋮⋮",
                FontSize = 9,
                Foreground = accentDarkBrush,
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            barGrid.Children.Add(grip);
            closeButton = new TextBlock {
                Text = "×",
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = accentDarkBrush,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = deleteTooltip,
                Margin = new Thickness(5, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            Grid.SetColumn(closeButton, 1);
            barGrid.Children.Add(closeButton);
            dragBar.Child = barGrid;
            rootGrid.Children.Add(dragBar);

            Editor = new RichTextBox {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(3, 1, 3, 2),
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                IsInactiveSelectionHighlightEnabled = true,
                ContextMenu = null
            };
            Grid.SetRow(Editor, 1);
            rootGrid.Children.Add(Editor);

            var pStyle = new Style(typeof(Paragraph));
            pStyle.Setters.Add(new Setter(Block.MarginProperty, new Thickness(0)));
            Editor.Resources.Add(typeof(Paragraph), pStyle);
            Editor.Document.PagePadding = new Thickness(0);
            Editor.Document.Blocks.Clear();
            Editor.Document.Blocks.Add(new Paragraph());
            if (!string.IsNullOrEmpty(this.Model.Content))
                FreeCanvasCodec.LoadDocument(Editor.Document, this.Model.Content);
            Editor.Document.PagePadding = new Thickness(0);

            AddThumbs();

            Root.MouseEnter += delegate { UpdateChrome(); };
            Root.MouseLeave += delegate { UpdateChrome(); };
            Root.PreviewMouseRightButtonDown += delegate(object s, MouseButtonEventArgs e) {
                e.Handled = true;
                if (openFormatWindow != null) openFormatWindow();
            };
            Editor.GotKeyboardFocus += delegate {
                ActivateItem();
                UpdateChrome();
            };
            Editor.LostKeyboardFocus += delegate { UpdateChrome(); };
            Editor.TextChanged += delegate {
                if (!loading) RaiseChanged();
            };
            Editor.PreviewKeyDown += Editor_PreviewKeyDown;

            dragBar.MouseLeftButtonDown += DragBar_MouseLeftButtonDown;
            dragBar.MouseMove += DragBar_MouseMove;
            dragBar.MouseLeftButtonUp += DragBar_MouseLeftButtonUp;
            closeButton.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) {
                e.Handled = true;
                if (deleteRequested != null) deleteRequested(this);
            };

            loading = false;
            UpdateChrome();
        }

        private static Brush MakeFrozenBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private void AddThumbs()
        {
            AddThumb(0, -1, -1, HorizontalAlignment.Left, VerticalAlignment.Top, Cursors.SizeNWSE);
            AddThumb(1, 0, -1, HorizontalAlignment.Center, VerticalAlignment.Top, Cursors.SizeNS);
            AddThumb(2, 1, -1, HorizontalAlignment.Right, VerticalAlignment.Top, Cursors.SizeNESW);
            AddThumb(3, -1, 0, HorizontalAlignment.Left, VerticalAlignment.Center, Cursors.SizeWE);
            AddThumb(4, 1, 0, HorizontalAlignment.Right, VerticalAlignment.Center, Cursors.SizeWE);
            AddThumb(5, -1, 1, HorizontalAlignment.Left, VerticalAlignment.Bottom, Cursors.SizeNESW);
            AddThumb(6, 0, 1, HorizontalAlignment.Center, VerticalAlignment.Bottom, Cursors.SizeNS);
            AddThumb(7, 1, 1, HorizontalAlignment.Right, VerticalAlignment.Bottom, Cursors.SizeNWSE);
        }

        private void AddThumb(int index, int hSign, int vSign, HorizontalAlignment ha, VerticalAlignment va, Cursor cursor)
        {
            double left = ha == HorizontalAlignment.Left ? -4 : 0;
            double right = ha == HorizontalAlignment.Right ? -4 : 0;
            double top = va == VerticalAlignment.Top ? -4 : 0;
            double bottom = va == VerticalAlignment.Bottom ? -4 : 0;
            var thumb = new Thumb {
                Width = 7,
                Height = 7,
                Background = accentBrush,
                BorderBrush = accentDarkBrush,
                BorderThickness = new Thickness(1),
                Cursor = cursor,
                Visibility = Visibility.Collapsed,
                HorizontalAlignment = ha,
                VerticalAlignment = va,
                Margin = new Thickness(left, top, right, bottom)
            };
            Grid.SetRowSpan(thumb, 2);
            int hs = hSign;
            int vs = vSign;
            thumb.DragDelta += delegate(object s, DragDeltaEventArgs e) {
                ResizeBy(hs, vs, e.HorizontalChange, e.VerticalChange);
            };
            thumb.DragCompleted += delegate { RaiseChanged(); };
            thumbs[index] = thumb;
            rootGrid.Children.Add(thumb);
        }

        internal void ApplyTextStyle(FontFamily fontFamily, double fontSize, Brush foreground)
        {
            if (fontFamily != null) Editor.FontFamily = fontFamily;
            if (!double.IsNaN(fontSize) && fontSize > 0) Editor.FontSize = fontSize;
            if (foreground != null) {
                Editor.Foreground = foreground;
                Editor.CaretBrush = foreground;
            }
        }

        internal void FocusEditor()
        {
            Editor.Dispatcher.BeginInvoke(new Action(delegate {
                try {
                    Editor.Focus();
                    Editor.CaretPosition = Editor.Document.ContentEnd;
                }
                catch { }
            }), DispatcherPriority.Input);
        }

        private void ActivateItem()
        {
            if (activateRequested != null) activateRequested(this);
        }

        internal void UpdateChrome()
        {
            bool show = Root.IsMouseOver || Editor.IsKeyboardFocused || dragging;
            Root.BorderBrush = show ? accentBrush : Brushes.Transparent;
            dragBar.Opacity = show ? 1 : 0;
            closeButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < thumbs.Length; i++) {
                if (thumbs[i] != null) thumbs[i].Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void RaiseChanged()
        {
            if (changed != null) changed();
        }

        private void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.C) {
                if (!Editor.Selection.IsEmpty) {
                    try { Clipboard.SetText(FormulaCodec.StripAllHidden(Editor.Selection.Text)); }
                    catch { }
                }
                e.Handled = true;
            }
            else if (e.Key == Key.X) {
                if (!Editor.Selection.IsEmpty) {
                    try { Clipboard.SetText(FormulaCodec.StripAllHidden(Editor.Selection.Text)); }
                    catch { }
                    Editor.Selection.Text = "";
                }
                e.Handled = true;
            }
            else if (e.Key == Key.V) {
                try {
                    if (Clipboard.ContainsText()) {
                        string txt = FormulaCodec.StripAllHidden(Clipboard.GetText());
                        Editor.Selection.Text = txt;
                        TextPointer end = Editor.Selection.End;
                        Editor.Selection.Select(end, end);
                    }
                }
                catch { }
                e.Handled = true;
            }
        }

        private void DragBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            ActivateItem();
            dragging = true;
            dragStartPoint = e.GetPosition(host);
            dragStartLeft = Model.Left;
            dragStartTop = Model.Top;
            dragBar.CaptureMouse();
            e.Handled = true;
        }

        private void DragBar_MouseMove(object sender, MouseEventArgs e)
        {
            if (!dragging) return;
            Point p = e.GetPosition(host);
            double nl = dragStartLeft + (p.X - dragStartPoint.X);
            double nt = dragStartTop + (p.Y - dragStartPoint.Y);
            if (nl < 0) nl = 0;
            if (nt < 0) nt = 0;
            Model.Left = nl;
            Model.Top = nt;
            ApplyLayout();
        }

        private void DragBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            dragBar.ReleaseMouseCapture();
            e.Handled = true;
            RaiseChanged();
        }

        private void ResizeBy(int hSign, int vSign, double dx, double dy)
        {
            if (hSign != 0) {
                if (hSign > 0) {
                    Model.Width += dx;
                    if (Model.Width < FreeCanvasCodec.MinWidth) Model.Width = FreeCanvasCodec.MinWidth;
                }
                else {
                    double newWidth = Model.Width - dx;
                    if (newWidth < FreeCanvasCodec.MinWidth) newWidth = FreeCanvasCodec.MinWidth;
                    double newLeft = Model.Left + Model.Width - newWidth;
                    if (newLeft < 0) newLeft = 0;
                    Model.Left = newLeft;
                    Model.Width = newWidth;
                }
            }
            if (vSign != 0) {
                if (vSign > 0) {
                    Model.Height += dy;
                    if (Model.Height < FreeCanvasCodec.MinHeight) Model.Height = FreeCanvasCodec.MinHeight;
                }
                else {
                    double newHeight = Model.Height - dy;
                    if (newHeight < FreeCanvasCodec.MinHeight) newHeight = FreeCanvasCodec.MinHeight;
                    double newTop = Model.Top + Model.Height - newHeight;
                    if (newTop < 0) newTop = 0;
                    Model.Top = newTop;
                    Model.Height = newHeight;
                }
            }
            ApplyLayout();
        }

        internal void ApplyLayout()
        {
            Canvas.SetLeft(Root, Model.Left);
            Canvas.SetTop(Root, Model.Top);
            Root.Width = Math.Max(FreeCanvasCodec.MinWidth, Model.Width);
            Root.Height = Math.Max(FreeCanvasCodec.MinHeight, Model.Height);
        }

        internal bool IsEffectivelyEmpty()
        {
            string t = new TextRange(Editor.Document.ContentStart, Editor.Document.ContentEnd).Text;
            if (!string.IsNullOrWhiteSpace(t)) return false;
            return !HasEmbeddedContent(Editor.Document);
        }

        private static bool HasEmbeddedContent(FlowDocument doc)
        {
            foreach (Block b in doc.Blocks) {
                if (HasEmbeddedBlock(b)) return true;
            }
            return false;
        }

        private static bool HasEmbeddedBlock(Block b)
        {
            if (b is BlockUIContainer) return true;
            var p = b as Paragraph;
            if (p != null) return HasEmbeddedInlines(p.Inlines);
            var list = b as List;
            if (list != null) {
                foreach (ListItem li in list.ListItems) {
                    foreach (Block lb in li.Blocks) if (HasEmbeddedBlock(lb)) return true;
                }
            }
            var section = b as Section;
            if (section != null) {
                foreach (Block sb in section.Blocks) if (HasEmbeddedBlock(sb)) return true;
            }
            var table = b as Table;
            if (table != null) {
                foreach (TableRowGroup rg in table.RowGroups) {
                    foreach (TableRow row in rg.Rows) {
                        foreach (TableCell cell in row.Cells) {
                            foreach (Block cb in cell.Blocks) if (HasEmbeddedBlock(cb)) return true;
                        }
                    }
                }
            }
            return false;
        }

        private static bool HasEmbeddedInlines(InlineCollection inlines)
        {
            foreach (Inline inline in inlines) {
                if (inline is InlineUIContainer) return true;
                var span = inline as Span;
                if (span != null && HasEmbeddedInlines(span.Inlines)) return true;
            }
            return false;
        }
    }

    /// <summary>Manages the free-layout canvas for one note window.</summary>
    internal sealed class FreeCanvasController
    {
        private readonly Canvas canvas;
        private readonly RichTextBox mainEditor;
        private readonly Action changed;
        private readonly Action openFormatWindow;
        private readonly List<FreeCanvasItem> items = new List<FreeCanvasItem>();
        private readonly string deleteTooltip;
        private FreeCanvasItem activeItem;
        private int zCounter = 1;
        private bool modeActive;

        internal bool ModeActive { get { return modeActive; } }
        internal int ItemCount { get { return items.Count; } }

        internal FreeCanvasController(Canvas canvas, RichTextBox mainEditor, Action changed, Action openFormatWindow)
        {
            this.canvas = canvas;
            this.mainEditor = mainEditor;
            this.changed = changed;
            this.openFormatWindow = openFormatWindow;
            deleteTooltip = Res("free_canvas_delete", "删除文本框 / Delete text box");
            if (canvas != null) {
                if (canvas.Background == null) canvas.Background = Brushes.Transparent;
                canvas.MouseLeftButtonDown += Canvas_MouseLeftButtonDown;
                canvas.ContextMenuOpening += Canvas_ContextMenuOpening;
            }
        }

        private static string Res(string key, string fallback)
        {
            try {
                ResourceDictionary res = App.Res;
                if (res != null) {
                    object o = res[key];
                    string s = o as string;
                    if (s != null) return s;
                }
            }
            catch { }
            return fallback;
        }

        internal bool TryEnterWithData(string data)
        {
            List<FreeCanvasBoxData> boxes;
            if (!FreeCanvasCodec.TryDeserialize(data, out boxes)) return false;
            ShowMode(boxes);
            return true;
        }

        internal void EnterWithSingleBoxFromMain()
        {
            if (mainEditor != null) mainEditor.Visibility = Visibility.Hidden;
            if (canvas != null) {
                canvas.Visibility = Visibility.Visible;
                canvas.UpdateLayout();
            }
            double cw = canvas != null ? canvas.ActualWidth : 0;
            double ch = canvas != null ? canvas.ActualHeight : 0;
            if (double.IsNaN(cw) || double.IsInfinity(cw) || cw <= 0) cw = 260;
            if (double.IsNaN(ch) || double.IsInfinity(ch) || ch <= 0) ch = 140;
            double w = Math.Max(180, cw - 28);
            double h = Math.Max(70, ch - 28);
            var box = new FreeCanvasBoxData {
                Left = 12,
                Top = 12,
                Width = w,
                Height = h,
                Content = mainEditor != null ? FreeCanvasCodec.SaveDocument(mainEditor.Document) : ""
            };
            var boxes = new List<FreeCanvasBoxData>();
            boxes.Add(box);
            ShowMode(boxes);
        }

        private void ShowMode(List<FreeCanvasBoxData> boxes)
        {
            ClearItems();
            modeActive = true;
            zCounter = 1;
            if (mainEditor != null) mainEditor.Visibility = Visibility.Hidden;
            if (canvas != null) canvas.Visibility = Visibility.Visible;
            if (boxes != null) {
                foreach (FreeCanvasBoxData box in boxes) AddItem(box);
            }
        }

        private FreeCanvasItem AddItem(FreeCanvasBoxData data)
        {
            var item = new FreeCanvasItem(canvas, data, OnItemChanged, OnItemActivated, OnItemDeleted, openFormatWindow, deleteTooltip);
            if (mainEditor != null) item.ApplyTextStyle(mainEditor.FontFamily, mainEditor.FontSize, mainEditor.Foreground);
            items.Add(item);
            panelAdd(item);
            Panel.SetZIndex(item.Root, zCounter++);
            item.UpdateChrome();
            return item;
        }

        private void panelAdd(FreeCanvasItem item)
        {
            canvas.Children.Add(item.Root);
        }

        internal FreeCanvasItem CreateNewBoxAt(Point p, bool focus)
        {
            if (!modeActive) return null;
            double x = p.X;
            double y = p.Y;
            if (x < 0) x = 0;
            if (y < 0) y = 0;
            var data = new FreeCanvasBoxData { Left = x, Top = y, Width = 180, Height = 56, Content = "" };
            FreeCanvasItem item = AddItem(data);
            OnItemActivated(item);
            if (focus) item.FocusEditor();
            RaiseChanged();
            return item;
        }

        private void OnItemChanged()
        {
            if (modeActive) RaiseChanged();
        }

        private void RaiseChanged()
        {
            if (changed != null) changed();
        }

        private void OnItemActivated(FreeCanvasItem item)
        {
            if (item == null) return;
            activeItem = item;
            Panel.SetZIndex(item.Root, ++zCounter);
            foreach (FreeCanvasItem other in items) other.UpdateChrome();
            item.UpdateChrome();
        }

        private void OnItemDeleted(FreeCanvasItem item)
        {
            if (!modeActive || item == null) return;
            canvas.Children.Remove(item.Root);
            items.Remove(item);
            if (activeItem == item) activeItem = null;
            RaiseChanged();
        }

        private void Canvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!modeActive) return;
            if (e.ChangedButton != MouseButton.Left) return;
            if (!ReferenceEquals(e.OriginalSource, canvas)) return;
            Point p = e.GetPosition(canvas);
            CreateNewBoxAt(p, true);
            e.Handled = true;
        }

        private void Canvas_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (!modeActive) return;
            e.Handled = true;
            if (openFormatWindow != null) openFormatWindow();
        }

        private List<FreeCanvasItem> GetSortedItems()
        {
            List<FreeCanvasItem> sorted = new List<FreeCanvasItem>(items);
            sorted.Sort(delegate(FreeCanvasItem a, FreeCanvasItem b) {
                int c = a.Model.Top.CompareTo(b.Model.Top);
                if (c == 0) c = a.Model.Left.CompareTo(b.Model.Left);
                return c;
            });
            return sorted;
        }

        internal string SerializeToXml()
        {
            var models = new List<FreeCanvasBoxData>();
            foreach (FreeCanvasItem item in items) {
                item.Model.Content = FreeCanvasCodec.SaveDocument(item.Editor.Document);
                models.Add(item.Model);
            }
            return FreeCanvasCodec.Serialize(models);
        }

        internal string GetPlainText()
        {
            List<FreeCanvasItem> sorted = GetSortedItems();
            var sb = new StringBuilder();
            foreach (FreeCanvasItem item in sorted) {
                string t = new TextRange(item.Editor.Document.ContentStart, item.Editor.Document.ContentEnd).Text;
                t = FormulaCodec.StripAllHidden(t);
                if (string.IsNullOrEmpty(t)) continue;
                if (sb.Length > 0) sb.AppendLine();
                sb.Append(t);
            }
            return sb.ToString();
        }

        internal void ExitAndMerge()
        {
            if (!modeActive) return;
            List<FreeCanvasItem> sorted = GetSortedItems();
            if (mainEditor != null) {
                mainEditor.Document.Blocks.Clear();
                foreach (FreeCanvasItem item in sorted) {
                    if (item.IsEffectivelyEmpty()) continue;
                    var blocks = new List<Block>();
                    foreach (Block b in item.Editor.Document.Blocks) blocks.Add(b);
                    foreach (Block b in blocks) {
                        item.Editor.Document.Blocks.Remove(b);
                        mainEditor.Document.Blocks.Add(b);
                    }
                }
                if (mainEditor.Document.Blocks.Count == 0)
                    mainEditor.Document.Blocks.Add(new Paragraph());
                mainEditor.Visibility = Visibility.Visible;
            }
            ClearItems();
            if (canvas != null) canvas.Visibility = Visibility.Collapsed;
            modeActive = false;
        }

        private void ClearItems()
        {
            if (canvas != null) canvas.Children.Clear();
            items.Clear();
            activeItem = null;
        }
    }
}
