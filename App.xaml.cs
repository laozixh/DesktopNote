using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Linq;
using System.Windows;
using System.Threading.Tasks;
using System.IO;
using System.Web.Script.Serialization;
using System.Net;
using System.Diagnostics;
using System.Reflection;

namespace DesktopNote
{
    public partial class App : Application
    {
        public static readonly string AppRootDir = AppDomain.CurrentDomain.BaseDirectory;
        public static Assembly Assembly => Assembly.GetExecutingAssembly();
        public static List<MainWindow> MainWindows = new List<MainWindow>();
        public static ResourceDictionary Res;
        public static Win_Format FormatWindow;
        public static Win_Search SearchWindow;
        public static Win_Options OptionsWindow;
        public static Win_Formula FormulaWindow;
        public static Rect CurrScrnRect;
        //internal const int MaxWindowCount = 2;//need to set this to 4 while debugging if you use live debug toolbar in vs2015.
        public const string MutexString = @"{39622D35-176E-453D-B1FD-E4EC1EAF31DC}";
        private System.Threading.Mutex mtx;
        public static Hardcodet.Wpf.TaskbarNotification.TaskbarIcon TrayIcon;

        [DllImport("shlwapi.dll")]
        private static extern bool PathIsNetworkPath(string pszPath);

        private void RunCheck(object sender1, StartupEventArgs e1)
        {
            //check if app is already running
            if (SingleInstance.CheckExist(MutexString, ref mtx)) {
                SingleInstance.SendNotifyMessage(SingleInstance.HWND_BROADCAST, SingleInstance.RegisteredWM, IntPtr.Zero, IntPtr.Zero);
                Current.Shutdown();
                return;
            }

            AppDomain.CurrentDomain.AssemblyResolve += (object sender, ResolveEventArgs e) => {
                var desiredAssembly = new AssemblyName(e.Name).Name;
                switch (desiredAssembly) {
                    case "Xceed.Wpf.Toolkit":
                    case "Hardcodet.Wpf.TaskbarNotification":
                        var ressourceName = "DesktopNote.Resources." + desiredAssembly + ".dll";
                        using (var stream = Assembly.GetManifestResourceStream(ressourceName)) {
                            byte[] assemblyData = new byte[stream.Length];
                            stream.Read(assemblyData, 0, assemblyData.Length);
                            return Assembly.Load(assemblyData);
                        }
                    default:
                        return null;
                }
            };

            //localization
            var lang = System.Threading.Thread.CurrentThread.CurrentCulture.Name.Substring(0, 2);
            //check if stringresources.lang exist
            bool langadded = false;
            var resourceName = Assembly.GetName().Name + ".g";
            var resourceManager = new System.Resources.ResourceManager(resourceName, Assembly);
            try {
                var resourceSet = resourceManager.GetResourceSet(System.Threading.Thread.CurrentThread.CurrentCulture, true, true);
                foreach (System.Collections.DictionaryEntry resource in resourceSet) {
                    if ((string)resource.Key == @"resources/stringresources." + lang + ".baml") {
                        var dict = new ResourceDictionary {
                            Source = new Uri(@"Resources\StringResources." + lang + ".xaml", UriKind.Relative)
                        };
                        Resources.MergedDictionaries.Add(dict);
                        langadded = true;
                        break;
                    }
                }
            }
            finally {
                resourceManager.ReleaseAllResources();
            }
            //set english as fallback language
            if (!langadded)
                Resources.MergedDictionaries.Add(new ResourceDictionary() { Source = new Uri(@"Resources\StringResources.en.xaml", UriKind.Relative) });

            // check for updates
            Task.Run(() => {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

                var localVer = Assembly.GetName().Version;
                var req = WebRequest.CreateHttp($@"https://api.github.com/repos/changbowen/{nameof(DesktopNote)}/releases/latest");
                req.ContentType = @"application/json; charset=utf-8";
                req.UserAgent = nameof(DesktopNote); // needed otherwise 403
                req.Timeout = 10000;
                using (var res = req.GetResponse())
                using (var stream = res.GetResponseStream())
                using (var reader = new StreamReader(stream, System.Text.Encoding.UTF8)) {
                    var dict = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
                    if (!dict.TryGetValue("tag_name", out var tagName)) return;
                    var remoteVer = Version.Parse(((string)tagName).TrimStart('v'));
                    if (localVer < remoteVer && MessageBox.Show(string.Format((string)Res["msgbox_new_version_avail"],
                        localVer, remoteVer), string.Empty, MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK) {
                        Process.Start(@"explorer", $@"https://github.com/changbowen/{nameof(DesktopNote)}/releases");
                    }
                }
            });

            //other run checks
            if (PathIsNetworkPath(AppDomain.CurrentDomain.BaseDirectory)) {
                Helpers.MsgBox("msgbox_run_from_network", button: MessageBoxButton.OK, image: MessageBoxImage.Exclamation);
                Current.Shutdown();
                return;
            }
            Res = Current.Resources;

            //live currency rates (yousheng186): formula variables and "570EUR兑 USA" conversion
            RateFeed.RatesChanged += OnRatesChanged;
            RateFeed.UpdateNotice += RateNotice.Show;
            ExcelRateModule.Initialize();
            RateFeed.Initialize(Path.Combine(AppRootDir, "rates_cache.json"));

            //load notes
            // 先把上一版本的设置合并过来：升级版本后首次启动时 user.config 还是全新的（NoteList 为空），
            // 如果等到窗口 Loaded 才调用 Setting.Upgrade()，这里读到的列表就是空的，会直接新建一条空白笔记。
            bool freshSettingsStore = Setting.UpgradeFlag;
            Setting.Upgrade();

            foreach (var path in Setting.NoteList.Cast<string>().ToArray()) {
                Helpers.OpenNote(path)?.Show();
            }

            if (MainWindows.Count == 0) {
                // 设置是全新的（升级/换路径后旧设置没能合并过来）但程序目录里还留着旧笔记文件时，
                // 恢复打开这些笔记，而不是直接打开一条新的空白笔记。
                if (!(freshSettingsStore && TryOpenNotesInAppRoot()))
                    Helpers.NewNote();
            }
            // 全局键鼠钩子改为按需安装：仅当存在已展开的停靠便签时安装，收起后卸载
            // （见 MainWindow.RefreshExpandedDockedNoteCache）。
        }

        /// <summary>
        /// 设置存储里没有笔记列表时（例如升级后旧设置没合并成功、整个程序文件夹被拷到别的路径），
        /// 尝试打开程序目录下已有的笔记内容文件，返回是否打开了至少一条。
        /// </summary>
        private static bool TryOpenNotesInAppRoot()
        {
            string[] files;
            try {
                files = Directory.GetFiles(AppRootDir, "DesktopNoteContent_*");
            }
            catch {
                return false;
            }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            bool opened = false;
            foreach (var file in files) {
                if (file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) continue;
                if (file.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) continue;
                if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                if (file.IndexOf(".corrupt-", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                try {
                    var win = Helpers.OpenNote(file);
                    if (win != null) {
                        win.Show();
                        opened = true;
                    }
                }
                catch { }
            }
            return opened;
        }

        private static void OnRatesChanged()
        {
            Application app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(new Action(delegate {
                foreach (MainWindow win in MainWindows.ToArray()) {
                    if (FormulaManager.Recalculate(win)) win.TriggerAutoSave();
                }
            }));
        }

        private static bool isQuitting;

        public async static void Quit()
        {
            if (isQuitting) return;
            isQuitting = true;

            // 只把当前打开的笔记补进 NoteList，不再根据当前窗口清空重建：
            // 本次启动时没加载成功的笔记仍留在列表里，下次启动还能再试一次，
            // 不会被一次退出永久丢掉（那样下次就只打开一条新笔记了）。
            foreach (var win in MainWindows.ToArray()) {
                if (win == null || win.CurrentSetting == null) continue;
                if (!Setting.NoteList.Contains(win.CurrentSetting.Doc_Location))
                    Setting.NoteList.Add(win.CurrentSetting.Doc_Location);
            }
            Setting.Save();

            foreach (var win in MainWindows.ToArray()) {
                await win.Close();
            }

            Current.Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            DesktopNote.MainWindow.UninstallOutsideClickDockHook();
            DesktopNote.MainWindow.UninstallEscapeHook();
            base.OnExit(e);
            mtx?.Close();
        }
    }
}
