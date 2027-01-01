using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Linq;
using System.Xml.Linq;
using System.IO;

namespace DesktopNote
{
    public partial class Win_Format : RoundedWindow
    {
        public MainWindow MainWin;

        public RichTextBox RTB_Main
        {
            get { return (RichTextBox)GetValue(RTB_MainProperty); }
            set { SetValue(RTB_MainProperty, value); }
        }
        public static readonly DependencyProperty RTB_MainProperty =
            DependencyProperty.Register("RTB_Main", typeof(RichTextBox), typeof(Win_Format), new PropertyMetadata(null));


        public Win_Format(MainWindow mainwin)
        {
            InitializeComponent();
            UpdateTargets(mainwin);
        }

        public void UpdateTargets(MainWindow mainwin)
        {
            MainWin = mainwin;
            RichTextBox activeEditor = mainwin != null ? mainwin.GetFreeCanvasTargetEditor() : null;
            RTB_Main = activeEditor ?? (mainwin != null ? mainwin.RTB_Main : null);
        }

        private bool IsFreeCanvasActive
        {
            get { return MainWin != null && MainWin.IsFreeCanvasModeActive(); }
        }

        private void ForEachFreeCanvasEditor(Action<RichTextBox> action)
        {
            if (!IsFreeCanvasActive || action == null) return;
            foreach (RichTextBox editor in MainWin.GetFreeCanvasEditors()) action(editor);
        }

        private static void ApplyToWholeDocument(RichTextBox editor, DependencyProperty property, object value)
        {
            if (editor == null || editor.Document == null) return;
            var range = new TextRange(editor.Document.ContentStart, editor.Document.ContentEnd);
            range.ApplyPropertyValue(property, value);
        }

        private void ApplyFontColor(Color color)
        {
            var brush = new SolidColorBrush(color);
            if (RTB_Main != null && !RTB_Main.Selection.IsEmpty) {
                RTB_Main.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, brush);
                return;
            }
            if (IsFreeCanvasActive) {
                ForEachFreeCanvasEditor(delegate(RichTextBox editor) {
                    editor.Foreground = brush;
                    editor.CaretBrush = brush;
                    ApplyToWholeDocument(editor, TextElement.ForegroundProperty, brush);
                });
                if (MainWin.RTB_Main != null) {
                    MainWin.RTB_Main.Foreground = brush;
                    MainWin.RTB_Main.CaretBrush = brush;
                }
                MainWin.CurrentSetting.FontColor = color;
                return;
            }
            if (RTB_Main != null) {
                RTB_Main.Foreground = brush;
                RTB_Main.CaretBrush = brush;
                MainWin.CurrentSetting.FontColor = color;
            }
        }

