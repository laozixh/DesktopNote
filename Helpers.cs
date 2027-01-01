using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using Size = System.Drawing.Size;
using System.Windows.Controls;

namespace DesktopNote
{
    public static class Helpers
    {
        public enum DockStatus { None, Docking, Left, Right, Top, Bottom }
        public static bool Docked(this DockStatus status) => (int)status > 1;

        internal static string OpenFileDialog(Window owner, bool save, string path = null, string filter = null)
        {
            if (owner == null || PresentationSource.FromVisual(owner) == null)
                throw new Exception("ShowDialog needs a loaded window to attach itself.");

            var dlg = new OpenFileDialog {
                Title = save ? (string)App.Res["menu_savenote"] : (string)App.Res["menu_opennote"],
                CheckFileExists = save ? false : true,
                CheckPathExists = save ? false : true,
            };
            dlg.Filter = filter ?? @"DesktopNote Content|*";
            if (!string.IsNullOrEmpty(path)) dlg.InitialDirectory = Path.GetDirectoryName(path);

            if (dlg.ShowDialog(owner) == true) return dlg.FileName;
            return null;
        }

        /// <summary>
        /// Wrapper around MessageBox.Show() with default app name as title. If resourceKey is passed, body will be ignored. Vice versa.
        /// </summary>
        internal static MessageBoxResult MsgBox(string resourceKey = null, string body = null, string title = null,
            MessageBoxButton button = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.Information)
        {
            if (title == null) title = (string)App.Res["desktopnote"];
            if (!string.IsNullOrWhiteSpace(resourceKey))
                return MessageBox.Show((string)App.Res[resourceKey], title, button, image);
            else
                return MessageBox.Show(body, title, button, image);
        }


        internal static MainWindow NewNote(Setting refSetting = null)
        {
            var win = new MainWindow(new Setting(Setting.NoteFlag.CreateNew, refSetting));
            win.Show();
            win.Top += 20d; win.Left += 20d;
            SaveNote(win);
            return win;
        }

