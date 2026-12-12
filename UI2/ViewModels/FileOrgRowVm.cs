using System;
using ConvenientToolbox.Tabs.FileOrganizer;

namespace ConvenientToolbox.UI2.ViewModels
{
    /// <summary>
    /// 整理计划里的一行（WPF 版）。
    ///
    /// 【和 FileOrgEntry 的关系】
    /// FileOrgEntry 是纯数据（规划器产物），不带通知；表格要能"取消一行"立刻重算统计，
    /// 所以这里包一层，把 Excluded 的改动转成回调。
    /// 除此之外不复制任何判断逻辑 —— 类型文字、动作文字、体积文字全部直接问原对象，
    /// 避免两套口径慢慢跑偏（界面上写了"跳过"、执行时却搬了，是最难解释的 bug）。
    /// </summary>
    public sealed class FileOrgRowVm : ObservableObject
    {
        private readonly FileOrgEntry _entry;
        private readonly Action _onChanged;

        public FileOrgRowVm(FileOrgEntry entry, int index, Action onChanged)
        {
            _entry = entry;
            _onChanged = onChanged;
            No = index.ToString();
        }

        public FileOrgEntry Entry { get { return _entry; } }

        public string No { get; private set; }

        public string Name { get { return _entry.FileName; } }

        public string KindText { get { return _entry.KindText; } }

        public string ActionText { get { return _entry.ActionText; } }

        /// <summary>目标位置只显示相对路径：绝对路径太长，一行放不下。</summary>
        public string TargetText
        {
            get
            {
                // 跳过也把"它应该在哪"显示出来：用户才能确认它是真的已经在正确位置，
                // 而不是被无条件忽略了。虚拟件/Toolbox 件没有目标路径，仍然显示「—」。
                return string.IsNullOrEmpty(_entry.TargetRelative) ? "—" : _entry.TargetRelative;
            }
        }

        public string SizeText { get { return FileOrgEntry.SizeTextOf(_entry.Size); } }

        public string Reason { get { return _entry.Reason; } }

        public string Tooltip
        {
            get
            {
                string t = _entry.FileName;
                if (!string.IsNullOrEmpty(_entry.SourcePath)) t += "\n源：" + _entry.SourcePath;
                if (!string.IsNullOrEmpty(_entry.TargetPath)) t += "\n目标：" + _entry.TargetPath;
                if (!string.IsNullOrEmpty(_entry.Reason)) t += "\n说明：" + _entry.Reason;
                return t;
            }
        }

        /// <summary>勾掉这一行 = 不搬它（统计和执行都跟着变）</summary>
        public bool Excluded
        {
            get { return _entry.Excluded; }
            set
            {
                if (_entry.Excluded == value) return;
                _entry.Excluded = value;
                Raise("Excluded");
                Raise("ActionText");
                Raise("TargetText");
                if (_onChanged != null) _onChanged();
            }
        }

        // ---- 着色用：只暴露"是不是这一类"，颜色交给 XAML 的触发器 ----

        public bool IsTransfer { get { return _entry.WillTransfer; } }

        public bool IsConflict { get { return _entry.EffectiveAction == FileOrgAction.Conflict; } }

        public bool IsShared { get { return _entry.EffectiveAction == FileOrgAction.Shared; } }

        public bool IsUncategorized { get { return _entry.IsUncategorized; } }

        public bool IsSkip
        {
            get
            {
                return _entry.EffectiveAction == FileOrgAction.Skip
                    && !_entry.Excluded;      // 被用户勾掉的单独走"已排除"的样式
            }
        }
    }
}