        private void ApplyBackColor(Color color)
        {
            var brush = new SolidColorBrush(color);
            if (RTB_Main != null && !RTB_Main.Selection.IsEmpty) {
                RTB_Main.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, brush);
                return;
            }
            if (IsFreeCanvasActive) {
                ForEachFreeCanvasEditor(delegate(RichTextBox editor) {
                    editor.Background = brush;
                });
                if (MainWin.RTB_Main != null) MainWin.RTB_Main.Background = brush;
                MainWin.CurrentSetting.BackColor = color;
                return;
            }
            if (RTB_Main != null) {
                RTB_Main.Background = brush;
                MainWin.CurrentSetting.BackColor = color;
            }
        }

        private void AdjustWholeNoteFontSize(double delta)
        {
            if (MainWin == null) return;
            ForEachFreeCanvasEditor(delegate(RichTextBox editor) {
                double current = (!double.IsNaN(editor.FontSize) && editor.FontSize > 0) ? editor.FontSize : 12;
                double next = current + delta;
                if (next < 1) next = 1;
                editor.FontSize = next;
                ApplyToWholeDocument(editor, TextElement.FontSizeProperty, next);
            });
            if (MainWin.RTB_Main != null && !double.IsNaN(MainWin.RTB_Main.FontSize) && MainWin.RTB_Main.FontSize > 0) {
                double next = MainWin.RTB_Main.FontSize + delta;
                if (next < 1) next = 1;
                MainWin.RTB_Main.FontSize = next;
            }
        }

        private void FB1_Loaded(object sender, RoutedEventArgs e)
        {
            //remove margin in ColorPicker for better looks
            var cp = (Xceed.Wpf.Toolkit.ColorPicker)CP_Paper.Content;
            ((Grid)((ContentControl)cp.Template.FindName("PART_ColorPickerToggleButton", cp)).Content).Margin = new Thickness(0);
            cp = (Xceed.Wpf.Toolkit.ColorPicker)CP_Font.Content;
            ((Grid)((ContentControl)cp.Template.FindName("PART_ColorPickerToggleButton", cp)).Content).Margin = new Thickness(0);
            cp = (Xceed.Wpf.Toolkit.ColorPicker)CP_Back.Content;
            ((Grid)((ContentControl)cp.Template.FindName("PART_ColorPickerToggleButton", cp)).Content).Margin = new Thickness(0);
        }

        private void FB1_FadingIn(object sender, RoutedEventArgs e)
        {
            //initialize values
            LoadValues();
        }

        /// <summary>
        /// Manually refresh control values.
        /// </summary>
        internal void LoadValues()
        {
            WinAPI.BringToTop(this);
            if (CB_DoubleClickEdit != null) CB_DoubleClickEdit.IsChecked = MainWin.CurrentSetting.DoubleClickEdit;
            if (CB_FreeCanvasMode != null) CB_FreeCanvasMode.IsChecked = MainWin.CurrentSetting.FreeCanvasMode;
            SyncUndockShortcut();
            if (CB_UndockShortcutOnly != null) CB_UndockShortcutOnly.IsChecked = MainWin.CurrentSetting.UndockShortcutOnly;
            SyncModuleControls();
            //load filename
            WTB_FileName.Text = MainWin.CurrentSetting.Doc_FileName;
            //load paper color
            ((Xceed.Wpf.Toolkit.ColorPicker)CP_Paper.Content).SelectedColor = MainWin.CurrentSetting.PaperColor;

            RichTextBox selectionBox = RTB_Main;
            if (selectionBox != null && !selectionBox.Selection.IsEmpty) {
                //load font
                if (selectionBox.Selection.GetPropertyValue(TextElement.FontFamilyProperty) is FontFamily caretfont)
                    App.FormatWindow.CB_Font.SelectedValue = caretfont.Source;
                else //multiple fonts
                    App.FormatWindow.CB_Font.SelectedIndex = -1;
                App.FormatWindow.CB_Font.ToolTip = (string)App.Res["tooltip_font_selection"];
                //load font color
                var fontcolorpicker = (Xceed.Wpf.Toolkit.ColorPicker)App.FormatWindow.CP_Font.Content;
                if (selectionBox.Selection.GetPropertyValue(TextElement.ForegroundProperty) is SolidColorBrush caretfontcolor)
                    fontcolorpicker.SelectedColor = new Color?(caretfontcolor.Color);
                else fontcolorpicker.SelectedColor = null;
                //load back color
                var backcolorpicker = (Xceed.Wpf.Toolkit.ColorPicker)App.FormatWindow.CP_Back.Content;
                if (selectionBox.Selection.GetPropertyValue(TextElement.BackgroundProperty) is SolidColorBrush caretbackcolor)
                    backcolorpicker.SelectedColor = new Color?(caretbackcolor.Color);
                else backcolorpicker.SelectedColor = null;
            }
            else {
                //load global font
                App.FormatWindow.CB_Font.SelectedValue = MainWin.CurrentSetting.Font;
                App.FormatWindow.CB_Font.ToolTip = (string)App.Res["tooltip_font_default"];
                //load global font color
                ((Xceed.Wpf.Toolkit.ColorPicker)App.FormatWindow.CP_Font.Content).SelectedColor = MainWin.CurrentSetting.FontColor;
                //load global back color
                ((Xceed.Wpf.Toolkit.ColorPicker)App.FormatWindow.CP_Back.Content).SelectedColor = MainWin.CurrentSetting.BackColor;
            }
        }

        /// <summary>Reflect the Excel/global-rate module switch of the current note.</summary>
        internal void SyncModuleControls()
        {
            bool enabled = MainWin != null && MainWin.IsExcelRateEnabled;
            if (CB_ExcelRateModule != null) CB_ExcelRateModule.IsChecked = enabled;
            if (Btn_Formula != null) Btn_Formula.IsEnabled = enabled;
            if (CB_DoubleClickEdit != null) CB_DoubleClickEdit.IsEnabled = enabled;
        }

        private bool undockShortcutLoading;

        private void PopulateUndockShortcuts()
        {
            if (CB_UndockShortcut == null || CB_UndockShortcut.Items.Count > 0) return;
            undockShortcutLoading = true;
            AddShortcutItem((string)App.Res["shortcut_none"], "");
            foreach (string sc in new[] { "Alt+1", "Alt+2", "Alt+3", "Alt+4", "Alt+5", "Alt+Q", "Alt+W", "Alt+E", "Alt+R",
                                           "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8" }) {
                AddShortcutItem(sc, sc);
            }
            undockShortcutLoading = false;
        }

        private void AddShortcutItem(string label, string value)
        {
            CB_UndockShortcut.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        }

        private void SyncUndockShortcut()
        {
            if (CB_UndockShortcut == null || MainWin == null) return;
            PopulateUndockShortcuts();
            undockShortcutLoading = true;
            string current = MainWin.CurrentSetting.UndockShortcut ?? "";
            CB_UndockShortcut.SelectedIndex = 0;
            for (int i = 0; i < CB_UndockShortcut.Items.Count; i++) {
                ComboBoxItem item = CB_UndockShortcut.Items[i] as ComboBoxItem;
                if (item != null && string.Equals((string)(item.Tag ?? ""), current, StringComparison.OrdinalIgnoreCase)) {
                    CB_UndockShortcut.SelectedIndex = i;
                    break;
                }
            }
            undockShortcutLoading = false;
        }

        private void UndockShortcut_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (undockShortcutLoading || MainWin == null) return;
            ComboBoxItem item = CB_UndockShortcut.SelectedItem as ComboBoxItem;
            string value = item != null ? (string)(item.Tag ?? "") : "";
            if (!MainWin.SetUndockShortcut(value)) {
                Helpers.MsgBox("msgbox_hotkey_unavailable");
                SyncUndockShortcut();
            }
            else if (CB_UndockShortcutOnly != null) {
                // 以当前设置为准同步勾选状态
                CB_UndockShortcutOnly.IsChecked = MainWin.CurrentSetting.UndockShortcutOnly;
            }
        }

        private void UndockShortcutOnly_Click(object sender, RoutedEventArgs e)
        {
            if (MainWin == null) return;
            MainWin.SetUndockShortcutOnly(CB_UndockShortcutOnly.IsChecked == true);
        }

        private void ExcelRateModule_Click(object sender, RoutedEventArgs e)
        {
            bool enabled = CB_ExcelRateModule.IsChecked == true;
            if (enabled && MainWin != null && (MainWin.IsFreeCanvasModeActive() || MainWin.CurrentSetting.FreeCanvasMode)) {
                Helpers.MsgBox("msgbox_free_canvas_excel_conflict");
                CB_ExcelRateModule.IsChecked = MainWin.CurrentSetting.ExcelRateEnabled;
                return;
            }
            if (MainWin == null) return;
            if (!ExcelRateModule.SetEnabledFor(MainWin, enabled)) {
                Helpers.MsgBox("msgbox_free_canvas_excel_conflict");
            }
            CB_ExcelRateModule.IsChecked = MainWin.CurrentSetting.ExcelRateEnabled;
            SyncModuleControls();
        }

        #region Menu Events
        private void ColorChange(object sender, RoutedPropertyChangedEventArgs<Color?> e)
        {
            if (e.NewValue.HasValue && sender is Xceed.Wpf.Toolkit.ColorPicker cp && cp.IsOpen) {
                switch (((ContentControl)cp.Parent).Name) {
                    case "CP_Font":
                        ApplyFontColor(e.NewValue.Value);
                        break;
                    case "CP_Back":
                        ApplyBackColor(e.NewValue.Value);
                        break;
                    case "CP_Paper":
                        MainWin.Rec_BG.Fill = new SolidColorBrush(e.NewValue.Value);
                        MainWin.CurrentSetting.PaperColor = e.NewValue.Value;
                        break;
                }
            }
        }

        internal void ToggleStrike(object sender, RoutedEventArgs e)
        {
            //strike-through
            dynamic tdc = RTB_Main.Selection.GetPropertyValue(Inline.TextDecorationsProperty);
            if (tdc == DependencyProperty.UnsetValue || tdc.Count > 0)
                tdc = null;
            else
                tdc = TextDecorations.Strikethrough;
            RTB_Main.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, tdc);
        }

        internal void ToggleHighlight(object sender, RoutedEventArgs e)
        {
            if (RTB_Main.Selection.GetPropertyValue(TextElement.BackgroundProperty) is SolidColorBrush)
                RTB_Main.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, null);
            else {
                RTB_Main.Selection.ApplyPropertyValue(TextElement.ForegroundProperty, new SolidColorBrush(Colors.Black));
                RTB_Main.Selection.ApplyPropertyValue(TextElement.BackgroundProperty, new SolidColorBrush(Colors.Yellow));
            }
        }

        internal void IncreaseSize(object sender, RoutedEventArgs e)
        {
            if (RTB_Main == null) return;
            if (RTB_Main.Selection.IsEmpty) {
                if (IsFreeCanvasActive) AdjustWholeNoteFontSize(1);
                else RTB_Main.FontSize += 1;
            }
            else {
                var img = RTB_Main.Selection.Start.GetNextContextPosition(LogicalDirection.Forward)?.GetImageElement();
                if (img != null) {
                    var startW = double.IsNaN(img.Width) ? img.ActualWidth : img.Width;
                    var startH = double.IsNaN(img.Height) ? img.ActualHeight : img.Height;
                    img.VerticalAlignment = VerticalAlignment.Bottom;
                    img.HorizontalAlignment = HorizontalAlignment.Left;
                    img.Width = startW * 1.1;
                    img.Height = startH * 1.1;
                }
                else
                    EditingCommands.IncreaseFontSize.Execute(null, RTB_Main);
            }
        }

        internal void DecreaseSize(object sender, RoutedEventArgs e)
        {
            if (RTB_Main == null) return;
            if (RTB_Main.Selection.IsEmpty) {
                if (IsFreeCanvasActive) AdjustWholeNoteFontSize(-1);
                else if (RTB_Main.FontSize > 1) RTB_Main.FontSize -= 1;
            }
            else {
                var img = RTB_Main.Selection.Start.GetNextContextPosition(LogicalDirection.Forward)?.GetImageElement();
                if (img != null) {
                    var startW = double.IsNaN(img.Width) ? img.ActualWidth : img.Width;
                    var startH = double.IsNaN(img.Height) ? img.ActualHeight : img.Height;
                    img.VerticalAlignment = VerticalAlignment.Bottom;
                    img.HorizontalAlignment = HorizontalAlignment.Left;
                    img.Width = startW * 0.9;
                    img.Height = startH * 0.9;
                }
                else
                    EditingCommands.DecreaseFontSize.Execute(null, RTB_Main);
            }
        }

        internal void PasteAsText(object sender, RoutedEventArgs e)
        {
            var txt = Clipboard.GetText();
            RTB_Main.CaretPosition.InsertTextInRun(txt);
            var newpos = RTB_Main.CaretPosition.GetPositionAtOffset(txt.Length);
            if (newpos != null) RTB_Main.CaretPosition = newpos;
        }

        private RichTextBox GetClipboardTarget()
        {
            if (IsFreeCanvasActive) return MainWin != null ? MainWin.GetFreeCanvasTargetEditor() : null;
            return RTB_Main;
        }

        private void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            RichTextBox target = GetClipboardTarget();
            if (target == null) return;
            if (IsFreeCanvasActive) {
                if (target.Selection.IsEmpty) return;
                string text;
                try { text = FormulaCodec.StripAllHidden(target.Selection.Text); }
                catch { text = target.Selection.Text; }
                try { Clipboard.SetDataObject(text, true); }
                catch { try { Clipboard.SetText(text); } catch { } }
                return;
            }
            ApplicationCommands.Copy.Execute(null, target);
        }

        private void CutButton_Click(object sender, RoutedEventArgs e)
        {
            RichTextBox target = GetClipboardTarget();
            if (target == null) return;
            if (IsFreeCanvasActive) {
                if (target.Selection.IsEmpty) return;
                string text;
                try { text = FormulaCodec.StripAllHidden(target.Selection.Text); }
                catch { text = target.Selection.Text; }
                try { Clipboard.SetDataObject(text, true); }
                catch { try { Clipboard.SetText(text); } catch { } }
                target.Selection.Text = "";
                return;
            }
            ApplicationCommands.Cut.Execute(null, target);
        }

        private void PasteButton_Click(object sender, RoutedEventArgs e)
        {
            RichTextBox target = GetClipboardTarget();
            if (target == null) return;
            if (IsFreeCanvasActive) {
                if (!Clipboard.ContainsText()) return;
                string text = FormulaCodec.StripAllHidden(Clipboard.GetText());
                target.Selection.Text = text;
                TextPointer end = target.Selection.End;
                target.Selection.Select(end, end);
                target.Focus();
                return;
            }
            ApplicationCommands.Paste.Execute(null, target);
        }

        internal void Find(object sender, RoutedEventArgs e)
        {
            FadeOut();
            if (MainWin != null) MainWin.ToggleSearchPanel();
        }

        internal void Formula(object sender, RoutedEventArgs e)
        {
            if (MainWin == null || !MainWin.IsExcelRateEnabled) return;
            FadeOut();
            MainWin.OpenFormulaEditor();
        }

        internal void AddPartition(object sender, RoutedEventArgs e)
        {
            FadeOut();
            MainWin.AddPartition();
        }

        internal void ClosePartition(object sender, RoutedEventArgs e)
        {
            FadeOut();
            MainWin.ClosePartition();
        }

        internal void NarrowPartition(object sender, RoutedEventArgs e)
        {
            FadeOut();
            MainWin.AdjustPartitionWidth(-1);
        }

        internal void WidenPartition(object sender, RoutedEventArgs e)
        {
            FadeOut();
            MainWin.AdjustPartitionWidth(1);
        }

        #endregion

        private void CB_Font_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (App.FormatWindow.Opacity == 1 && e.AddedItems.Count == 1) {
                var mi = (ComboBoxItem)e.AddedItems[0];

                if (RTB_Main != null && !RTB_Main.Selection.IsEmpty) //only change selected
                    RTB_Main.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, mi.FontFamily);
                else if (IsFreeCanvasActive) //自由排版模式：无选区时调整整篇笔记的字体
                {
                    ForEachFreeCanvasEditor(delegate(RichTextBox editor) {
                        editor.FontFamily = mi.FontFamily;
                        ApplyToWholeDocument(editor, TextElement.FontFamilyProperty, mi.FontFamily);
                    });
                    if (MainWin.RTB_Main != null) MainWin.RTB_Main.FontFamily = mi.FontFamily;
                    MainWin.CurrentSetting.Font = mi.FontFamily.Source;
                }
                else //change default
                {
                    if (RTB_Main != null) RTB_Main.FontFamily = mi.FontFamily;
                    if (MainWin != null) MainWin.CurrentSetting.Font = mi.FontFamily.Source;
                }
            }
        }

        private void Button_Options_Click(object sender, RoutedEventArgs e)
        {
            FadeOut();
            new Win_Options(MainWin).FadeIn();
        }

        private void Button_NewNote_Click(object sender, RoutedEventArgs e)
        {
            Helpers.NewNote(MainWin.CurrentSetting);
            Close();
        }

        private void Button_Close_Click(object sender, RoutedEventArgs e)
        {
            switch (Helpers.MsgBox("msgbox_delete_confirm", button: MessageBoxButton.YesNoCancel, image: MessageBoxImage.Exclamation)) {
                case MessageBoxResult.Yes:
                    File.Delete(MainWin.CurrentSetting.Doc_Location);
                    File.Delete(MainWin.CurrentSetting.Bak_Location);
                    File.Delete(MainWin.CurrentSetting.Doc_Location + ".bak");
                    File.Delete(MainWin.CurrentSetting.Doc_Location + ".tmp");
                    Setting.NoteList.Remove(MainWin.CurrentSetting.Doc_Location);
                    MainWin.Close(true); FadeOut(); break;
                case MessageBoxResult.No:
                    Setting.NoteList.Remove(MainWin.CurrentSetting.Doc_Location);
                    MainWin.Close(true); FadeOut(); break;
                default:
                    return;
            }

            //exit app if all windows are closed
            if (App.MainWindows.Count == 0) App.Quit();
        }

        private void Button_OpenNote_Click(object sender, RoutedEventArgs e)
        {
            var path = Helpers.OpenFileDialog(this, false, MainWin.CurrentSetting.Doc_Location);
            if (path == null) return;

            Helpers.OpenNote(path)?.Show();
            Close();
        }

        private void Button_Exit_Click(object sender, RoutedEventArgs e)
        {
            App.Quit();
        }
        
        private void WTB_FileName_TextChanged(object sender, TextChangedEventArgs e)
        {
            var dir = Path.GetDirectoryName(MainWin.CurrentSetting.Doc_Location);
            MainWin.CurrentSetting.Doc_Location = (string.IsNullOrEmpty(dir) ? dir : dir + @"\") + WTB_FileName.Text;
        }

        private void DoubleClickEdit_Click(object sender, RoutedEventArgs e)
        {
            MainWin.CurrentSetting.DoubleClickEdit = CB_DoubleClickEdit.IsChecked == true;
            MainWin.TriggerAutoSave();
        }

        private void FreeCanvasMode_Click(object sender, RoutedEventArgs e)
        {
            bool enabled = CB_FreeCanvasMode.IsChecked == true;
            if (enabled && MainWin != null && MainWin.IsExcelRateEnabled) {
                Helpers.MsgBox("msgbox_free_canvas_excel_conflict");
                CB_FreeCanvasMode.IsChecked = MainWin.CurrentSetting.FreeCanvasMode;
                return;
            }
            MainWin.SetFreeCanvasMode(enabled);
        }
    }
}
