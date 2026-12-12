using ConvenientToolbox.Models;

namespace ConvenientToolbox.Tabs.ConfigOrganizer
{
    /// <summary>
    /// 一个零部件在界面上的"一行数据"。
    ///
    /// 【为什么要这个类】SolidWorks 的 IComponent2 是 COM 对象，直接塞给表格控件很危险
    /// （控件会一直持有 COM 引用，关闭文档后就变成野指针，SW 会崩）。
    /// 所以把需要显示的信息先抄成普通字符串，COM 引用只在需要操作时用一下。
    /// </summary>
    public class PartRecord
    {
        /// <summary>组件实例名，例如 "底板-1"</summary>
        public string Name { get; set; }

        /// <summary>零件文件名，例如 "底板.SLDPRT"（虚拟件可能为空）</summary>
        public string FileName { get; set; }

        /// <summary>零件完整路径</summary>
        public string FilePath { get; set; }

        /// <summary>该组件引用的配置名</summary>
        public string Config { get; set; }

        /// <summary>自定义属性【零件类型】的原始值（可能为空）</summary>
        public string PartType { get; set; }

        /// <summary>
        /// 自定义属性里**到底有没有**【零件类型】这一行。
        ///
        /// 【为什么不能只看 PartType 是不是空】
        /// 三种情况都会让 PartType 变成空字符串，但处理方式不一样：
        ///   · 属性根本不存在   → PropertyExists = false，需要在属性管理器里"新增"；
        ///   · 属性存在但值是空 → PropertyExists = true，只需要"填值"；
        ///   · 模型没加载       → Loaded = false，先还原零件再说。
        /// 之前界面把三种情况混在一起显示"未填写"，用户没法判断到底该做什么。
        /// </summary>
        public bool PropertyExists { get; set; }

        /// <summary>是不是子装配体（按文件扩展名 .SLDASM 判断）</summary>
        public bool IsAssembly { get; set; }

        /// <summary>
        /// 在这个零部件被扫描时的配置下，它是**被压缩**的。
        ///
        /// 【为什么要记这个】压缩件虽然还能靠"临时打开文件"读到属性，但它本来不参与当前视图；
        /// 用户按当前配置生成配置时，这些件的显示状态会被重新写一遍，结果常常跟他想看的不一样。
        /// 所以扫描完、生成前要能报出"总装里有 N 个件是压缩的"，让用户决定是先处理还是照旧生成。
        /// </summary>
        public bool Suppressed { get; set; }

        /// <summary>
        /// 在这个配置下它是**被隐藏**的（Visible = false）。
        /// 隐藏≠压缩：隐藏件仍然参与运算、也读得到属性，只是屏幕上不画。
        /// 但它同样会让"我以为总装里没有这个东西"变成误判，所以一起报出来。
        /// </summary>
        public bool Hidden { get; set; }

        /// <summary>压缩或隐藏（生成前要提示的就是这一类）</summary>
        public bool NotShown
        {
            get { return Suppressed || Hidden; }
        }

        /// <summary>
        /// 属性到底查到了什么程度的一句话说明（给清单「说明」列用）。
        /// 例如「【零件类型】属性不存在（已查：配置「默认」、文档级、其它 2 个配置）」。
        ///
        /// 【为什么单独存一份】用户反复反馈"没填类型的零件查不出来"，
        /// 但插件到底有没有问过这个零件的属性表，界面上看不出来。
        /// 把"查了哪些地方、结论是什么"写在这一列，出问题时一眼能定位。
        /// </summary>
        public string ProbeInfo { get; set; }

        /// <summary>
        /// 属性表本身读取失败（不是"没有属性"，是接口没问到）。
        /// 这种情况不能归入"没有零件类型"，否则会误导用户去新增一个本来就有的属性。
        /// </summary>
        public bool ReadFailed { get; set; }

        /// <summary>层级路径，例如 "总装 / 机架 / 底板-1"</summary>
        public string Hierarchy { get; set; }

        /// <summary>层级深度，顶层零件 = 1</summary>
        public int Depth { get; set; }

        /// <summary>模型是否已加载（轻化/压缩的零件读不到属性）</summary>
        public bool Loaded { get; set; }

        /// <summary>读取过程中的异常说明，正常时为空</summary>
        public string Note { get; set; }

        /// <summary>
        /// 原始 COM 引用（IComponent2）。只在"写入属性"时才用到，
        /// 界面层不直接碰它，统一由服务层转换。
        ///
        /// 【注意】这个引用可能失效：用户重新打开文档、删掉/替换零件、SW 内部重建装配树之后，
        /// 它就成了野指针。所以写入时**不直接依赖它**，优先按 ComponentPath 重新定位，
        /// 这里只作为兜底。
        /// </summary>
        public object Component { get; set; }

        /// <summary>
        /// 组件在装配树中的实例路径，例如 "总装-1/机架-2/底板-1"。
        ///
        /// 这是**唯一**的：同一个零件被引用 10 次，10 个实例的路径各不相同，
        /// 而文件路径、组件名都可能重复。写入属性前用它在当前装配体里重新找到那个组件，
        /// 这样即使缓存的 COM 引用失效了也能写对地方。
        /// </summary>
        public string ComponentPath { get; set; }

        /// <summary>
        /// 在清单里手工改过的零件类型。
        /// null = 没改过；空字符串 = 用户改成了空（视为无效，不会写入）。
        /// 界面层只改这个字段，真正的属性写入由「写入修改」按钮统一执行。
        /// </summary>
        public string EditedType { get; set; }

        /// <summary>是否在清单里改过、还没写入属性</summary>
        public bool IsDirty
        {
            get { return EditedType != null; }
        }

        /// <summary>
        /// 界面上"当前应该看到"的类型值：
        /// 改过就用改后的值，没改过就用原始值。
        /// 筛选、统计、写入校验都读这个，而不是直接读 PartType。
        /// </summary>
        public string EffectiveType
        {
            get
            {
                if (EditedType != null) return EditedType.Trim();

                string t = DisplayType;
                return t == null ? "" : t.Trim();
            }
        }

        /// <summary>撤销手工修改，回到属性里的原值</summary>
        public void RevertEdit()
        {
            EditedType = null;
        }

        /// <summary>
        /// 用于显示和校验的类型值：属性有值就用属性值，否则为空字符串。
        ///
        /// 【注意这里曾经有个坑】
        /// 旧版本会在"属性为空 + 是子装配体"时自动返回「装配体」，
        /// 想让子装配免填类型。结果就是：**所有没填类型的子装配都被当成合格件**，
        /// 「一键检查」永远查不出它们，用户看到的现象就是"装配体没被识别出来"。
        /// 现在一律按"属性里写了什么"算：没写就是没写，界面上归入「无零件类型」。
        /// 「装配体」只能由用户自己填进属性里，不能由程序猜。
        /// </summary>
        public string DisplayType
        {
            get
            {
                return string.IsNullOrEmpty(PartType) ? "" : PartType.Trim();
            }
        }

        /// <summary>属性不存在 / 值为空 —— 都属于"没填类型"</summary>
        public bool HasType
        {
            get { return DisplayType.Length > 0; }
        }
    }
}
