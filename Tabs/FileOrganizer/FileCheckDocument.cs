using System;
using System.Collections.Generic;
using ConvenientToolbox.Tabs.ConfigOrganizer;
using SolidWorks.Interop.sldworks;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    // 【这里原来还有一个「打开状态」检查项，已经删掉，别再捡回来】
    // 最初按需求写了"文件正被打开 / 有未保存修改 → 必处理"。真机上跑一次就发现两件事：
    //   1. 用户本来就是开着总装来整理的，这条几乎每个文件都会报一遍 —— 53 个文件报 22 条，
    //      没有信息量，只会让人以为程序坏了；
    //   2. 它想解决的问题（搬完文件后一存盘又写回旧路径）**检查阶段解决不了**，
    //      提示一万遍也不如执行时直接把文档收干净。
    // 所以改成执行阶段的既定动作：搬之前先保存再关闭（见 FileOrgDocGuard），
    // 检查清单只回答"文件本身有没有毛病"，不再管"你开着几个窗口"。

    /// <summary>
    /// 检查项①：虚拟件。
    ///
    /// 【什么是虚拟件】皮带、链条、草图驱动的构件、以及"插入 → 零部件 → 新零件"建的内嵌件，
    /// 它们存在于装配体文件**内部**，磁盘上没有独立文件，所以 GetPathName() 返回空字符串。
    ///
    /// 【为什么必须先报告】虚拟件在整理时是个死结：
    /// 没有文件 → 无法复制 → 目标装配体打开后这些件还是"内嵌在源总装里"的状态；
    /// 更麻烦的是，一旦源总装被删（移动模式），它们就跟着没了。
    /// 所以在动手搬之前，必须让用户知道"这几个件得先落盘"。
    /// </summary>
    public class FileCheckVirtual : IFileCheck
    {
        public string Name
        {
            get { return "虚拟件"; }
        }

        public void Run(FileCheckContext ctx, List<FileCheckIssue> issues)
        {
            if (ctx == null || ctx.Records == null) return;

            try
            {
                foreach (PartRecord r in ctx.Records)
                {
                    if (!FileCheckUtil.IsVirtual(r)) continue;

                    FileCheckIssue it = new FileCheckIssue();
                    it.Severity = FileCheckSeverity.Warn;
                    it.Category = "虚拟件";
                    it.Target = r.Name;
                    it.FilePath = r.FilePath == null ? "" : r.FilePath;
                    it.Message = "这是装配体内部的虚拟件（皮带/链条/内嵌件/虚拟子装配），磁盘上没有独立文件，" +
                                 "整理时不会跟着走。点下方「一键保存虚拟/Toolbox 文件」可以自动把它" +
                                 "存成外部文件（存到它所属父装配体的目录里）。";
                    it.FixHint = "一键保存（下方按钮）";
                    issues.Add(it);
                }
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log(Name, ex);
            }
        }

    }

    /// <summary>
    /// 检查项②：文件缺失。
    ///
    /// 【为什么只报告不修】路径写着但文件不在，说明装配体的引用已经断了。
    /// 这时候整理只会把"断掉的引用"原样复制过去 —— 修不了，也不该假装能修。
    /// 正确的顺序是：先让用户在 SolidWorks 里把丢失的件找回来（打开时的"查找文件"对话框），
    /// 再来整理。
    /// </summary>
    public class FileCheckMissing : IFileCheck
    {
        public string Name
        {
            get { return "文件缺失"; }
        }

        public void Run(FileCheckContext ctx, List<FileCheckIssue> issues)
        {
            if (ctx == null || ctx.Records == null) return;

            try
            {
                foreach (PartRecord r in ctx.Records)
                {
                    string path = r.FilePath;

                    // 虚拟件由①负责。这里必须用同一个判据，
                    // 否则"路径非空但其实是虚拟件"的那种会同时报虚拟件和文件缺失，两条互相矛盾。
                    if (string.IsNullOrEmpty(path) || FileCheckUtil.IsVirtual(r)) continue;
                    if (FileCheckUtil.Exists(path)) continue;

                    FileCheckIssue it = new FileCheckIssue();
                    it.Severity = FileCheckSeverity.Error;
                    it.Category = "文件缺失";
                    it.Target = r.Name;
                    it.FilePath = path;
                    it.Message = "路径指向的文件不存在（" + path + "）。装配体的这个引用已经断了，" +
                                 "整理会把断引用一起带过去。请先用 SolidWorks 的「查找文件」把它找回来。";
                    it.FixHint = "手动修复引用";
                    issues.Add(it);
                }
            }
            catch (Exception ex)
            {
                FileCheckUtil.Log(Name, ex);
            }
        }
    }
}
