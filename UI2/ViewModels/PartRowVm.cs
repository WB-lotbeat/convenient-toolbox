using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using ConvenientToolbox.Models;
using ConvenientToolbox.Tabs.ConfigOrganizer;

namespace ConvenientToolbox.UI2.ViewModels
{
    /// <summary>
    /// 清单里的一行（WPF 版）。
    ///
    /// 【和 PartRecord 的关系】
    /// PartRecord 是"扫描结果"，属于数据层，字段多为原始值；本类只负责把它翻译成
    /// 界面要显示的样子（分类标签、图号、颜色分类键），并承接用户改类型这件事。
    /// 改类型不改 PartRecord.PartType，只写 EditedType —— 这样"撤销"就是把它设回 null。
    /// </summary>
    public sealed class PartRowVm : ObservableObject
    {
        private readonly PartRecord _record;

        /// <summary>当前显示的类型（改过就是改后的值）</summary>
        private string _selectedType = "";

        /// <summary>判断"这个类型算不算合法"（取自白名单）。为 null 时一律算合法。</summary>
        private readonly Func<string, bool> _isLegal;

        public PartRowVm(PartRecord record, int index, ObservableCollection<string> typeOptions,
                         Func<string, bool> isLegal)
        {
            _record = record;
            TypeOptions = typeOptions;
            _isLegal = isLegal;
            _selectedType = record == null ? "" : record.EffectiveType;
            No = index.ToString();
        }

        public PartRecord Record { get { return _record; } }

        /// <summary>行号（按当前筛选后的顺序重排，而不是扫描时的序号）</summary>
        public string No { get; private set; }

        public string Name
        {
            get
            {
                if (_record == null) return "";
                return string.IsNullOrEmpty(_record.Name) ? _record.FileName : _record.Name;
            }
        }

        /// <summary>图号 = 文件名去掉扩展名（他们的命名规则里文件名就是图号）</summary>
        public string Code
        {
            get
            {
                if (_record == null) return "";
                string f = _record.FileName;
                return string.IsNullOrEmpty(f) ? "—" : Path.GetFileNameWithoutExtension(f);
            }
        }

        public string Config
        {
            get { return _record == null || string.IsNullOrEmpty(_record.Config) ? "默认" : _record.Config; }
        }

        /// <summary>层级路径，鼠标停上去能看到零件挂在哪</summary>
        public string Tooltip
        {
            get
            {
                if (_record == null) return "";
                string s = _record.FilePath;
                if (!string.IsNullOrEmpty(_record.Hierarchy)) s = s + "\n位置：" + _record.Hierarchy;
                if (!string.IsNullOrEmpty(_record.Note)) s = s + "\n备注：" + _record.Note;
                if (!string.IsNullOrEmpty(_record.ProbeInfo)) s = s + "\n" + _record.ProbeInfo;
                return s;
            }
        }

        public ObservableCollection<string> TypeOptions { get; private set; }

        /// <summary>
        /// 下拉里选的值。空字符串代表"没填"。
        /// 选成和原值一样就把 EditedType 清掉 —— 否则"改了又改回来"也会算成待写入项。
        /// </summary>
        public string SelectedType
        {
            get { return _selectedType; }
            set
            {
                string v = value == null ? "" : value.Trim();

                if (!Set(ref _selectedType, v)) return;

                if (_record != null)
                {
                    string original = _record.DisplayType;
                    if (string.Equals(v, original, StringComparison.Ordinal))
                    {
                        _record.RevertEdit();
                    }
                    else
                    {
                        _record.EditedType = v;
                    }
                }

                Raise("IsDirty");
                Raise("Kind");
                Raise("TypeLabel");
                Raise("StatusText");
                Raise("IsIllegal");

                EditedChangedHandler h = Edited;
                if (h != null) h(this);
            }
        }

        /// <summary>胶囊上显示的文字：空值显示"未填写"，不要留一片空白让人以为坏了</summary>
        public string TypeLabel
        {
            get { return string.IsNullOrEmpty(_selectedType) ? "未填写" : _selectedType; }
        }

        /// <summary>用户在这一行上改过类型、还没写入</summary>
        public bool IsDirty
        {
            get { return _record != null && _record.IsDirty; }
        }

        /// <summary>界面上"这个零件现在算什么状态"：无类型 / 未知 / 具体类型</summary>
        public string Kind
        {
            get
            {
                if (_record == null) return "";

                // 读不到属性 ≠ 没填属性，这两种必须分开显示，
                // 否则用户会去给一个本来就填了类型的零件再加一次属性
                if (_record.ReadFailed || !_record.Loaded) return "未知";

                string t = _selectedType;
                return string.IsNullOrEmpty(t) ? "无类型" : t;
            }
        }

        /// <summary>只给样式触发器用：这一行在"完全正常"时不加任何异常色</summary>
        public bool IsOk
        {
            get { return Kind != "未知" && Kind != "无类型"; }
        }

        public bool IsUnknown { get { return Kind == "未知"; } }
        public bool IsNoType { get { return Kind == "无类型"; } }

        /// <summary>
        /// 填了类型、但不在「合法零件类型」清单里。
        /// 这种零件**不会**被生成配置（生成器只按清单里的类型建配置），
        /// 所以必须显眼地标出来，否则用户会以为它已经在流程里了。
        /// </summary>
        public bool IsIllegal
        {
            get
            {
                if (IsUnknown || IsNoType) return false;
                if (_isLegal == null) return false;
                return !_isLegal(_selectedType);
            }
        }

        /// <summary>行尾那句话：待写入的提醒 / 读取失败的原因</summary>
        public string StatusText
        {
            get
            {
                if (IsIllegal) return "不在清单";
                if (IsDirty) return "待写入";
                if (IsUnknown) return "读取失败";
                if (IsNoType) return _record != null && _record.IsAssembly ? "子装配未填" : "未填写";
                return "";
            }
        }

        /// <summary>编号重排：筛选后行号要连续，不能跳号</summary>
        public void SetNo(int n)
        {
            No = n.ToString();
            Raise("No");
        }

        public void RefreshAll()
        {
            Raise("Kind");
            Raise("IsDirty");
            Raise("IsOk");
            Raise("IsUnknown");
            Raise("IsNoType");
            Raise("IsIllegal");
            Raise("StatusText");
        }

        public delegate void EditedChangedHandler(PartRowVm row);

        /// <summary>改完通知 ViewModel 重算统计和按钮状态</summary>
        public event EditedChangedHandler Edited;

        /// <summary>可以提交写入：改过、且改成的值不是空</summary>
        public bool CanWrite
        {
            get { return IsDirty && _record != null && _record.EffectiveType.Length > 0; }
        }
    }
}
