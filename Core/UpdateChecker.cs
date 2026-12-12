using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;

namespace ConvenientToolbox.Core
{
    /// <summary>
    /// GitHub 上「最新一个正式版」的信息。
    /// 全部字段都由 <see cref="UpdateChecker"/> 从 Release 接口的 JSON 里取出来。
    /// </summary>
    public class UpdateInfo
    {
        /// <summary>原始 tag，例如 "v1.1.0"</summary>
        public string Tag = "";

        /// <summary>解析出来的版本号；解析失败为 null</summary>
        public Version Version;

        /// <summary>zip 安装包的直链</summary>
        public string AssetUrl = "";

        /// <summary>zip 文件名，例如 "convenient-toolbox-v1.1.0.zip"</summary>
        public string AssetName = "";

        /// <summary>Release 里写的更新说明（Markdown 原文）</summary>
        public string Notes = "";

        /// <summary>这个版本是否比本地新</summary>
        public bool HasUpdate;

        /// <summary>版本号是否解析成功（false 时不要提示更新）</summary>
        public bool Parsed;

        /// <summary>给界面显示用的版本文字</summary>
        public string VersionText
        {
            get { return Version == null ? Tag : Version.ToString(3); }
        }
    }

    /// <summary>
    /// 更新检查器：访问 GitHub Release 接口，判断有没有新版本。
    ///
    /// 【整条链路只有一个数据源】GitHub 仓库的「Releases → Latest」。
    /// 不额外搭服务器、不用付费更新服务，也不读任何第三方地址。
    /// 插件启动时请求一次，接口返回的就是"最新正式版"的版本号 + 安装包下载地址。
    ///
    /// 【三条铁律】
    ///   1. **绝不卡住 SolidWorks**：所有网络请求都放在后台线程，超时 8 秒；
    ///   2. **失败就静默跳过**：没网、被墙、GitHub 挂了、接口返回乱七八糟，
    ///      一律只写一行日志，不弹窗、不抛异常、不影响插件其它功能；
    ///   3. **拿不准就不提示**：版本号解析不出来、找不到 zip 附件时，当作"没有更新"。
    /// </summary>
    public static class UpdateChecker
    {
        /// <summary>
        /// 最近一次成功读到的远端版本。
        ///
        /// 【为什么要有这个缓存】启动时的自动检查（SwAddin 里那个后台线程）和
        /// 更新页（UpdaterPage）是两条独立的路：自动检查查到了新版就直接弹窗，
        /// 弹完什么都不留。用户关掉弹窗、打开「插件更新」页，看到的却是
        /// 「最新版本 —」「还没检查过」、按钮是灰的 —— 明明刚弹过提示。
        /// 有了这个缓存，两边读的是同一份结果，状态不会自相矛盾。
        /// </summary>
        public static UpdateInfo Last { get; private set; }

        /// <summary>上一次成功读取的时间（UTC），用来判断缓存还新不新鲜</summary>
        public static DateTime LastAt { get; private set; }
        // ============================================================
        //  仓库地址：换成你自己的仓库时，只改这两行
        // ============================================================
        public const string Owner = "WB-lotbeat";
        public const string Repo = "convenient-toolbox";

        /// <summary>
        /// Release 接口地址。`releases/latest` = 最新一个**非预发布**版本，
        /// 所以发版时不要把 Release 勾成 Pre-release，否则这里读不到它。
        /// </summary>
        public static string ApiUrl
        {
            get { return "https://api.github.com/repos/" + Owner + "/" + Repo + "/releases/latest"; }
        }

        /// <summary>发布页地址（"打开发布页"按钮用）</summary>
        public static string ReleasesUrl
        {
            get { return "https://github.com/" + Owner + "/" + Repo + "/releases"; }
        }

        /// <summary>超时时间（毫秒）。8 秒足够，再长用户会以为插件卡了</summary>
        private const int TimeoutMs = 8000;

