using System;

namespace ConvenientToolbox.Models
{
    /// <summary>
    /// 零件类型的"词汇表"。
    ///
    /// 这些中文字符串会同时出现在：读属性、写属性、界面下拉框、白名单默认值、配置名比对上。
    /// 如果每个地方各写一遍 "钣金件"，某天改一个字就得改十个文件，还容易漏。
    /// 集中在这里，改一处全同步。
    /// </summary>
    public static class PartTypeCatalog
    {
        /// <summary>自定义属性名，固定为「零件类型」</summary>
        public const string PropertyName = "零件类型";

        /// <summary>子装配体的类型值</summary>
        public const string AssemblyType = "装配体";

        /// <summary>筛选项：属性为空或不存在</summary>
        public const string NoType = "无零件类型";

        /// <summary>筛选项：填了值但不在「合法零件类型」清单里</summary>
        public const string UnknownType = "类型异常";

        /// <summary>筛选项：显示全部</summary>
        public const string All = "全部";

        /// <summary>
        /// 筛选项：所有子装配体（按"是不是装配体文档"筛，不看类型值）。
        /// 统计卡「子装配体」点一下就用它 —— 子装配未必填了「装配体」这个类型，
        /// 用类型筛会漏掉一大半。
        /// </summary>
        public const string SubAssembly = "子装配体";

        /// <summary>
        /// 筛选项：需要人工处理的（未填写 + 不在本次检查勾选的范围内）。
        /// 「一键检查」跑完后会自动切到这个筛选，把有问题的零件直接摆在你面前。
        /// </summary>
        public const string Anomaly = "待处理";

        /// <summary>
        /// 清单里"这个零件没填类型"的显示文字。
        /// 注意它只是显示用的占位符，**不是**真实的零件类型值，不能写进属性。
        /// </summary>
        public const string NoTypeDisplay = "（未填写）";

        /// <summary>
        /// 出厂默认白名单。
        /// 注意：白名单是"可在界面里增删并保存到本地"的，这里只是第一次运行时的初始值，
        /// 实际以 WhitelistStore 读到的文件内容为准。
        /// </summary>
        public static string[] DefaultWhitelist()
        {
            return new string[] { "钣金件", "外购件", "加工件", "厂标件", AssemblyType };
        }

        /// <summary>
        /// 某个类型"出厂默认"是否生成同名配置。
        ///
        /// 只有「装配体」是 false：子装配填「装配体」只是给类型做标识，
        /// 在装配体里再为它单开一个"只显示子装配"的配置没有意义 ——
        /// 那会把用户真正要的整机视图切成两半。其余类型默认都生成。
        /// </summary>
        public static bool DefaultGeneratesConfig(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return true;
            return !string.Equals(typeName.Trim(), AssemblyType, StringComparison.OrdinalIgnoreCase);
        }
    }
}