        /// <summary>
        /// Perform checks before instantiating MainWindow.
        /// When path file exists, note will be loaded in a new window. If refSetting is passed, settings in note file will be ignored.
        /// When path file does not exist, a new note window will be created with the path specified.
        /// Returns null or MainWindow.
        /// </summary>
        internal static MainWindow OpenNote(string path, Setting refSetting = null)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));

            //open if exists. otherwise create
            if (File.Exists(path)) {
                //check if note is already loaded in another window
                var win = App.MainWindows.Find(w => w.CurrentSetting.Doc_Location == path);
                if (win != null) {
                    MsgBox("msgbox_file_already_opened", button: MessageBoxButton.OK, image: MessageBoxImage.Information);
                    win.UnDock(); win.Activate(); win.RTB_Main.Focus();
                    return null;
                }
                return new MainWindow(new Setting(Setting.NoteFlag.Existing, refSetting, path));
            }
            else
                return new MainWindow(new Setting(Setting.NoteFlag.CreateNew, refSetting, path));
        }

        internal static bool LoadNote(MainWindow win)
        {
            Monitor.Enter(win.lock_save);
            try {
                string path = win.CurrentSetting.Doc_Location;
                string error;
                if (TryLoadNoteFile(win, path, out error)) return true;

                //主文件损坏（例如断电/重启时数据未落盘导致全零）：先尝试上一版完整备份 .bak
                string bak = path + ".bak";
                string bakError;
                if (File.Exists(bak) && TryLoadNoteFile(win, bak, out bakError)) {
                    PreserveCorruptFile(path);
                    SaveNote(win);
                    MsgBox(body: string.Format((string)App.Res["msgbox_load_recovered"], path, bak),
                        title: (string)App.Res["msgbox_title_load_error"], button: MessageBoxButton.OK, image: MessageBoxImage.Information);
                    return true;
                }

                //再尝试纯文本备份 .txt
                string txt = win.CurrentSetting.Bak_Location;
                if (TryLoadTextBackup(win, txt)) {
                    PreserveCorruptFile(path);
                    PreserveCorruptFile(txt);
                    SaveNote(win);
                    MsgBox(body: string.Format((string)App.Res["msgbox_load_recovered_text"], path, txt),
                        title: (string)App.Res["msgbox_title_load_error"], button: MessageBoxButton.OK, image: MessageBoxImage.Information);
                    return true;
                }

                MsgBox(body: string.Format((string)App.Res["msgbox_load_error"], path, txt) + "\r\n\r\n" + error,
                    title: (string)App.Res["msgbox_title_load_error"], button: MessageBoxButton.OK, image: MessageBoxImage.Stop);
                return false;
            }
            finally {
                Monitor.Exit(win.lock_save);
            }
        }

        /// <summary>从指定文件读取设置段与 XamlPackage 内容。失败时清空文档并返回错误信息。</summary>
        private static bool TryLoadNoteFile(MainWindow win, string path, out string error)
        {
            error = null;
            FileStream fs = null;
            try {
                if (!File.Exists(path)) throw new FileNotFoundException("笔记文件不存在", path);
                fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (fs.Length == 0) throw new InvalidDataException("笔记文件为空");

                //全零文件：保存时断电/重启导致 NTFS 只提交了文件大小、数据块未落盘
                int probeLen = (int)Math.Min(4096, fs.Length);
                var probe = new byte[probeLen];
                int probeRead = fs.Read(probe, 0, probeLen);
                bool allZero = probeRead > 0;
                for (int i = 0; i < probeRead; i++) {
                    if (probe[i] != 0) { allZero = false; break; }
                }
                fs.Position = 0;
                if (allZero) throw new InvalidDataException("笔记文件内容全为 0，可能是保存时断电/重启导致数据未写入磁盘");

                //load setting from file when CurrentSetting is null
                if (!win.CurrentSetting.Flags.HasFlag(Setting.NoteFlag.IgnoreSettingsFromFile)) {
                    using (var sr = new StreamReader(fs, Encoding.UTF8, false, 1024, true)) {
                        string settingStr = null;
                        while (!sr.EndOfStream) {
                            var line = sr.ReadLine();
                            if (line == Setting.SettingBeginMark) {
                                //settings XML may span multiple lines (e.g. multi-line formula rate variables)
                                var sb = new System.Text.StringBuilder();
                                while (!sr.EndOfStream) {
                                    string sl = sr.ReadLine();
                                    if (sl == Setting.SettingEndMark) break;
                                    if (sb.Length > 0) sb.Append('\n');
                                    sb.Append(sl);
                                }
                                settingStr = sb.ToString();
                                break;
                            }
                        }
                        if (settingStr != null) win.CurrentSetting.Parse(settingStr);
                    }
                }

                //load contents from file
                fs.Position = 0;
                long startPos = -1;
                //try get content start position
                using (var sr = new StreamReader(fs, Encoding.UTF8, false, 1024, true)) {
                    while (!sr.EndOfStream) {
                        var line = sr.ReadLine();
                        if (line == Setting.ContentBeginMark) { startPos = sr.GetPosition(); break; }
                    }
                }

                var tr = new TextRange(win.RTB_Main.Document.ContentStart, win.RTB_Main.Document.ContentEnd);
                if (startPos == -1) {
                    //try reading entire file as XamlPackage for backward compatibility
                    fs.Position = 0;
                    tr.Load(fs, DataFormats.XamlPackage);
                }
                else {
                    fs.Position = startPos;
                    using (var ms = new MemoryStream()) {
                        fs.CopyTo(ms);
                        ms.Position = 0;
                        tr.Load(ms, DataFormats.XamlPackage);
                    }
                }

                return true;
            }
            catch (Exception ex) {
                error = ex.Message;
                //清掉可能加载了一半的内容，避免残留
                try {
                    win.RTB_Main.Document.Blocks.Clear();
                    win.RTB_Main.Document.Blocks.Add(new Paragraph());
                }
                catch { }
                return false;
            }
            finally {
                fs?.Close();
                fs?.Dispose();
            }
        }

        /// <summary>尝试用纯文本备份恢复笔记内容。</summary>
        private static bool TryLoadTextBackup(MainWindow win, string txtPath)
        {
            try {
                if (!File.Exists(txtPath)) return false;
                string text = File.ReadAllText(txtPath, Encoding.UTF8);
                if (string.IsNullOrEmpty(text)) return false;
                bool allNul = true;
                for (int i = 0; i < text.Length; i++) {
                    if (text[i] != '\0') { allNul = false; break; }
                }
                if (allNul) return false;
                var tr = new TextRange(win.RTB_Main.Document.ContentStart, win.RTB_Main.Document.ContentEnd);
                tr.Text = text;
                return true;
            }
            catch {
                return false;
            }
        }

        /// <summary>把损坏的笔记文件改名保留现场，避免被新内容直接覆盖。</summary>
        private static void PreserveCorruptFile(string path)
        {
            try {
                if (!File.Exists(path)) return;
                string stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
                string dst = path + ".corrupt-" + stamp;
                int i = 1;
                while (File.Exists(dst)) dst = path + ".corrupt-" + stamp + "-" + (i++);
                File.Move(path, dst);
            }
            catch { }
        }

        /// <summary>判断现有笔记文件是否可读（非空、非全零、带内容标记或旧格式 ZIP 头）。用于决定是否把它保留为 .bak。</summary>
        internal static bool IsNoteFileUsable(string path)
        {
            try {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length == 0) return false;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                    int len = (int)Math.Min(fi.Length, 4096);
                    var buf = new byte[len];
                    int read = 0;
                    while (read < len) {
                        int n = fs.Read(buf, read, len - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    bool allZero = true;
                    for (int i = 0; i < read; i++) {
                        if (buf[i] != 0) { allZero = false; break; }
                    }
                    if (allZero) return false;
                    if (read >= 2 && buf[0] == 0x50 && buf[1] == 0x4B) return true;
                    string head = Encoding.UTF8.GetString(buf, 0, read);
                    return head.IndexOf(Setting.ContentBeginMark, StringComparison.Ordinal) >= 0;
                }
            }
            catch {
                return false;
            }
        }

        /// <summary>
        /// 原子写入：先写同目录临时文件并强制刷盘，再替换目标文件，避免断电/重启把原文件截断或写成全零。
        /// keepBackup 为 true 且原文件可用时，用原文件生成 ".bak" 备份。
        /// </summary>
        internal static void AtomicWrite(string path, Action<Stream> write, bool keepBackup = true)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            try {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 8192)) {
                    write(fs);
                    fs.Flush(true); //FlushFileBuffers：确保数据真正落到磁盘
                }
                if (File.Exists(path)) {
                    bool backup = keepBackup && IsNoteFileUsable(path);
                    try {
                        File.Replace(tmp, path, backup ? path + ".bak" : null, true);
                    }
                    catch (IOException) {
                        //个别文件系统（如部分可移动盘）不支持 ReplaceFile，退化为覆盖写入
                        File.Copy(tmp, path, true);
                        File.Delete(tmp);
                    }
                }
                else {
                    File.Move(tmp, path);
                }
            }
            finally {
                try { if (File.Exists(tmp)) File.Delete(tmp); }
                catch { }
            }
        }

        /// <summary>纯文本原子写入。</summary>
        internal static void AtomicWriteText(string path, string content)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(content ?? "");
            AtomicWrite(path, fs => fs.Write(bytes, 0, bytes.Length), false);
        }

        /// <summary>
        /// Write per-note settings and note content to file. And save app settings.
        /// Returns null if succeeded. Otherwise the error message.
        /// </summary>
        internal static string SaveNote(MainWindow win)
        {
            string statusText, exMsg = null;
            try {
                Monitor.Enter(win.lock_save);
                var tr = new TextRange(win.RTB_Main.Document.ContentStart, win.RTB_Main.Document.ContentEnd);
                // write settings to file
                win.SyncFreeCanvasForSave();
                var settingStr = win.CurrentSetting.Serialize().Trim();
                byte[] header = Encoding.UTF8.GetBytes(
                    Setting.SettingBeginMark + "\r\n" + settingStr + "\r\n" + Setting.SettingEndMark + "\r\n" +
                    Setting.ContentBeginMark + "\r\n");
                byte[] content;
                using (var ms = new MemoryStream()) {
                    tr.Save(ms, DataFormats.XamlPackage, true);
                    content = ms.ToArray();
                }
                if (content.Length == 0) throw new InvalidDataException("笔记内容序列化结果为空");

                //原子写入主文件：临时文件 → Flush(true) 落盘 → 替换，避免重启/断电损坏原文件
                AtomicWrite(win.CurrentSetting.Doc_Location, fs => {
                    fs.Write(header, 0, header.Length);
                    fs.Write(content, 0, content.Length);
                });

                //write text content to file
                string backupText = win.GetFreeCanvasBackupText();
                AtomicWriteText(win.CurrentSetting.Bak_Location, backupText ?? tr.Text);
                statusText = (string)App.Res["status_saved"];

                //save app settings
                Setting.Save();
            }
            catch (Exception ex) {
                statusText = (string)App.Res["status_save_failed"];
                exMsg = ex.ToString();
            }
            finally {
                Monitor.Exit(win.lock_save);
            }

            win.TB_Status.Text = statusText;
            win.TB_Status.Visibility = Visibility.Visible;
            return exMsg;
        }

        internal static BitmapSource GetImageSource(Stream stream, Size decodeSize = default)
        {
            try {
                stream.Position = 0;
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                var pixelSize = new Size(frame.PixelWidth, frame.PixelHeight);
                ushort orien = 0;
                if ((frame.Metadata as BitmapMetadata)?.GetQuery("/app1/ifd/{ushort=274}") is ushort u)
                    orien = u;
                frame = null;

                //calculate decode size
                if (decodeSize.Width + decodeSize.Height > 0) {
                    //use pixelSize if decodeSize is too big
                    //DecodePixelWidth / Height is set to PixelWidth / Height anyway in reference source
                    if (decodeSize.Width > pixelSize.Width) decodeSize.Width = pixelSize.Width;
                    if (decodeSize.Height > pixelSize.Height) decodeSize.Height = pixelSize.Height;

                    //flip decodeSize according to orientation
                    if (orien > 4 && orien < 9)
                        decodeSize = new Size(decodeSize.Height, decodeSize.Width);
                }

                //init bitmapimage
                stream.Position = 0;
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                if (pixelSize.Width > 0 && pixelSize.Height > 0) {
                    //setting both DecodePixelWidth and Height will break the aspect ratio
                    var imgRatio = (double)pixelSize.Width / pixelSize.Height;
                    if (decodeSize.Width > 0 && decodeSize.Height > 0) {
                        if (imgRatio > (double)decodeSize.Width / decodeSize.Height)
                            bi.DecodePixelHeight = decodeSize.Height;
                        else
                            bi.DecodePixelWidth = decodeSize.Width;
                    }
                    else if (decodeSize.Width == 0 && decodeSize.Height > 0)
                        bi.DecodePixelHeight = decodeSize.Height;
                    else if (decodeSize.Height == 0 && decodeSize.Width > 0)
                        bi.DecodePixelWidth = decodeSize.Width;
                }
                bi.StreamSource = stream;
                bi.EndInit();
                bi.Freeze();

                if (orien < 2) return bi;
                //apply orientation based on metadata
                var tb = new TransformedBitmap();
                tb.BeginInit();
                tb.Source = bi;
                switch (orien) {
                    case 2:
                        tb.Transform = new ScaleTransform(-1d, 1d);
                        break;
                    case 3:
                        tb.Transform = new RotateTransform(180d);
                        break;
                    case 4:
                        tb.Transform = new ScaleTransform(1d, -1d);
                        break;
                    case 5: {
                        var tg = new TransformGroup();
                        tg.Children.Add(new RotateTransform(90d));
                        tg.Children.Add(new ScaleTransform(-1d, 1d));
                        tb.Transform = tg;
                        break;
                    }
                    case 6:
                        tb.Transform = new RotateTransform(90d);
                        break;
                    case 7: {
                        var tg = new TransformGroup();
                        tg.Children.Add(new RotateTransform(90d));
                        tg.Children.Add(new ScaleTransform(1d, -1d));
                        tb.Transform = tg;
                        break;
                    }
                    case 8:
                        tb.Transform = new RotateTransform(270d);
                        break;
                }
                tb.EndInit();
                tb.Freeze();
                return tb;
            }
            catch {
                return null;
            }
        }

        internal static Image GetImageElement(this TextPointer pointer)
        {
            var ele = pointer?.GetAdjacentElement(LogicalDirection.Forward);
            switch (ele) {
                case BlockUIContainer ele1:
                    return ele1.Child as Image;
                case InlineUIContainer ele2:
                    return ele2.Child as Image;
                case Image ele3:
                    return ele3;
                default: return null;
            }
        }

        /// <summary>
        /// Get visual or logical parent of an element depending on the type of <paramref name="self"/>.
        /// </summary>
        /// <param name="includeSelf">Also check the type of the initial object passed in.</param>
        /// <returns>The parent element or null.</returns>
        internal static T GetParent<T>(DependencyObject self, bool includeSelf = false)
        {
            switch (self) {
                case T s when includeSelf:
                    return s;
                case FrameworkElement s:
                    self = s.Parent;
                    break;
                case FrameworkContentElement s:
                    self = s.Parent;
                    break;
                case Visual s:
                    self = VisualTreeHelper.GetParent(s);
                    break;
                default:
                    return default;
            }
            if (self == null) return default;
            if (self is T t) return t;
            return GetParent<T>(self, false);
        }
    }

    public static class StreamReaderExtensions
    {
        readonly static FieldInfo charPosField = typeof(StreamReader).GetField("charPos", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        readonly static FieldInfo byteLenField = typeof(StreamReader).GetField("byteLen", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        readonly static FieldInfo charBufferField = typeof(StreamReader).GetField("charBuffer", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        public static long GetPosition(this StreamReader reader)
        {
            //shift position back from BaseStream.Position by the number of bytes read
            //into internal buffer.
            int byteLen = (int)byteLenField.GetValue(reader);
            var position = reader.BaseStream.Position - byteLen;

            //if we have consumed chars from the buffer we need to calculate how many
            //bytes they represent in the current encoding and add that to the position.
            int charPos = (int)charPosField.GetValue(reader);
            if (charPos > 0) {
                var charBuffer = (char[])charBufferField.GetValue(reader);
                var encoding = reader.CurrentEncoding;
                var bytesConsumed = encoding.GetBytes(charBuffer, 0, charPos).Length;
                position += bytesConsumed;
            }

            return position;
        }

        public static void SetPosition(this StreamReader reader, long position)
        {
            reader.DiscardBufferedData();
            reader.BaseStream.Seek(position, SeekOrigin.Begin);
        }
    }
}
