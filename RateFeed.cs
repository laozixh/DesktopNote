using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace DesktopNote
{
    /// <summary>
    /// Live exchange rates from yousheng186 (https://m186.yousheng186.com/packageTools/rate/index).
    /// Values are USD per 1 unit of the currency, so a formula like =570*EUR gives USD.
    /// The feed refreshes every day at 00:30, 08:30 and 16:30 and caches the last good response on disk.
    /// </summary>
    internal static class RateFeed
    {
        private const string ApiUrl = "https://m186.yousheng186.com/api/currencyRate/info";
        private static readonly object Sync = new object();
        private static Dictionary<string, double> codeRates = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<string, double> aliasRates = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> AliasToCode = BuildAliases();
        private static Timer timer;
        private static string cachePath;
        private static bool loading;
        private static DateTime lastSuccessUtc = DateTime.MinValue;
        private static string lastError = "";
        private static string lastUpdateText = "";
        private static string lastSource = "";
        /// <summary>Whether the bottom-right "global rates updated" notice is shown (tray menu toggle).</summary>
        internal static bool NoticesEnabled = true;

        internal static event Action RatesChanged;
        internal static event Action<string> UpdateNotice;

        private static readonly TimeSpan[] RefreshTimes = {
            new TimeSpan(0, 30, 0),
            new TimeSpan(8, 30, 0),
            new TimeSpan(16, 30, 0),
        };

        internal static bool HasRates
        {
            get { lock (Sync) { return aliasRates.Count > 0; } }
        }

        internal static DateTime LastSuccessUtc
        {
            get { lock (Sync) { return lastSuccessUtc; } }
        }

        internal static string LastError
        {
            get { lock (Sync) { return lastError; } }
        }

        internal static string LastUpdateText
        {
            get { lock (Sync) { return lastUpdateText; } }
        }

        internal static string LastSource
        {
            get { lock (Sync) { return lastSource; } }
        }

        private static Dictionary<string, string> BuildAliases()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            AddAliases(map, "USD", "US", "USA", "美元", "美金", "us dollar", "dollar", "buck");
            AddAliases(map, "EUR", "EU", "欧元", "euro");
            AddAliases(map, "GBP", "UK", "英镑", "pound", "sterling", "pound sterling");
            AddAliases(map, "CNY", "CN", "RMB", "人民币", "yuan", "renminbi");
            AddAliases(map, "JPY", "JP", "日元", "yen");
            AddAliases(map, "CAD", "CA", "加拿大元", "canadian dollar");
            AddAliases(map, "AUD", "AU", "澳元", "australian dollar");
            AddAliases(map, "NZD", "NZ", "新西兰元", "new zealand dollar");
            AddAliases(map, "HKD", "HK", "港元", "hong kong dollar");
            AddAliases(map, "TWD", "TW", "新台币", "taiwan dollar", "new taiwan dollar");
            AddAliases(map, "KRW", "KR", "韩元", "won", "korean won");
            AddAliases(map, "SGD", "SG", "新加坡元", "singapore dollar");
            AddAliases(map, "CHF", "CH", "瑞士法郎", "swiss franc");
            AddAliases(map, "RUB", "RU", "卢布", "ruble", "rouble");
            AddAliases(map, "MYR", "MY", "令吉", "ringgit");
            AddAliases(map, "IDR", "ID", "印尼卢比", "rupiah");
            AddAliases(map, "VND", "VN", "越南盾", "dong");
            AddAliases(map, "THB", "TH", "泰铢", "baht");
            AddAliases(map, "PHP", "PH", "菲律宾比索", "philippine peso");
            AddAliases(map, "INR", "IN", "印度卢比", "rupee");
            AddAliases(map, "MXN", "MX", "墨西哥比索", "mexican peso", "peso");
            AddAliases(map, "BRL", "BR", "巴西雷亚尔", "real");
            AddAliases(map, "ZAR", "ZA", "南非兰特", "rand");
            AddAliases(map, "NOK", "NO", "克郎", "krone");
            AddAliases(map, "PLN", "PL", "波兰兹罗提", "zloty");
            AddAliases(map, "SAR", "SA", "沙特里亚尔", "riyal");
            AddAliases(map, "AED", "AE", "阿联酋迪拉姆", "dirham");
            AddAliases(map, "QAR", "QA", "卡塔尔", "qatari riyal");
            AddAliases(map, "PEN", "PE", "秘鲁新索尔", "sol");
            AddAliases(map, "ILS", "IL", "以色列新锡克尔", "shekel");
            AddAliases(map, "KWD", "KW", "科威特第纳尔", "dinar");
            AddAliases(map, "COP", "CO", "哥伦比亚比索", "colombian peso");
            AddAliases(map, "CLP", "CL", "智利比索", "chilean peso");
            AddAliases(map, "KZT", "KZ", "坚戈", "tenge");
            AddAliases(map, "CRC", "CR", "哥斯达黎加货币", "colon");
            AddAliases(map, "UYU", "UY", "乌拉圭比索", "uruguayan peso");
            AddAliases(map, "UAH", "UA", "乌克兰格里夫纳", "hryvnia");
            return map;
        }

        private static void AddAliases(Dictionary<string, string> map, string code, params string[] names)
        {
            foreach (string name in names) map[name] = code;
        }

        internal static void Initialize(string path)
        {
            cachePath = path;
            LoadCache();
            if (timer == null) {
                timer = new Timer(delegate { OnScheduledRefresh(); }, null, Timeout.Infinite, Timeout.Infinite);
            }
            if (!ExcelRateModule.Enabled) {
                lock (Sync) { NoticesEnabled = false; }
                return;
            }
            lock (Sync) { NoticesEnabled = global::DesktopNote.Properties.Settings.Default.RateNoticeEnabled; }
            // Refresh once at startup, then follow the fixed daily schedule: 00:30, 08:30 and 16:30.
            ScheduleNextRefresh();
            RefreshAsync();
        }

        /// <summary>Pause or resume automatic rate refreshes when the Excel/rate module is toggled.</summary>
        internal static void SetModuleEnabled(bool enabled)
        {
            if (!enabled) {
                lock (Sync) { NoticesEnabled = false; }
                Timer t = timer;
                if (t != null) {
                    try { t.Change(Timeout.Infinite, Timeout.Infinite); }
                    catch (ObjectDisposedException) { }
                }
                return;
            }
            if (string.IsNullOrEmpty(cachePath)) return;
            lock (Sync) { NoticesEnabled = global::DesktopNote.Properties.Settings.Default.RateNoticeEnabled; }
            if (timer == null) {
                timer = new Timer(delegate { OnScheduledRefresh(); }, null, Timeout.Infinite, Timeout.Infinite);
            }
            ScheduleNextRefresh();
            RefreshAsync();
        }

        /// <summary>Returns the first refresh time strictly after <paramref name="now"/>.</summary>
        internal static DateTime ComputeNextRefresh(DateTime now)
        {
            for (int i = 0; i < RefreshTimes.Length; i++) {
                DateTime candidate = now.Date.Add(RefreshTimes[i]);
                if (candidate > now) return candidate;
            }
            return now.Date.AddDays(1).Add(RefreshTimes[0]);
        }

        private static void ScheduleNextRefresh()
        {
            if (timer == null) return;
            DateTime now = DateTime.Now;
            DateTime next = ComputeNextRefresh(now);
            double ms = (next - now).TotalMilliseconds;
            if (ms < 1000) ms = 1000;
            if (ms > int.MaxValue) ms = int.MaxValue;
            timer.Change((int)ms, Timeout.Infinite);
        }

        private static void OnScheduledRefresh()
        {
            try { RefreshAsync(); }
            finally { ScheduleNextRefresh(); }
        }

        internal static string SourceDisplayName(string source)
        {
            if (string.Equals(source, "yousheng186", StringComparison.OrdinalIgnoreCase)) return "游盛186（主接口）";
            if (string.Equals(source, "google", StringComparison.OrdinalIgnoreCase)) return "Google 实时搜索 / Google Finance（备用）";
            if (string.Equals(source, "open-er-api", StringComparison.OrdinalIgnoreCase)) return "open.er-api.com（备用）";
            if (string.Equals(source, "cache", StringComparison.OrdinalIgnoreCase)) return "本地缓存";
            return source ?? "";
        }

        private static void RaiseUpdateNotice(string source)
        {
            if (!ExcelRateModule.Enabled || !NoticesEnabled) return;
            Action<string> handler = UpdateNotice;
            if (handler == null) return;
            string message;
            if (!string.IsNullOrEmpty(source)) {
                string update = "";
                lock (Sync) { update = lastUpdateText; }
                message = "全球汇率已更新" + Environment.NewLine
                        + "接口：" + SourceDisplayName(source) + Environment.NewLine
                        + "更新：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                if (!string.IsNullOrEmpty(update)) message += Environment.NewLine + "数据时间：" + update;
            }
            else {
                string err = "";
                lock (Sync) { err = lastError; }
                message = "汇率更新失败（游盛186、Google、open.er-api.com 均未成功）";
                if (!string.IsNullOrEmpty(err)) message += Environment.NewLine + err;
            }
            try { handler(message); } catch { }
        }

        internal static void RefreshAsync()
        {
            if (!ExcelRateModule.Enabled) return;
            bool start = false;
            lock (Sync) {
                if (!loading) { loading = true; start = true; }
            }
            if (!start) return;
            ThreadPool.QueueUserWorkItem(delegate {
                try { Fetch(); }
                finally { lock (Sync) { loading = false; } }
            });
        }

        private static void LoadCache()
        {
            if (string.IsNullOrEmpty(cachePath)) return;
            try {
                if (!File.Exists(cachePath)) return;
                string json = File.ReadAllText(cachePath, Encoding.UTF8);
                ParseResponseInternal(json, false, "cache");
            }
            catch { }
        }

        private static void Fetch()
        {
            if (!ExcelRateModule.Enabled) return;
            string primaryError;
            try {
                string json = DownloadString(ApiUrl, 15000, "DesktopNote/1.0");
                if (ParseResponseInternal(json, true, "yousheng186")) {
                    RaiseUpdateNotice("yousheng186");
                    return;
                }
                lock (Sync) { primaryError = lastError; }
            }
            catch (Exception ex) {
                primaryError = ex.Message;
            }

            // 游盛186 不可用（接口失效、超时、解析失败）时，回退到 Google 实时搜索/Google Finance 汇率
            string googleError;
            if (TryFetchGoogle(out googleError)) {
                RaiseUpdateNotice("google");
                return;
            }

            // Google 也被拦截时，用开放汇率接口作最后兜底（拿不到的币种沿用缓存）
            string openErError;
            if (TryFetchOpenErApi(out openErError)) {
                RaiseUpdateNotice("open-er-api");
                return;
            }

            lock (Sync) {
                lastError = "游盛186: " + primaryError + "；Google: " + googleError + "；开放汇率: " + openErError;
            }
            RaiseUpdateNotice(null);
        }

        private static bool TryFetchOpenErApi(out string error)
        {
            error = "";
            try {
                string json = DownloadString("https://open.er-api.com/v6/latest/USD", 12000, "DesktopNote/1.0");
                Dictionary<string, double> parsed;
                if (!TryParseOpenErRates(json, out parsed)) {
                    error = "返回数据无效";
                    return false;
                }
                var merged = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                lock (Sync) {
                    foreach (KeyValuePair<string, double> kv in codeRates) merged[kv.Key] = kv.Value;
                }
                foreach (KeyValuePair<string, double> kv in parsed) merged[kv.Key] = kv.Value;
                var newAliasRates = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, double> kv in merged) newAliasRates[kv.Key] = kv.Value;
                foreach (KeyValuePair<string, string> kv in AliasToCode) {
                    double rate;
                    if (merged.TryGetValue(kv.Value, out rate)) newAliasRates[kv.Key] = rate;
                }
                ApplyRates(merged, newAliasRates,
                    "open.er-api " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), "open-er-api");
                RaiseRatesChanged();
                return true;
            }
            catch (Exception ex) {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Parse open.er-api.com/v6/latest/USD: rates maps 1 USD = X foreign, convert to
        /// "1 unit foreign = ? USD" (the convention used by yousheng186's ratio field).
        /// </summary>
        internal static bool TryParseOpenErRates(string json, out Dictionary<string, double> usdRates)
        {
            usdRates = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(json)) return false;
            try {
                var root = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
                if (root == null) return false;
                if (!string.Equals(GetString(root, "result"), "success", StringComparison.OrdinalIgnoreCase)) return false;
                object ratesObj;
                if (!root.TryGetValue("rates", out ratesObj)) return false;
                var rates = ratesObj as Dictionary<string, object>;
                if (rates == null) return false;
                foreach (KeyValuePair<string, object> kv in rates) {
                    double perUsd = ToDouble(kv.Value);
                    if (perUsd <= 0 || double.IsNaN(perUsd) || double.IsInfinity(perUsd)) continue;
                    usdRates[kv.Key.ToUpperInvariant()] = 1.0 / perUsd;
                }
            }
            catch { return false; }
            if (usdRates.Count == 0) return false;
            usdRates["USD"] = 1.0;
            return true;
        }

        private static double ToDouble(object value)
        {
            if (value == null) return 0;
            try { return Convert.ToDouble(value, CultureInfo.InvariantCulture); }
            catch { return 0; }
        }

        private static string DownloadString(string url, int timeoutMs, string userAgent)
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = userAgent;
            req.Accept = "text/html,application/json,*/*";
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var stream = resp.GetResponseStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8)) {
                return reader.ReadToEnd();
            }
        }

        /// <summary>Parse the yousheng186 JSON payload. Returns true when at least one rate was loaded.</summary>
        internal static bool ParseResponse(string json, bool saveCache)
        {
            return ParseResponseInternal(json, saveCache, "yousheng186");
        }

        private static bool ParseResponseInternal(string json, bool saveCache, string source)
        {
            if (string.IsNullOrEmpty(json)) return false;
            var newCodeRates = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var newAliasRates = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            string updateText = "";
            try {
                var root = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
                if (root == null) throw new Exception("bad payload");
                object dataObj;
                if (!root.TryGetValue("data", out dataObj)) throw new Exception("no data");
                var arr = dataObj as IList;
                if (arr == null) throw new Exception("data is not a list");
                foreach (object itemObj in arr) {
                    var item = itemObj as Dictionary<string, object>;
                    if (item == null) continue;
                    string code = GetString(item, "fromCurrency").Trim().ToUpperInvariant();
                    string name = GetString(item, "fromCurrencyName").Trim();
                    double ratio = GetDouble(item, "ratio");
                    double inverse = GetDouble(item, "inverseRatio");
                    double rate = ratio > 0 ? ratio : (inverse > 0 ? 1.0 / inverse : 0);
                    if (code.Length == 0 || rate <= 0 || double.IsNaN(rate) || double.IsInfinity(rate)) continue;
                    newCodeRates[code] = rate;
                    newAliasRates[code] = rate;
                    if (name.Length > 0) newAliasRates[name] = rate;
                    string time = GetString(item, "updateTime");
                    if (time.Length > 0 && string.CompareOrdinal(time, updateText) > 0) updateText = time;
                }
            }
            catch (Exception ex) {
                lock (Sync) { lastError = ex.Message; }
                return false;
            }
            if (newCodeRates.Count == 0) return false;
            foreach (KeyValuePair<string, string> kv in AliasToCode) {
                double rate;
                if (newCodeRates.TryGetValue(kv.Value, out rate)) newAliasRates[kv.Key] = rate;
            }

            ApplyRates(newCodeRates, newAliasRates, updateText, source);
            if (saveCache && !string.IsNullOrEmpty(cachePath)) {
                try {
                    string dir = Path.GetDirectoryName(cachePath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(cachePath, json, Encoding.UTF8);
                }
                catch { }
            }
            RaiseRatesChanged();
            return true;
        }

        private static void ApplyRates(Dictionary<string, double> newCodeRates,
            Dictionary<string, double> newAliasRates, string updateText, string source)
        {
            lock (Sync) {
                codeRates = newCodeRates;
                aliasRates = newAliasRates;
                lastSuccessUtc = DateTime.UtcNow;
                lastError = "";
                lastUpdateText = updateText ?? "";
                lastSource = source ?? "";
            }
        }

        private static void RaiseRatesChanged()
        {
            Action handler = RatesChanged;
            if (handler != null) handler();
        }

        private static readonly Regex GooglePriceAttrRegex = new Regex(
            "data-last-price\\s*=\\s*[\"']([0-9][0-9.,]*)[\"']",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex GoogleFinanceClassRegex = new Regex(
            "class\\s*=\\s*[\"'][^\"']*\\bYMlKec\\b[^\"']*[\"'][^>]*>\\s*([0-9][0-9.,]*)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex GoogleFinanceHeadingRegex = new Regex(
            "class\\s*=\\s*[\"']gO24Ff[\"'][^>]*>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex GoogleFinanceBotPriceRegex = new Regex(
            "jsname\\s*=\\s*[\"']Pdsbrc[\"'][^>]*>\\s*<span>([0-9][0-9.,]*)</span>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex HtmlTagRegex = new Regex("<[^>]+>", RegexOptions.Compiled);

        private static List<string> GetCurrencyCodes()
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> kv in AliasToCode) {
                if (seen.Add(kv.Value)) list.Add(kv.Value);
            }
            return list;
        }

        /// <summary>
        /// Fallback source: Google 实时搜索（"1 CODE to USD"） / Google Finance 行情页.
        /// 只读取每个币种相对 USD 的汇率，拿不到的部分沿用已有缓存。
        /// </summary>
        private static bool TryFetchGoogle(out string error)
        {
            error = "";
            List<string> codes = GetCurrencyCodes();
            var found = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            found["USD"] = 1.0;
            var gate = new object();
            string firstError = "";
            int completed = 0;
            try {
                System.Threading.Tasks.Parallel.ForEach(codes,
                    new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 6 },
                    delegate(string code) {
                        try {
                            double rate;
                            if (TryFetchGoogleRate(code, out rate)) {
                                lock (gate) { found[code] = rate; }
                            }
                        }
                        catch (Exception ex) {
                            lock (gate) { if (firstError.Length == 0) firstError = ex.Message; }
                        }
                        finally {
                            Interlocked.Increment(ref completed);
                        }
                    });
            }
            catch (Exception ex) {
                firstError = ex.Message;
            }

            int fetched = 0;
            lock (gate) {
                foreach (string code in codes) {
                    if (!string.Equals(code, "USD", StringComparison.OrdinalIgnoreCase) && found.ContainsKey(code)) fetched++;
                }
            }
            if (fetched == 0) {
                error = firstError.Length > 0 ? firstError : "Google 未返回可用汇率";
                return false;
            }

            var merged = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            lock (Sync) {
                foreach (KeyValuePair<string, double> kv in codeRates) merged[kv.Key] = kv.Value;
            }
            lock (gate) {
                foreach (KeyValuePair<string, double> kv in found) merged[kv.Key] = kv.Value;
            }
            var newAliasRates = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, double> kv in merged) newAliasRates[kv.Key] = kv.Value;
            foreach (KeyValuePair<string, string> kv in AliasToCode) {
                double rate;
                if (merged.TryGetValue(kv.Value, out rate)) newAliasRates[kv.Key] = rate;
            }
            ApplyRates(merged, newAliasRates,
                "Google " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), "google");
            RaiseRatesChanged();
            return true;
        }

        private static bool TryFetchGoogleRate(string code, out double usdPerUnit)
        {
            usdPerUnit = 0;
            if (string.Equals(code, "USD", StringComparison.OrdinalIgnoreCase)) {
                usdPerUnit = 1.0;
                return true;
            }
            const string ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
            string html;
            try {
                string url = "https://www.google.com/search?q=1+" + Uri.EscapeDataString(code) + "+to+USD&hl=en&gbv=1";
                html = DownloadString(url, 8000, ua);
                if (TryParseGoogleRate(html, code, out usdPerUnit)) return true;
            }
            catch { }
            try {
                string url = "https://www.google.com/finance/quote/" + Uri.EscapeDataString(code) + "-USD?hl=en";
                html = DownloadString(url, 12000, "Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)");
                if (TryParseGoogleRate(html, code, out usdPerUnit)) return true;
            }
            catch { }
            try {
                string url = "https://www.google.com/finance/quote/" + Uri.EscapeDataString(code) + "-USD?hl=en";
                html = DownloadString(url, 8000, ua);
                if (TryParseGoogleRate(html, code, out usdPerUnit)) return true;
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Extract "1 CODE = x USD" from Google search HTML, or the last price from a Google Finance
        /// quote page. Exposed for offline tests.
        /// </summary>
        internal static bool TryParseGoogleRate(string html, string code, out double usdPerUnit)
        {
            usdPerUnit = 0;
            if (string.IsNullOrEmpty(html) || string.IsNullOrEmpty(code)) return false;
            double value;
            Match m = GooglePriceAttrRegex.Match(html);
            if (m.Success && TryParseRateText(m.Groups[1].Value, out value)) {
                usdPerUnit = value;
                return true;
            }
            m = GoogleFinanceClassRegex.Match(html);
            if (m.Success && TryParseRateText(m.Groups[1].Value, out value)) {
                usdPerUnit = value;
                return true;
            }
            Match heading = GoogleFinanceHeadingRegex.Match(html);
            if (heading.Success) {
                string segment = html.Substring(heading.Index, Math.Min(6000, html.Length - heading.Index));
                m = GoogleFinanceBotPriceRegex.Match(segment);
                if (m.Success && TryParseRateText(m.Groups[1].Value, out value)) {
                    usdPerUnit = value;
                    return true;
                }
            }
            string plain = WebUtility.HtmlDecode(html);
            plain = HtmlTagRegex.Replace(plain, " ");
            plain = Regex.Replace(plain, "\\s+", " ");
            string escapedCode = Regex.Escape(code);
            string pattern1 = "1\\s+" + escapedCode + "\\s*=\\s*([0-9][0-9.,]*)\\s*(?:USD|US\\s*Dollars?|US\\$|美元)";
            m = Regex.Match(plain, pattern1, RegexOptions.IgnoreCase);
            if (m.Success && TryParseRateText(m.Groups[1].Value, out value)) {
                usdPerUnit = value;
                return true;
            }
            string pattern2 = "1\\s+" + escapedCode + "\\s*(?:equals|=|is)\\s*([0-9][0-9.,]*)\\s*(?:USD|US\\s*Dollars?|US\\$|美元)";
            m = Regex.Match(plain, pattern2, RegexOptions.IgnoreCase);
            if (m.Success && TryParseRateText(m.Groups[1].Value, out value)) {
                usdPerUnit = value;
                return true;
            }
            m = Regex.Match(plain,
                "1\\s+[A-Za-z\\u00C0-\\u024F]+\\s*=\\s*([0-9][0-9.,]*)\\s+(?:USD|US\\s+Dollars?)",
                RegexOptions.IgnoreCase);
            if (m.Success && TryParseRateText(m.Groups[1].Value, out value)) {
                usdPerUnit = value;
                return true;
            }
            return false;
        }

        private static bool TryParseRateText(string text, out double value)
        {
            value = 0;
            if (string.IsNullOrEmpty(text)) return false;
            string cleaned = text.Replace(",", "").Trim();
            double v;
            if (!double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return false;
            if (double.IsNaN(v) || double.IsInfinity(v) || v <= 0) return false;
            value = v;
            return true;
        }

        private static string GetString(Dictionary<string, object> item, string key)
        {
            object v;
            if (item.TryGetValue(key, out v) && v != null) return v.ToString();
            return "";
        }

        private static double GetDouble(Dictionary<string, object> item, string key)
        {
            object v;
            if (!item.TryGetValue(key, out v) || v == null) return 0;
            try {
                return Convert.ToDouble(v, CultureInfo.InvariantCulture);
            }
            catch { return 0; }
        }

        internal static bool TryGetRate(string alias, out double usdPerUnit)
        {
            usdPerUnit = 0;
            if (string.IsNullOrEmpty(alias)) return false;
            lock (Sync) { return aliasRates.TryGetValue(alias.Trim(), out usdPerUnit); }
        }

        /// <summary>Adds every live rate alias (lowest precedence: call before settings/note variables).</summary>
        internal static void AddToVariables(IDictionary<string, double> variables)
        {
            if (variables == null) return;
            lock (Sync) {
                foreach (KeyValuePair<string, double> kv in aliasRates) variables[kv.Key] = kv.Value;
            }
        }

        private static readonly Regex ConversionRegex = new Regex(
            @"(?<![\d.,])(?<amount>\d[\d,]*(?:\.\d+)?)\s*(?<from>[A-Za-z\u4e00-\u9fff]+)\s*兑\s*(?<to>[A-Za-z\u4e00-\u9fff]+)(?:\s+(?<result>\d[\d,]*(?:\.\d+)?))?",
            RegexOptions.Compiled);

        /// <summary>
        /// Lines like "570EUR兑 USA" or "570人民币兑美元": appends the converted amount after the
        /// target currency. The existing result number (if any) is replaced, so repeated runs are stable.
        /// </summary>
        internal static string ApplyCurrencyConversion(string text)
        {
            return ApplyCurrencyConversion(text, null);
        }

        /// <summary>
        /// Same as the single-argument overload, but aliases are resolved from the supplied
        /// variable map first (so note text / settings overrides win over the live feed).
        /// </summary>
        internal static string ApplyCurrencyConversion(string text, IDictionary<string, double> variables)
        {
            if (string.IsNullOrEmpty(text)) return text;
            if (text.IndexOf('兑') < 0) return text;
            return ConversionRegex.Replace(text, delegate(Match m) { return EvaluateConversion(m, variables); });
        }

        private static string EvaluateConversion(Match m, IDictionary<string, double> variables)
        {
            double fromRate, toRate;
            string from = m.Groups["from"].Value;
            string to = m.Groups["to"].Value;
            if (!TryGetConversionRate(variables, from, out fromRate) || !TryGetConversionRate(variables, to, out toRate)) return m.Value;
            if (fromRate <= 0 || toRate <= 0) return m.Value;
            double amount;
            string amountText = m.Groups["amount"].Value.Replace(",", "");
            if (!double.TryParse(amountText, NumberStyles.Float, CultureInfo.InvariantCulture, out amount)) return m.Value;
            double result = amount * fromRate / toRate;
            if (double.IsNaN(result) || double.IsInfinity(result)) return m.Value;
            result = Math.Round(result, 2, MidpointRounding.AwayFromZero);
            string head = m.Value.Substring(0, m.Groups["to"].Index - m.Index + m.Groups["to"].Length);
            return head + " " + FormulaEngine.FormatNumber(result);
        }

        private static bool TryGetConversionRate(IDictionary<string, double> variables, string alias, out double rate)
        {
            rate = 0;
            if (variables != null && variables.TryGetValue(alias.Trim(), out rate)) return true;
            return TryGetRate(alias, out rate);
        }
    }
}