        #region 设置：是否启动时自动检查

        private static bool? _autoCheck;

        /// <summary>
        /// 启动时是否自动检查更新。保存在
        /// %AppData%\ConvenientToolbox\update.txt（内容只有 auto=1 / auto=0 一行）。
        ///
        /// 【为什么要有这个开关】公司电脑不让连外网、或者用户就是不想被打扰时，
        /// 关掉之后插件启动完全不发任何网络请求 —— 不是"请求了但不显示"。
        /// </summary>
        public static bool AutoCheckEnabled
        {
            get
            {
                if (_autoCheck.HasValue) return _autoCheck.Value;

                bool v = true;   // 默认开
                try
                {
                    string path = SettingsPath;
                    if (File.Exists(path))
                    {
                        string[] lines = File.ReadAllLines(path);
                        foreach (string raw in lines)
                        {
                            string line = raw == null ? "" : raw.Trim();
                            if (line.StartsWith("auto=", StringComparison.OrdinalIgnoreCase))
                            {
                                v = line.Substring(5).Trim() != "0";
                            }
                        }
                    }
                }
                catch { }

                _autoCheck = v;
                return v;
            }
            set
            {
                _autoCheck = value;
                try
                {
                    string dir = Path.GetDirectoryName(SettingsPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(SettingsPath, "auto=" + (value ? "1" : "0") + Environment.NewLine);
                }
                catch { }
            }
        }

        private static string SettingsPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "ConvenientToolbox", "update.txt");
            }
        }

        #endregion

        #region 检查

        /// <summary>
        /// 查询并比较版本。
        /// 成功返回 UpdateInfo（<see cref="UpdateInfo.HasUpdate"/> 表示要不要更新）；
        /// 失败返回 null，原因写在 error 里（调用方可以只写日志、不提示用户）。
        /// </summary>
        public static UpdateInfo Check(out string error)
        {
            UpdateInfo info = Fetch(out error);
            if (info == null) return null;

            info.HasUpdate = info.Parsed && AppVersion.IsNewer(info.Tag);

            Remember(info);

            Log("检查完成：本地 " + AppVersion.Value + "，最新 " + info.Tag +
                (info.HasUpdate ? " → 有新版本" : " → 已是最新"));

            return info;
        }

        /// <summary>
        /// 只取远端信息（更新页上显示"最新版本是多少"用）。
        ///
        /// 【这里也必须填 HasUpdate】以前这个方法是"只取远端、不比较"，
        /// 于是返回的 UpdateInfo 里 HasUpdate 恒为 false —— 而更新页的
        /// 「立即更新」按钮和更新窗的入口都靠这个字段放行。
        /// 结果就是：页面上明确显示"有新版本"、按钮也亮了，点下去却一声不响地
        /// 直接 return，连日志都不写一行。比较版本不花任何网络开销，
        /// 所以在这里一次算好，任何来源的 UpdateInfo 都自带正确语义。
        /// </summary>
        public static UpdateInfo Fetch(out string error)
        {
            error = "";

            string json;
            if (!TryGetJson(out json, out error)) return null;

            UpdateInfo info = new UpdateInfo();

            info.Tag = ReadStringField(json, "tag_name");
            if (info.Tag.Length == 0)
            {
                error = "返回内容里没有版本号（tag_name）";
                Log("解析失败：" + error);
                return null;
            }

            Version v;
            info.Parsed = AppVersion.TryParse(info.Tag, out v);
            info.Version = v;

            info.Notes = ReadStringField(json, "body");

            // 附件：优先挑文件名里带 convenient-toolbox 的 zip，
            // 没有就退而取第一个 .zip。找不到 zip 时这个版本不能自动更新。
            List<string> urls = ReadAllStrings(json, "browser_download_url");
            string best = "";
            foreach (string u in urls)
            {
                if (!u.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                if (best.Length == 0) best = u;
                if (u.IndexOf("convenient-toolbox", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    best = u;
                    break;
                }
            }

            info.AssetUrl = best;
            if (best.Length > 0)
            {
                int slash = best.LastIndexOf('/');
                info.AssetName = slash >= 0 && slash < best.Length - 1 ? best.Substring(slash + 1) : best;
            }

            info.HasUpdate = info.Parsed && AppVersion.IsNewer(info.Tag);

            Remember(info);

            if (!info.Parsed) Log("版本号无法解析：" + info.Tag + "（当作没有更新）");
            else if (info.AssetUrl.Length == 0) Log("这个 Release 里没有 zip 附件，无法自动更新（" + info.Tag + "）");

            return info;
        }

        /// <summary>把一次成功的结果记下来，供更新页直接复用（失败时不覆盖上一次的）</summary>
        private static void Remember(UpdateInfo info)
        {
            try
            {
                Last = info;
                LastAt = DateTime.UtcNow;
            }
            catch { }
        }

        /// <summary>发一次 HTTP 请求把接口内容读成字符串。失败返回 false 并填 error。</summary>
        private static bool TryGetJson(out string json, out string error)
        {
            json = "";
            error = "";

            try
            {
                EnsureTls();

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(ApiUrl);

                // GitHub 接口强制要求带 User-Agent，不带直接 403
                req.UserAgent = "ConvenientToolbox-Updater";
                req.Accept = "application/vnd.github+json";
                req.Timeout = TimeoutMs;
                req.ReadWriteTimeout = TimeoutMs;
                req.AllowAutoRedirect = true;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream s = resp.GetResponseStream())
                using (StreamReader r = new StreamReader(s, Encoding.UTF8))
                {
                    json = r.ReadToEnd();
                }

                if (string.IsNullOrEmpty(json))
                {
                    error = "接口返回了空内容";
                    Log(error);
                    return false;
                }

                return true;
            }
            catch (WebException we)
            {
                // 这里把常见情况翻译成人话，日志里能直接看出是"网"还是"仓库"
                HttpWebResponse r = we.Response as HttpWebResponse;
                if (r != null)
                {
                    int code = (int)r.StatusCode;
                    if (code == 404) error = "仓库或 Release 不存在（404）";
                    else if (code == 403) error = "GitHub 接口访问次数超限或需要认证（403）";
                    else error = "服务器返回 " + code;
                }
                else
                {
                    error = we.Status == WebExceptionStatus.Timeout
                        ? "请求超时（网络太慢或被拦截）"
                        : "网络错误：" + we.Message;

                    // 【为什么要多这一步诊断】"无法连接到远程服务器"这句话对用户等于没说：
                    // 他既不知道是公司网络封了，还是 hosts 被某个加速工具改坏了。
                    // 最常见的一种是：hosts 把 api.github.com 指向 127.0.0.1，
                    // 而这个端口上根本没有服务 —— 表现就是"瞬间失败"，跟断网一模一样。
                    string hint = DiagnoseDns();
                    if (hint != null) error = hint;
                }

                Log("请求失败：" + error);
                return false;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + " - " + ex.Message;
                Log("请求异常：" + error);
                return false;
            }
        }

        /// <summary>
        /// 打开 TLS 1.2。.NET 4.8 默认通常已经够用，但有些机器被组策略改过，
        /// 不显式打开会直接报"基础连接已关闭"。
        /// </summary>
        private static void EnsureTls()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch { }
        }

        #endregion

        #region 极简 JSON 取值（不引第三方库）

        /// <summary>
        /// 从 JSON 里取一个字符串字段的值。取不到返回空串。
        ///
        /// 【为什么不引 Newtonsoft.Json / System.Text.Json】
        /// 插件是给同事装在自己电脑上的，多一个 DLL 就多一个"缺失/版本不对"的故障点。
        /// 我们只需要 Release 里的三个字段，手写一个 30 行的扫描器足够，
        /// 而且它不会因为 JSON 里有嵌套、数组而取错 —— 只认 "键": "值" 这一种形状。
        /// </summary>
        private static string ReadStringField(string json, string key)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return "";

            string needle = "\"" + key + "\"";
            int i = json.IndexOf(needle, StringComparison.Ordinal);
            if (i < 0) return "";

            i += needle.Length;

            // 跳过冒号和空白，必须落在一个引号上
            while (i < json.Length && (json[i] == ' ' || json[i] == '\t' || json[i] == '\r' ||
                                       json[i] == '\n' || json[i] == ':'))
            {
                i++;
            }

            if (i >= json.Length || json[i] != '"') return "";
            i++;

            StringBuilder sb = new StringBuilder();

            while (i < json.Length)
            {
                char c = json[i];

                if (c == '\\')
                {
                    i++;
                    if (i >= json.Length) break;

                    char e = json[i];
                    if (e == 'n') sb.Append('\n');
                    else if (e == 'r') sb.Append('\r');
                    else if (e == 't') sb.Append('\t');
                    else if (e == 'b') sb.Append('\b');
                    else if (e == 'f') sb.Append('\f');
                    else if (e == 'u')
                    {
                        // \u4e2d 这种四位数转义
                        if (i + 4 < json.Length)
                        {
                            int code;
                            if (int.TryParse(json.Substring(i + 1, 4),
                                             System.Globalization.NumberStyles.HexNumber,
                                             System.Globalization.CultureInfo.InvariantCulture,
                                             out code))
                            {
                                sb.Append((char)code);
                            }
                            i += 4;
                        }
                    }
                    else sb.Append(e);   // \" \\ \/ 都落在这里
                }
                else if (c == '"')
                {
                    break;   // 字符串结束
                }
                else
                {
                    sb.Append(c);
                }

                i++;
            }

            return sb.ToString();
        }

        /// <summary>取出所有同名键的字符串值（用于把一整个附件列表捞出来）</summary>
        private static List<string> ReadAllStrings(string json, string key)
        {
            List<string> list = new List<string>();
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key)) return list;

            string needle = "\"" + key + "\"";
            int from = 0;

            while (from < json.Length)
            {
                int i = json.IndexOf(needle, from, StringComparison.Ordinal);
                if (i < 0) break;

                string v = ReadStringField(json.Substring(i), key);
                if (v.Length > 0 && !list.Contains(v)) list.Add(v);

                from = i + needle.Length;
            }

            return list;
        }

        #endregion

        #region 日志

        /// <summary>更新相关日志的路径（出问题让用户发这个文件）</summary>
        /// <summary>
        /// 判断"连不上"是不是域名被 hosts 指到了本机。
        /// 返回 null 表示没发现这个特征（那就照实报网络错误）。
        /// </summary>
        private static string DiagnoseDns()
        {
            try
            {
                IPAddress[] ips = Dns.GetHostAddresses(new Uri(ApiUrl).Host);

                foreach (IPAddress ip in ips)
                {
                    if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any))
                    {
                        return "域名 " + new Uri(ApiUrl).Host + " 被解析到 " + ip +
                               "（通常是 hosts 文件里有拦截条目）。请检查 " +
                               System.IO.Path.Combine(
                                   Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                                   @"System32\drivers\etc\hosts");
                    }
                }
            }
            catch { }

            return null;
        }

        public static string LogPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "ConvenientToolbox", "update-log.txt");
            }
        }

        /// <summary>追加一行日志。任何情况下都不许抛异常。</summary>
        public static void Log(string message)
        {
            try
            {
                string path = LogPath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                // 文件超过 200KB 就清空重来，免得越滚越大
                try
                {
                    FileInfo fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 200 * 1024) File.Delete(path);
                }
                catch { }

                File.AppendAllText(path,
                    "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + message + Environment.NewLine,
                    Encoding.UTF8);
            }
            catch { }
        }

        #endregion
    }
}
