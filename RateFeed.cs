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
    /// The feed refreshes every 30 minutes and also caches the last good response on disk.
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

        internal static event Action RatesChanged;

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
                timer = new Timer(delegate { RefreshAsync(); }, null, 15000, 30 * 60 * 1000);
            }
            RefreshAsync();
        }

        internal static void RefreshAsync()
        {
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
                ParseResponse(json, false);
            }
            catch { }
        }

        private static void Fetch()
        {
            string json;
            try {
                try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
                var req = (HttpWebRequest)WebRequest.Create(ApiUrl);
                req.Method = "GET";
                req.Timeout = 15000;
                req.ReadWriteTimeout = 15000;
                req.UserAgent = "DesktopNote/1.0";
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8)) {
                    json = reader.ReadToEnd();
                }
            }
            catch (Exception ex) {
                lock (Sync) { lastError = ex.Message; }
                return;
            }
            ParseResponse(json, true);
        }

        /// <summary>Parse the yousheng186 JSON payload. Returns true when at least one rate was loaded.</summary>
        internal static bool ParseResponse(string json, bool saveCache)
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

            lock (Sync) {
                codeRates = newCodeRates;
                aliasRates = newAliasRates;
                lastSuccessUtc = DateTime.UtcNow;
                lastError = "";
                lastUpdateText = updateText;
            }
            if (saveCache && !string.IsNullOrEmpty(cachePath)) {
                try {
                    string dir = Path.GetDirectoryName(cachePath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(cachePath, json, Encoding.UTF8);
                }
                catch { }
            }
            Action handler = RatesChanged;
            if (handler != null) handler();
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
