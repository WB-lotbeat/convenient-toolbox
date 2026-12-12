using System;

namespace ConvenientToolbox.UI2.ViewModels
{
    /// <summary>
    /// 「零件类型」清单里的一条：类型名 + 是否生成同名配置。
    ///
    /// 【为什么要有这个开关】
    /// 白名单管两件事，但它们其实不是一回事：
    ///   · 合法性 —— 清单里的值算正常，不报警；不在清单里的值会被标红成"不在清单"；
    ///   · 生成配置 —— 只有勾上的类型，才会在"生成配置"时为装配体建同名配置。
    /// 典型例子：「装配体」是子装配的类型标识，合法，但不需要在装配体里
    /// 为它单开一个只显示子装配的配置，所以它默认不勾。
    ///
    /// 改动一律立刻落盘（写 whitelist.txt），不做"暂存 + 保存按钮"——
    /// 这种几十行的小清单，用户最怕的是"改了没生效"，不是"改错了没法撤销"。
    /// </summary>
    public sealed class TypeChoiceVm : ObservableObject
    {
        private readonly Action<string, bool> _onToggle;
        private bool _generates;

        public TypeChoiceVm(string name, bool generates, Action<string, bool> onToggle)
        {
            Name = name;
            _generates = generates;
            _onToggle = onToggle;
        }

        public string Name { get; private set; }

        public bool Generates
        {
            get { return _generates; }
            set
            {
                if (!Set(ref _generates, value)) return;
                if (_onToggle != null) _onToggle(Name, value);
            }
        }

        /// <summary>右键菜单/删除按钮用：这一条允许删吗（装配体这类基础项不允许）</summary>
        public bool CanRemove { get { return true; } }
    }
}