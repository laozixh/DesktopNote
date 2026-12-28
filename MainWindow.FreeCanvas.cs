using System;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;

namespace DesktopNote
{
    public partial class MainWindow
    {
        private void FreeCanvas_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 在画布空白处右键也能打开格式/模式窗口，方便关闭自由排版模式
            ShowFormatWindowFromCanvas();
            e.Handled = true;
        }

        private FreeCanvasController freeCanvasController;

        private FreeCanvasController GetFreeCanvasController()
        {
            if (freeCanvasController == null && FreeCanvas != null && RTB_Main != null) {
                freeCanvasController = new FreeCanvasController(FreeCanvas, RTB_Main, TriggerAutoSave, ShowFormatWindowFromCanvas);
            }
            return freeCanvasController;
        }

        private void ShowFormatWindowFromCanvas()
        {
            if (App.FormatWindow == null) return;
            App.FormatWindow.UpdateTargets(this);
            App.FormatWindow.FadeIn();
            if (App.FormatWindow.Opacity == 1) App.FormatWindow.LoadValues();
        }

        internal void SetFreeCanvasMode(bool enabled)
        {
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
                CurrentSetting.FreeCanvasBaseHash = mainHash;
                CurrentSetting.FreeCanvasMode = true;
                SyncFreeCanvasForSave();
                TriggerAutoSave();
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
            }
        }

        internal void InitializeFreeCanvasFromSetting()
        {
            if (!CurrentSetting.FreeCanvasMode) return;
            FreeCanvasController controller = GetFreeCanvasController();
            if (controller == null) return;
            bool loaded = !string.IsNullOrEmpty(CurrentSetting.FreeCanvasData) &&
                          controller.TryEnterWithData(CurrentSetting.FreeCanvasData);
            if (!loaded) controller.EnterWithSingleBoxFromMain();
            if (string.IsNullOrEmpty(CurrentSetting.FreeCanvasBaseHash))
                CurrentSetting.FreeCanvasBaseHash = ComputeFreeCanvasBaseHash();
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
