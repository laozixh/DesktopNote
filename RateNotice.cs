using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace DesktopNote
{
    /// <summary>
    /// Small borderless notification shown at the bottom-right corner whenever an exchange-rate
    /// update runs, so the user can see which API actually answered.
    /// </summary>
    internal static class RateNotice
    {
        private static Window current;
        private static DispatcherTimer closeTimer;

        internal static void Show(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            Application app = Application.Current;
            if (app == null) return;
            Action show = delegate { ShowOnUiThread(message); };
            if (app.Dispatcher.CheckAccess()) show();
            else app.Dispatcher.BeginInvoke(show);
        }

        private static void ShowOnUiThread(string message)
        {
            CloseCurrent();

            Window window = new Window();
            window.WindowStyle = WindowStyle.None;
            window.AllowsTransparency = true;
            window.ShowInTaskbar = false;
            window.Topmost = true;
            window.ShowActivated = false;
            window.ResizeMode = ResizeMode.NoResize;
            window.SizeToContent = SizeToContent.Height;
            window.Width = 360;
            window.Background = Brushes.Transparent;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Opacity = 0;

            Border border = new Border();
            border.Background = new SolidColorBrush(Color.FromRgb(0x32, 0x32, 0x32));
            border.BorderBrush = new SolidColorBrush(Color.FromRgb(0xAA, 0xAA, 0xAA));
            border.BorderThickness = new Thickness(1);
            border.CornerRadius = new CornerRadius(6);
            border.Padding = new Thickness(12, 8, 12, 8);
            border.Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 8, Opacity = 0.5 };
            border.ToolTip = "点击关闭";
            border.MouseLeftButtonDown += delegate { CloseCurrent(); };

            TextBlock text = new TextBlock();
            text.Text = message;
            text.Foreground = Brushes.White;
            text.FontSize = 12;
            text.TextWrapping = TextWrapping.Wrap;
            border.Child = text;

            window.Content = border;
            window.Loaded += delegate {
                Rect work = SystemParameters.WorkArea;
                window.Left = work.Right - window.ActualWidth - 16;
                window.Top = work.Bottom - window.ActualHeight - 16;
                window.Opacity = 1;
            };

            current = window;
            closeTimer = new DispatcherTimer();
            closeTimer.Interval = TimeSpan.FromSeconds(10);
            closeTimer.Tick += delegate { CloseCurrent(); };
            closeTimer.Start();

            window.Show();
        }

        private static void CloseCurrent()
        {
            if (closeTimer != null) {
                closeTimer.Stop();
                closeTimer = null;
            }
            if (current != null) {
                Window w = current;
                current = null;
                try { w.Close(); } catch { }
            }
        }
    }
}
