using System.Collections.Generic;
using ConvenientToolbox.Tabs.AutoDrawing;
using ConvenientToolbox.Tabs.ConfigOrganizer;
using ConvenientToolbox.Tabs.FileOrganizer;
using ConvenientToolbox.Tabs.Updater;

namespace ConvenientToolbox.Addin
{
    /// <summary>
    /// 功能注册表——整个工具箱的"功能清单"。
    ///
    /// ★ 新增一个功能，只需要在这里加一行，然后去 SwAddin 加对应的回调方法。
    ///   工具栏按钮会自动出现，点它就是打开这个功能自己的窗口，框架代码一行不用改。
    /// </summary>
    public static class FeatureRegistry
    {
        public static List<IToolboxFeature> CreateAll()
        {
            List<IToolboxFeature> list = new List<IToolboxFeature>();

            // ① 配置整理（当前已实现）
            list.Add(new ConfigOrganizerFeature());

            // ② 插件更新：从 GitHub Release 读版本号，可一键更新
            list.Add(new UpdaterFeature());

            // ③ 文件整理：按装配层级和零件类型把文件整理到标准目录（当前为 M1：检查 + 计划 + 预览）
            list.Add(new FileOrganizerFeature());

            // ④ 自动出图：先做只读零件扫描和参数台账
            list.Add(new AutoDrawingFeature());



            // ⑤ 以后的功能写在这里，例如：
            // list.Add(new BomExportFeature());
            // list.Add(new BatchRenameFeature());

            return list;
        }
    }
}
