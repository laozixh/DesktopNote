using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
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
        internal string Title = "";
        internal string Content = "";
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
            var root = new XElement("FreeCanvas", new XAttribute("Version", "2"));
            if (boxes != null) {
                foreach (FreeCanvasBoxData b in boxes) {
                    if (b == null) continue;
                    root.Add(new XElement("Box",
                        new XAttribute("x", b.Left.ToString("R", Inv)),
                        new XAttribute("y", b.Top.ToString("R", Inv)),
                        new XAttribute("w", b.Width.ToString("R", Inv)),
                        new XAttribute("h", b.Height.ToString("R", Inv)),
                        new XAttribute("t", b.Title ?? ""),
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
                    double x = 0, y = 0, w = 180, h = 0;
                    if (!double.TryParse((string)el.Attribute("x"), NumberStyles.Float, Inv, out x)) x = 0;
                    if (!double.TryParse((string)el.Attribute("y"), NumberStyles.Float, Inv, out y)) y = 0;
                    if (!double.TryParse((string)el.Attribute("w"), NumberStyles.Float, Inv, out w) || w <= 0) w = 180;
                    if (!double.TryParse((string)el.Attribute("h"), NumberStyles.Float, Inv, out h)) h = 0;
                    var box = new FreeCanvasBoxData();
                    box.Left = x;
                    box.Top = y;
                    box.Width = Math.Max(MinWidth, w);
                    box.Height = 0; // 高度由容器宽度和内容自动决定
                    box.Title = (string)el.Attribute("t") ?? "";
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

    /// <summary>A draggable, width-resizable text container shown in free-layout mode. Height is automatic.</summary>
    internal sealed class FreeCanvasItem
    {
        internal readonly Border Root;
        internal readonly RichTextBox Editor;
        internal readonly FreeCanvasBoxData Model;

        private readonly Canvas host;
        private readonly Action changed;
        private readonly Action<FreeCanvasItem> activateRequested;
        private readonly Action<FreeCanvasItem> deleteRequested;
        private readonly Action openFormatWindow;
        private readonly string deleteTooltip;
        private readonly Grid rootGrid;
        private readonly Border titleBar;
        private readonly TextBlock titleText;
        private readonly TextBox titleEditor;
        private readonly TextBlock closeButton;
        private readonly Border leftGrip;
        private readonly Border rightGrip;
        private readonly Brush accentBrush;
        private readonly Brush accentDarkBrush;
        private bool loading;
        private bool dragging;
        private bool dragMoved;
        private Point dragStartPoint;
        private double dragStartLeft;
        private double dragStartTop;
        private bool resizing;
        private bool resizeLeftEdge;
        private double resizeStartWidth;
        private double resizeStartLeft;
        private Point resizeStartPoint;
        private bool editingTitle;

        internal FreeCanvasItem(Canvas host, FreeCanvasBoxData data, Action changed,
            Action<FreeCanvasItem> activateRequested, Action<FreeCanvasItem> deleteRequested, Action openFormatWindow, string deleteTooltip)
        {
            this.host = host;
            this.Model = data;
            this.changed = changed;
            this.activateRequested = activateRequested;
            this.deleteRequested = deleteRequested;
            this.openFormatWindow = openFormatWindow;
            this.deleteTooltip = deleteTooltip;
            if (this.Model.Width < FreeCanvasCodec.MinWidth) this.Model.Width = FreeCanvasCodec.MinWidth;
            if (this.Model.Title == null) this.Model.Title = "";
            accentBrush = MakeFrozenBrush(Color.FromRgb(0x4A, 0x90, 0xD9));
            accentDarkBrush = MakeFrozenBrush(Color.FromRgb(0x2F, 0x6F, 0xB5));

            loading = true;

            Root = new Border {
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Width = this.Model.Width
                // 不设置 Height：高度随内容自动增长/缩短
            };
            Canvas.SetLeft(Root, this.Model.Left);
            Canvas.SetTop(Root, this.Model.Top);

            rootGrid = new Grid();
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.Child = rootGrid;

            // ---- 标题栏（拖动 + 双击编辑标题 + 单击全选内容） ----
            titleBar = new Border {
                Background = MakeFrozenBrush(Color.FromArgb(235, 0x2F, 0x6F, 0xB5)),
                Cursor = Cursors.SizeAll,
                MinHeight = 24,
                CornerRadius = new CornerRadius(3),
                Visibility = Visibility.Collapsed
            };
            Grid.SetRow(titleBar, 0);
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var grip = new TextBlock {
                Text = "⋮⋮",
                FontSize = 12,
                Foreground = Brushes.White,
                Margin = new Thickness(5, 0, 2, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            Grid.SetColumn(grip, 0);
            barGrid.Children.Add(grip);

            titleText = new TextBlock {
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3, 0, 3, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            };
            if (!string.IsNullOrEmpty(this.Model.Title)) titleText.Text = this.Model.Title;
            Grid.SetColumn(titleText, 1);
            barGrid.Children.Add(titleText);

            titleEditor = new TextBox {
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                CaretBrush = Brushes.White,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                Margin = new Thickness(3, 0, 3, 0),
                VerticalAlignment = VerticalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            Grid.SetColumn(titleEditor, 1);
            barGrid.Children.Add(titleEditor);

            closeButton = new TextBlock {
                Text = "×",
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = deleteTooltip,
                Margin = new Thickness(6, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            Grid.SetColumn(closeButton, 2);
            barGrid.Children.Add(closeButton);

            titleBar.Child = barGrid;
            rootGrid.Children.Add(titleBar);

            // ---- 文本编辑区 ----
            Editor = new RichTextBox {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(3, 1, 3, 2),
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                IsInactiveSelectionHighlightEnabled = true,
                ContextMenu = null
            };
            var searchLayer = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
            Grid.SetRow(searchLayer, 1);
            rootGrid.Children.Add(searchLayer);
            Grid.SetRow(Editor, 1);
            rootGrid.Children.Add(Editor);
            NoteSearch.Register(Editor, searchLayer);

            var pStyle = new Style(typeof(Paragraph));
            pStyle.Setters.Add(new Setter(Block.MarginProperty, new Thickness(0)));
            Editor.Resources.Add(typeof(Paragraph), pStyle);
            Editor.Document.PagePadding = new Thickness(0);
            Editor.Document.Blocks.Clear();
            Editor.Document.Blocks.Add(new Paragraph());
            if (!string.IsNullOrEmpty(this.Model.Content))
                FreeCanvasCodec.LoadDocument(Editor.Document, this.Model.Content);
            Editor.Document.PagePadding = new Thickness(0);

            BuildEditorContextMenu();
            EmojiAdorner.Ensure(Editor);

            // ---- 左右边框调整宽度（不显示 8 格手柄） ----
            leftGrip = CreateGrip(true);
            rightGrip = CreateGrip(false);

            Root.MouseEnter += delegate { UpdateChrome(); };
            Root.MouseLeave += delegate { UpdateChrome(); };
            Root.PreviewMouseRightButtonDown += delegate(object s, MouseButtonEventArgs e) {
                ActivateItem();
                e.Handled = true;
                if (openFormatWindow != null) openFormatWindow();
            };
            Editor.GotKeyboardFocus += delegate {
                ActivateItem();
                UpdateChrome();
            };
            Editor.LostKeyboardFocus += delegate {
                ClearSelection();
                UpdateChrome();
                ScheduleRemoveIfEmpty();
            };
            Editor.TextChanged += delegate {
                if (loading) return;
                UpdateChrome();
                RaiseChanged();
            };
            Editor.PreviewKeyDown += Editor_PreviewKeyDown;

            titleBar.PreviewMouseLeftButtonDown += TitleBar_PreviewMouseLeftButtonDown;
            titleBar.PreviewMouseMove += TitleBar_PreviewMouseMove;
            titleBar.PreviewMouseLeftButtonUp += TitleBar_PreviewMouseLeftButtonUp;
            titleBar.LostMouseCapture += delegate {
                if (dragging) {
                    dragging = false;
                    UpdateChrome();
                }
            };
            titleEditor.KeyDown += TitleEditor_KeyDown;
            titleEditor.LostKeyboardFocus += delegate { if (editingTitle) CommitTitle(); };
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

        private static bool IsDescendantOrSelf(DependencyObject ancestor, object source)
        {
            if (ancestor == null) return false;
            DependencyObject d = source as DependencyObject;
            while (d != null) {
                if (ReferenceEquals(d, ancestor)) return true;
                DependencyObject parent = null;
                try { parent = VisualTreeHelper.GetParent(d); }
                catch { }
                if (parent == null) {
                    try { parent = LogicalTreeHelper.GetParent(d); }
                    catch { }
                }
                d = parent;
            }
            return false;
        }

        private Border CreateGrip(bool left)
        {
            var grip = new Border {
                Width = 7,
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeWE,
                Visibility = Visibility.Collapsed,
                HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            Grid.SetRowSpan(grip, 2);
            Panel.SetZIndex(grip, 50);
            bool isLeft = left;
            grip.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { BeginResize(isLeft, s as Border, e); };
            grip.MouseMove += Grip_MouseMove;
            grip.MouseLeftButtonUp += Grip_MouseLeftButtonUp;
            grip.LostMouseCapture += delegate {
                if (resizing) {
                    resizing = false;
                    UpdateChrome();
                    RaiseChanged();
                }
            };
            rootGrid.Children.Add(grip);
            return grip;
        }

        private void BuildEditorContextMenu()
        {
            // 容器内右键统一打开格式窗口，不再弹出 WPF 默认/容器菜单
            Editor.ContextMenu = new ContextMenu();
            Editor.ContextMenuOpening += delegate(object s, ContextMenuEventArgs e) { e.Handled = true; };
            titleEditor.ContextMenu = new ContextMenu();
            titleEditor.ContextMenuOpening += delegate(object s, ContextMenuEventArgs e) { e.Handled = true; };

            Editor.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy,
                delegate(object s, ExecutedRoutedEventArgs e) { CopySelection(); e.Handled = true; },
                delegate(object s, CanExecuteRoutedEventArgs e) { e.CanExecute = !Editor.Selection.IsEmpty; e.Handled = true; }));
            Editor.CommandBindings.Add(new CommandBinding(ApplicationCommands.Cut,
                delegate(object s, ExecutedRoutedEventArgs e) { CutSelection(); e.Handled = true; },
                delegate(object s, CanExecuteRoutedEventArgs e) { e.CanExecute = !Editor.Selection.IsEmpty; e.Handled = true; }));
            Editor.CommandBindings.Add(new CommandBinding(ApplicationCommands.Paste,
                delegate(object s, ExecutedRoutedEventArgs e) { PasteClipboard(); e.Handled = true; },
                delegate(object s, CanExecuteRoutedEventArgs e) { e.CanExecute = Clipboard.ContainsText(); e.Handled = true; }));
            Editor.CommandBindings.Add(new CommandBinding(ApplicationCommands.SelectAll,
                delegate(object s, ExecutedRoutedEventArgs e) { Editor.SelectAll(); e.Handled = true; },
                delegate(object s, CanExecuteRoutedEventArgs e) { e.CanExecute = true; e.Handled = true; }));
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
                    Editor.CaretPosition = Editor.Document.ContentStart;
                }
                catch { }
            }), DispatcherPriority.Input);
        }

        internal void CommitPendingEdits()
        {
            if (editingTitle) CommitTitle();
        }

        private void ActivateItem()
        {
            if (activateRequested != null) activateRequested(this);
        }

        internal void ClearSelection()
        {
            try {
                if (Editor == null || Editor.Selection == null || Editor.Selection.IsEmpty) return;
                TextPointer caret = Editor.CaretPosition;
                Editor.Selection.Select(caret, caret);
            }
            catch { }
        }

        internal bool IsSourceInsideRoot(object source)
        {
            return IsDescendantOrSelf(Root, source);
        }

        internal void UpdateChrome()
        {
            bool hasContent = !IsEffectivelyEmpty();
            bool show = hasContent && (Root.IsMouseOver || Editor.IsKeyboardFocused || dragging || resizing || editingTitle);
            Root.BorderBrush = show ? accentBrush : Brushes.Transparent;
            string title = Model.Title ?? "";
            if (!editingTitle) {
                titleText.Text = string.IsNullOrEmpty(title)
                    ? Res("free_canvas_title_placeholder", "双击设置标题")
                    : title;
                titleText.FontWeight = string.IsNullOrEmpty(title) ? FontWeights.Normal : FontWeights.SemiBold;
                titleText.Opacity = string.IsNullOrEmpty(title) ? 0.8 : 1.0;
            }
            bool titleVisible = show || hasContent || !string.IsNullOrEmpty(title);
            titleBar.Visibility = titleVisible ? Visibility.Visible : Visibility.Collapsed;
            titleBar.Opacity = show ? 1.0 : (hasContent ? 0.88 : 0.65);
            closeButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            leftGrip.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            rightGrip.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RaiseChanged()
        {
            if (changed != null) changed();
        }

        private void ScheduleRemoveIfEmpty()
        {
            Editor.Dispatcher.BeginInvoke(new Action(delegate {
                if (IsEffectivelyEmpty() && string.IsNullOrEmpty(Model.Title) && !editingTitle && !Root.IsMouseOver) {
                    if (deleteRequested != null) deleteRequested(this);
                }
            }), DispatcherPriority.Background);
        }

        // ---- 复制 / 剪切 / 粘贴（纯文本，去掉隐藏公式标记） ----
        private void CopySelection()
        {
            if (Editor.Selection == null || Editor.Selection.IsEmpty) return;
            string text;
            try { text = FormulaCodec.StripAllHidden(Editor.Selection.Text); }
            catch { text = Editor.Selection.Text; }
            if (string.IsNullOrEmpty(text)) return;
            try { Clipboard.SetDataObject(text, true); }
            catch {
                try { Clipboard.SetText(text); } catch { }
            }
        }

        private void CutSelection()
        {
            if (Editor.Selection == null || Editor.Selection.IsEmpty) return;
            CopySelection();
            try { Editor.Selection.Text = ""; } catch { }
        }

        private void PasteClipboard()
        {
            try {
                if (!Clipboard.ContainsText()) return;
                string txt = FormulaCodec.StripAllHidden(Clipboard.GetText());
                Editor.Selection.Text = txt;
                TextPointer end = Editor.Selection.End;
                Editor.Selection.Select(end, end);
                Editor.Focus();
                UpdateChrome();
                RaiseChanged();
            }
            catch { }
        }

        private void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.C) {
                CopySelection();
                e.Handled = true;
            }
            else if (e.Key == Key.X) {
                CutSelection();
                e.Handled = true;
            }
            else if (e.Key == Key.V) {
                PasteClipboard();
                e.Handled = true;
            }
        }

        // ---- 标题栏：拖动/单击全选/双击编辑标题 ----
        private void TitleBar_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (IsDescendantOrSelf(closeButton, e.OriginalSource)) return;
            if (IsDescendantOrSelf(titleEditor, e.OriginalSource) || editingTitle) return;

            ActivateItem();
            if (e.ClickCount >= 2) {
                BeginTitleEdit();
                e.Handled = true;
                return;
            }
            dragging = true;
            dragMoved = false;
            dragStartPoint = e.GetPosition(host);
            dragStartLeft = Model.Left;
            dragStartTop = Model.Top;
            titleBar.CaptureMouse();
            e.Handled = true;
        }

        private void TitleBar_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!dragging) return;
            Point p = e.GetPosition(host);
            double dx = p.X - dragStartPoint.X;
            double dy = p.Y - dragStartPoint.Y;
            if (!dragMoved && Math.Abs(dx) < 3 && Math.Abs(dy) < 3) return;
            dragMoved = true;
            double nl = dragStartLeft + dx;
            double nt = dragStartTop + dy;
            if (nl < 0) nl = 0;
            if (nt < 0) nt = 0;
            Model.Left = nl;
            Model.Top = nt;
            ApplyLayout();
            UpdateChrome();
            RaiseChanged();
        }

        private void TitleBar_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!dragging) return;
            bool moved = dragMoved;
            dragging = false;
            dragMoved = false;
            if (titleBar.IsMouseCaptured) titleBar.ReleaseMouseCapture();
            e.Handled = true;
            if (moved) {
                RaiseChanged();
            }
            else {
                Editor.Dispatcher.BeginInvoke(new Action(delegate {
                    try {
                        Editor.Focus();
                        Editor.SelectAll();
                    }
                    catch { }
                }), DispatcherPriority.Input);
            }
            UpdateChrome();
        }

        private void BeginTitleEdit()
        {
            editingTitle = true;
            titleEditor.Text = Model.Title ?? "";
            titleText.Visibility = Visibility.Collapsed;
            titleEditor.Visibility = Visibility.Visible;
            titleEditor.Dispatcher.BeginInvoke(new Action(delegate {
                try {
                    titleEditor.Focus();
                    titleEditor.SelectAll();
                }
                catch { }
            }), DispatcherPriority.Input);
            UpdateChrome();
        }

        private void TitleEditor_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) {
                CommitTitle();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape) {
                CancelTitleEdit();
                e.Handled = true;
            }
        }

        private void CommitTitle()
        {
            if (!editingTitle) return;
            editingTitle = false;
            titleEditor.Visibility = Visibility.Collapsed;
            titleText.Visibility = Visibility.Visible;
            string title = (titleEditor.Text ?? "").Trim();
            if (!string.Equals(Model.Title, title, StringComparison.Ordinal)) {
                Model.Title = title;
                titleText.Text = title;
                RaiseChanged();
            }
            UpdateChrome();
        }

        private void CancelTitleEdit()
        {
            editingTitle = false;
            titleEditor.Visibility = Visibility.Collapsed;
            titleText.Visibility = Visibility.Visible;
            UpdateChrome();
        }

        // ---- 宽度调整：按左右边框拖动，高度自动 ----
        private void BeginResize(bool left, Border grip, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || grip == null) return;
            ActivateItem();
            resizing = true;
            resizeLeftEdge = left;
            resizeStartPoint = e.GetPosition(host);
            resizeStartWidth = Model.Width;
            resizeStartLeft = Model.Left;
            grip.CaptureMouse();
            e.Handled = true;
        }

        private void Grip_MouseMove(object sender, MouseEventArgs e)
        {
            if (!resizing) return;
            Point p = e.GetPosition(host);
            double dx = p.X - resizeStartPoint.X;
            double newWidth = resizeLeftEdge ? resizeStartWidth - dx : resizeStartWidth + dx;
            if (newWidth < FreeCanvasCodec.MinWidth) newWidth = FreeCanvasCodec.MinWidth;
            double newLeft = resizeStartLeft;
            if (resizeLeftEdge) {
                newLeft = resizeStartLeft + (resizeStartWidth - newWidth);
                if (newLeft < 0) {
                    newWidth += newLeft;
                    newLeft = 0;
                    if (newWidth < FreeCanvasCodec.MinWidth) newWidth = FreeCanvasCodec.MinWidth;
                }
            }
            Model.Width = newWidth;
            Model.Left = newLeft;
            ApplyLayout();
            RaiseChanged();
        }

        private void Grip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!resizing) return;
            resizing = false;
            var grip = sender as Border;
            if (grip != null && grip.IsMouseCaptured) grip.ReleaseMouseCapture();
            e.Handled = true;
            RaiseChanged();
            UpdateChrome();
        }

        internal void ApplyLayout()
        {
            Canvas.SetLeft(Root, Model.Left);
            Canvas.SetTop(Root, Model.Top);
            Root.Width = Math.Max(FreeCanvasCodec.MinWidth, Model.Width);
            Root.Height = double.NaN; // 自动高度
            Model.Height = 0;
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
        private ScrollViewer scrollViewer;
        private FreeCanvasItem activeItem;
        private Window ownerWindow;
        private bool canvasPressed;
        private bool canvasDragging;
        private Point canvasPressPoint;
        private Point canvasDragStartScreen;
        private double canvasWindowStartLeft;
        private double canvasWindowStartTop;
        private int zCounter = 1;
        private bool modeActive;

        internal bool ModeActive { get { return modeActive; } }
        internal int ItemCount { get { return items.Count; } }
        internal RichTextBox ActiveEditor { get { return activeItem != null ? activeItem.Editor : null; } }

        internal List<RichTextBox> GetEditors()
        {
            var list = new List<RichTextBox>();
            foreach (FreeCanvasItem item in items) list.Add(item.Editor);
            return list;
        }

        internal void ClearSelectionsOutside(object source)
        {
            foreach (FreeCanvasItem item in items) {
                if (source == null || !item.IsSourceInsideRoot(source)) item.ClearSelection();
            }
        }

        internal void ClearAllSelections()
        {
            foreach (FreeCanvasItem item in items) item.ClearSelection();
        }

        internal bool IsSourceInsideItem(object source)
        {
            DependencyObject d = source as DependencyObject;
            while (d != null && !ReferenceEquals(d, canvas)) {
                foreach (FreeCanvasItem item in items) {
                    if (ReferenceEquals(d, item.Root)) return true;
                }
                DependencyObject parent = null;
                try { parent = VisualTreeHelper.GetParent(d); }
                catch { }
                if (parent == null) {
                    try { parent = LogicalTreeHelper.GetParent(d); }
                    catch { }
                }
                d = parent;
            }
            return false;
        }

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
                canvas.MouseMove += Canvas_MouseMove;
                canvas.MouseLeftButtonUp += Canvas_MouseLeftButtonUp;
                canvas.LostMouseCapture += Canvas_LostMouseCapture;
                canvas.ContextMenuOpening += Canvas_ContextMenuOpening;
            }
        }

        internal void AttachScrollViewer(ScrollViewer sv)
        {
            scrollViewer = sv;
            if (modeActive) UpdateCanvasSize();
        }

        internal void UpdateCanvasSize()
        {
            if (canvas == null) return;
            double viewportW = 0;
            double viewportH = 0;
            if (scrollViewer != null) {
                viewportW = scrollViewer.ViewportWidth;
                viewportH = scrollViewer.ViewportHeight;
                if (double.IsNaN(viewportW) || double.IsInfinity(viewportW) || viewportW <= 0) viewportW = scrollViewer.ActualWidth;
                if (double.IsNaN(viewportH) || double.IsInfinity(viewportH) || viewportH <= 0) viewportH = scrollViewer.ActualHeight;
            }
            if (double.IsNaN(viewportW) || double.IsInfinity(viewportW) || viewportW <= 0) {
                double aw = canvas.ActualWidth;
                viewportW = (double.IsNaN(aw) || double.IsInfinity(aw) || aw <= 0) ? 260 : aw;
            }
            if (double.IsNaN(viewportH) || double.IsInfinity(viewportH) || viewportH <= 0) {
                double ah = canvas.ActualHeight;
                viewportH = (double.IsNaN(ah) || double.IsInfinity(ah) || ah <= 0) ? 300 : ah;
            }
            double maxBottom = 0;
            foreach (FreeCanvasItem item in items) {
                double h = item.Root.ActualHeight;
                if (double.IsNaN(h) || double.IsInfinity(h) || h < 0) h = 0;
                double bottom = item.Model.Top + h;
                if (bottom > maxBottom) maxBottom = bottom;
            }
            double wantedH = maxBottom + 80;
            if (wantedH < viewportH) wantedH = viewportH;
            if (wantedH < 100) wantedH = 100;
            if (viewportW < 100) viewportW = 100;
            if (Math.Abs(canvas.Width - viewportW) > 0.5) canvas.Width = viewportW;
            if (double.IsNaN(canvas.Height) || Math.Abs(canvas.Height - wantedH) > 0.5) canvas.Height = wantedH;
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
            if (scrollViewer != null) scrollViewer.UpdateLayout();
            UpdateCanvasSize();
            double cw = canvas != null ? canvas.ActualWidth : 0;
            if (scrollViewer != null && scrollViewer.ActualWidth > cw) cw = scrollViewer.ActualWidth;
            if (double.IsNaN(cw) || double.IsInfinity(cw) || cw <= 0) cw = 260;
            double w = Math.Max(180, cw - 28);
            var box = new FreeCanvasBoxData {
                Left = 12,
                Top = 12,
                Width = w,
                Height = 0,
                Title = "",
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
            UpdateCanvasSize();
        }

        private FreeCanvasItem AddItem(FreeCanvasBoxData data)
        {
            var item = new FreeCanvasItem(canvas, data, OnItemChanged, OnItemActivated, OnItemDeleted, openFormatWindow, deleteTooltip);
            if (mainEditor != null) {
                item.ApplyTextStyle(mainEditor.FontFamily, mainEditor.FontSize, mainEditor.Foreground);
                item.Editor.Background = mainEditor.Background;
            }
            items.Add(item);
            canvas.Children.Add(item.Root);
            item.Root.SizeChanged += delegate { if (modeActive) UpdateCanvasSize(); };
            Panel.SetZIndex(item.Root, zCounter++);
            item.UpdateChrome();
            if (modeActive) UpdateCanvasSize();
            return item;
        }

        internal FreeCanvasItem CreateNewBoxAt(Point p, bool focus)
        {
            if (!modeActive) return null;
            double x = p.X;
            double y = p.Y;
            if (x < 0) x = 0;
            if (y < 0) y = 0;
            var data = new FreeCanvasBoxData { Left = x, Top = y, Width = 180, Height = 0, Title = "", Content = "" };
            FreeCanvasItem item = AddItem(data);
            OnItemActivated(item);
            if (focus) item.FocusEditor();
            RaiseChanged();
            return item;
        }

        private void OnItemChanged()
        {
            if (modeActive) {
                UpdateCanvasSize();
                RaiseChanged();
            }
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
            NoteSearch.Unregister(item.Editor);
            canvas.Children.Remove(item.Root);
            items.Remove(item);
            if (activeItem == item) activeItem = null;
            UpdateCanvasSize();
            RaiseChanged();
        }

        private void RemoveEmptyItems()
        {
            var empty = new List<FreeCanvasItem>();
            foreach (FreeCanvasItem item in items) {
                if (item.IsEffectivelyEmpty() && string.IsNullOrEmpty(item.Model.Title)) empty.Add(item);
            }
            foreach (FreeCanvasItem item in empty) {
                NoteSearch.Unregister(item.Editor);
                canvas.Children.Remove(item.Root);
                items.Remove(item);
                if (activeItem == item) activeItem = null;
            }
            if (empty.Count > 0) UpdateCanvasSize();
        }

        private void Canvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!modeActive) return;
            if (e.ChangedButton != MouseButton.Left) return;
            if (!ReferenceEquals(e.OriginalSource, canvas)) return;
            RemoveEmptyItems();
            CreateNewBoxAt(e.GetPosition(canvas), true);
            e.Handled = true;
        }

        private static Point ScreenToDip(Visual visual, Point point)
        {
            if (visual == null) return point;
            try {
                Point screen = visual.PointToScreen(point);
                PresentationSource source = PresentationSource.FromVisual(visual);
                if (source != null && source.CompositionTarget != null)
                    return source.CompositionTarget.TransformFromDevice.Transform(screen);
                return screen;
            }
            catch {
                return point;
            }
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!canvasPressed || ownerWindow == null) return;
            Point screen = ScreenToDip(ownerWindow, e.GetPosition(ownerWindow));
            double dx = screen.X - canvasDragStartScreen.X;
            double dy = screen.Y - canvasDragStartScreen.Y;
            if (!canvasDragging) {
                if (Math.Abs(dx) < 3 && Math.Abs(dy) < 3) return;
                canvasDragging = true;
            }
            ownerWindow.Left = canvasWindowStartLeft + dx;
            ownerWindow.Top = canvasWindowStartTop + dy;
            e.Handled = true;
        }

        private void Canvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!canvasPressed) return;
            bool wasDragging = canvasDragging;
            Point pressPoint = canvasPressPoint;
            canvasPressed = false;
            canvasDragging = false;
            if (canvas != null && canvas.IsMouseCaptured) canvas.ReleaseMouseCapture();
            e.Handled = true;
            if (!wasDragging) {
                if (modeActive) CreateNewBoxAt(pressPoint, true);
            }
            else {
                RaiseChanged();
            }
        }

        private void Canvas_LostMouseCapture(object sender, MouseEventArgs e)
        {
            if (canvasPressed) {
                canvasPressed = false;
                canvasDragging = false;
            }
        }

        private void Canvas_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (!modeActive) return;
            if (e.OriginalSource != null && IsSourceInsideItem(e.OriginalSource)) return;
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
                item.CommitPendingEdits();
                if (item.IsEffectivelyEmpty() && string.IsNullOrEmpty(item.Model.Title)) continue;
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
            foreach (FreeCanvasItem item in items) NoteSearch.Unregister(item.Editor);
            if (canvas != null) canvas.Children.Clear();
            items.Clear();
            activeItem = null;
        }
    }
}
