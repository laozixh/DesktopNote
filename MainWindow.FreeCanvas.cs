using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;

namespace DesktopNote
{
    public partial class MainWindow
    {
        private void FreeCanvas_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 容器内部右键由容器/文本编辑器自己处理；只有画布空白处才直接打开格式窗口
            FreeCanvasController controller = GetFreeCanvasController();
            if (controller != null && controller.ModeActive && controller.IsSourceInsideItem(e.OriginalSource))
                return;
            ShowFormatWindowFromCanvas();
            e.Handled = true;
        }

        private FreeCanvasController freeCanvasController;
        private bool freeCanvasDeactivatedHooked;

        private FreeCanvasController GetFreeCanvasController()
        {
            if (freeCanvasController == null && FreeCanvas != null && RTB_Main != null) {
                freeCanvasController = new FreeCanvasController(FreeCanvas, RTB_Main, TriggerAutoSave, ShowFormatWindowFromCanvas);
                freeCanvasController.AttachScrollViewer(FreeCanvasScroll);
                if (!freeCanvasDeactivatedHooked) {
                    freeCanvasDeactivatedHooked = true;
                    Deactivated += delegate {
                        if (freeCanvasController != null) freeCanvasController.ClearAllSelections();
                    };
                }
            }
            return freeCanvasController;
        }

