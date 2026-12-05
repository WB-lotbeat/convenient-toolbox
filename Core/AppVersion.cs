using System;

namespace ConvenientToolbox.Core
{
    /// <summary>
    /// 插件自己的版本号 —— **自动更新整条链路的基准**。
    ///
    /// 【为什么版本号要"写死在代码里"】
    /// 更新逻辑的本质是一句话：拿"网上的版本"和"这个 DLL 自己的版本"比大小。
    /// 如果版本号靠人工在别处维护，迟早会出现"DLL 是新的、版本号还是旧的"，
    /// 于是插件天天提示你更新，装完还提示 —— 用户会直接关掉更新功能。
    /// 所以版本号必须跟着代码一起编译进 DLL。
    ///
    /// 【改版本要改两处，必须保持一致】
    ///   1. 本文件的 <see cref="Value"/>       —— 比较大小用的
    ///   2. Properties\AssemblyInfo.cs 里的
    ///      AssemblyVersion / AssemblyFileVersion —— 写进 DLL 文件属性的
    /// 两处不一致时不会崩，但"文件属性里看到的版本"和"插件自己认为的版本"会打架，
    /// 排查起来很费劲。所以下面 <see cref="CheckConsistency"/> 会在启动时核对并写日志。
    ///
    /// 【版本号规则（和 GitHub 的 tag 一一对应）】
    ///   主版本.次版本.修订号      例如 1.1.0
    ///   · 主版本：界面/数据结构大改、老配置可能不兼容；
    ///   · 次版本：加功能；
    ///   · 修订号：只修 bug。
    /// GitHub 上的 tag 写成 v1.1.0（多个 v 前缀），本文件里**不写 v**。
    /// </summary>
    public static class AppVersion
    {
        /// <summary>
        /// 当前版本。发版时改这里 + AssemblyInfo.cs，两处必须一样。
        /// </summary>
        public const string Value = "1.2.8";

        /// <summary>解析后的版本对象；解析失败时为 null</summary>
        public static Version Current
        {
            get
            {
                Version v;
                return TryParse(Value, out v) ? v : null;
            }
        }

        /// <summary>给界面显示用，例如「1.1.0」</summary>
        public static string Display
        {
            get { return Value; }
        }

        /// <summary>
        /// 把 "v1.1.0" / "1.1.0" / "1.1.0-beta.2" 这类文本解析成 Version。
        ///
        /// 【为什么要自己写而不直接用 Version.Parse】
        /// GitHub 的 tag 前面习惯带一个 v，后缀可能带 -beta；
        /// Version.Parse("v1.1.0") 会直接抛异常，"1.1.0-beta" 也不行。
        /// 这里先把 v 去掉、再只截取"数字和点"这一段，剩下的统统忽略，
        /// 三条常见写法就都能吃了。
        /// </summary>
        public static bool TryParse(string text, out Version version)
        {
            version = null;

            if (string.IsNullOrEmpty(text)) return false;

            string s = text.Trim();
            if (s.Length == 0) return false;

            // 去掉开头的 v / V（"v1.1.0" → "1.1.0"）
            if (s[0] == 'v' || s[0] == 'V') s = s.Substring(1).Trim();
            if (s.Length == 0) return false;

            // 只保留开头的「数字 / 点」，遇到 '-' '+' ' ' 就停
            int end = 0;
            while (end < s.Length && (char.IsDigit(s[end]) || s[end] == '.')) end++;
            s = s.Substring(0, end);

            if (s.Length == 0) return false;

            string[] parts = s.Split('.');
            if (parts.Length == 0 || parts.Length > 4) return false;

            // 不足 4 段的补 0：Version 要求 2~4 段，且要能转成整数
            int[] nums = new int[4];
            for (int i = 0; i < 4; i++)
            {
                if (i < parts.Length && parts[i].Length > 0)
                {
                    int n;
                    if (!int.TryParse(parts[i], out n)) return false;
                    if (n < 0) return false;
                    nums[i] = n;
                }
                else
                {
                    nums[i] = 0;
                }
            }

            version = new Version(nums[0], nums[1], nums[2], nums[3]);
            return true;
        }

        /// <summary>
        /// 比大小：remote 比本地新返回 true。
        /// 任意一边解析不出来时返回 false —— 拿不准就不提示更新，
        /// 宁可漏一次提示，也不要因为一个格式奇怪的 tag 天天弹窗。
        /// </summary>
        public static bool IsNewer(string remoteTag)
        {
            Version remote;
            if (!TryParse(remoteTag, out remote)) return false;

            Version local = Current;
            if (local == null) return false;

            return remote > local;
        }

        /// <summary>
        /// 核对「本文件里的版本」和「DLL 文件属性里的版本」是否一致。
        /// 不一致只在日志里写一条，不弹窗、不阻断 —— 它不影响使用，只影响排查。
        /// </summary>
        public static void CheckConsistency()
        {
            try
            {
                Version asm = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                Version mine = Current;
                if (asm == null || mine == null) return;

                // AssemblyVersion 通常是 4 段（1.1.0.0），本文件是 3 段（1.1.0），
                // 所以只比前三段。
                if (asm.Major != mine.Major || asm.Minor != mine.Minor || asm.Build != mine.Build)
                {
                    UpdateChecker.Log("【版本不一致】AppVersion.Value=" + Value +
                                      "，但 DLL 文件版本=" + asm.ToString() +
                                      "。请把 Properties\\AssemblyInfo.cs 里的版本改成一致。");
                }
            }
            catch
            {
                // 核对失败无所谓，绝不能因为它影响插件加载
            }
        }
    }
}