        private void FreeCanvasScroll_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            FreeCanvasController controller = GetFreeCanvasController();
            if (controller != null) controller.UpdateCanvasSize();
        }

        private void FreeCanvasScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            FreeCanvasController controller = GetFreeCanvasController();
            if (controller != null) controller.UpdateCanvasSize();
        }

        private void FreeCanvasScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (FreeCanvasScroll == null) return;
            e.Handled = true;
            double target = FreeCanvasScroll.VerticalOffset - (e.Delta / 120.0) * 60.0;
            if (target < 0) target = 0;
            double max = FreeCanvasScroll.ScrollableHeight;
            if (target > max) target = max;
            FreeCanvasScroll.ScrollToVerticalOffset(target);
        }

        private void ShowFormatWindowFromCanvas()
        {
            if (App.FormatWindow == null) return;
            App.FormatWindow.UpdateTargets(this);
            App.FormatWindow.FadeIn();
            if (App.FormatWindow.Opacity == 1) App.FormatWindow.LoadValues();
        }

        private void Win_Main_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left) {
                FreeCanvasController controller = GetFreeCanvasController();
                if (controller != null && controller.ModeActive)
                    controller.ClearSelectionsOutside(e.OriginalSource);
            }
            if (e.ChangedButton == MouseButton.Left && App.FormatWindow != null && App.FormatWindow.Opacity == 1)
                App.FormatWindow.FadeOut();
        }

        internal bool IsAnyFreeCanvasEditorFocused()
        {
            FreeCanvasController controller = GetFreeCanvasController();
            if (controller == null || !controller.ModeActive) return false;
            foreach (RichTextBox editor in controller.GetEditors()) {
                if (editor.IsKeyboardFocusWithin) return true;
            }
            return false;
        }

        internal bool IsFreeCanvasModeActive()
        {
            FreeCanvasController controller = GetFreeCanvasController();
            return controller != null && controller.ModeActive;
        }

        internal bool IsExcelRateEnabled
        {
            get { return CurrentSetting != null && CurrentSetting.ExcelRateEnabled; }
        }

        internal RichTextBox GetFreeCanvasTargetEditor()
        {
            FreeCanvasController controller = GetFreeCanvasController();
            if (controller == null || !controller.ModeActive) return null;
            if (controller.ActiveEditor != null) return controller.ActiveEditor;
            List<RichTextBox> editors = controller.GetEditors();
            return editors.Count > 0 ? editors[editors.Count - 1] : null;
        }

        internal List<RichTextBox> GetFreeCanvasEditors()
        {
            FreeCanvasController controller = GetFreeCanvasController();
            if (controller == null || !controller.ModeActive) return new List<RichTextBox>();
            return controller.GetEditors();
        }

        internal void SetFreeCanvasMode(bool enabled)
        {
            if (enabled && IsExcelRateEnabled) return;
            FreeCanvasController controller = GetFreeCanvasController();
            if (controller == null) return;
            if (enabled == CurrentSetting.FreeCanvasMode && controller.ModeActive == enabled) return;
            if (enabled) {
                CancelFormulaEditing();
                if (App.FormatWindow != null && App.FormatWindow.Opacity == 1) App.FormatWindow.FadeOut();
                string mainHash = ComputeFreeCanvasBaseHash();
                bool loaded = false;
                if (!string.IsNullOrEmpty(CurrentSetting.FreeCanvasData) &&
                    string.Equals(CurrentSetting.FreeCanvasBaseHash, mainHash, StringComparison.OrdinalIgnoreCase)) {
                    loaded = controller.TryEnterWithData(CurrentSetting.FreeCanvasData);
                }
                if (!loaded) controller.EnterWithSingleBoxFromMain();
                if (FreeCanvasScroll != null) FreeCanvasScroll.ScrollToTop();
                CurrentSetting.FreeCanvasBaseHash = mainHash;
                CurrentSetting.FreeCanvasMode = true;
                SyncFreeCanvasForSave();
                TriggerAutoSave();
                if (App.FormatWindow != null) App.FormatWindow.UpdateTargets(this);
                UpdateSearchHighlights(false);
            }
            else {
                string data = controller.SerializeToXml();
                controller.ExitAndMerge();
                CurrentSetting.FreeCanvasData = data;
                CurrentSetting.FreeCanvasBaseHash = ComputeFreeCanvasBaseHash();
                CurrentSetting.FreeCanvasMode = false;
                RTB_Main.Focus();
                if (FormulaManager.Recalculate(this)) SaveCountDown = SaveCountDownValue;
                TriggerAutoSave();
                if (App.FormatWindow != null) App.FormatWindow.UpdateTargets(this);
                UpdateSearchHighlights(false);
            }
        }

        internal void InitializeFreeCanvasFromSetting()
        {
            if (!CurrentSetting.FreeCanvasMode) return;
            // 旧版本可能把全局 Excel 开关和自由排版模式同时设为开启；
            // 按笔记迁移时优先保留自由排版模式，并关闭该笔记的 Excel 模式。
            if (CurrentSetting.ExcelRateEnabled) CurrentSetting.ExcelRateEnabled = false;
            FreeCanvasController controller = GetFreeCanvasController();
            if (controller == null) return;
            bool loaded = !string.IsNullOrEmpty(CurrentSetting.FreeCanvasData) &&
                          controller.TryEnterWithData(CurrentSetting.FreeCanvasData);
            if (!loaded) controller.EnterWithSingleBoxFromMain();
            if (string.IsNullOrEmpty(CurrentSetting.FreeCanvasBaseHash))
                CurrentSetting.FreeCanvasBaseHash = ComputeFreeCanvasBaseHash();
            UpdateSearchHighlights(false);
        }

        internal void SyncFreeCanvasForSave()
        {
            if (freeCanvasController != null && freeCanvasController.ModeActive)
                CurrentSetting.FreeCanvasData = freeCanvasController.SerializeToXml();
        }

        internal string GetFreeCanvasBackupText()
        {
            if (freeCanvasController != null && freeCanvasController.ModeActive)
                return freeCanvasController.GetPlainText();
            return null;
        }

        private string ComputeFreeCanvasBaseHash()
        {
            string text = "";
            if (RTB_Main != null && RTB_Main.Document != null) {
                text = new TextRange(RTB_Main.Document.ContentStart, RTB_Main.Document.ContentEnd).Text;
                text = FormulaCodec.StripAllHidden(text);
            }
            using (SHA256 sha = SHA256.Create()) {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
