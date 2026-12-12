using System;
using System.Collections.Generic;
using System.IO;

namespace ConvenientToolbox.Tabs.FileOrganizer
{
    /// <summary>
    /// 清理"看起来根本不该存在"的空目录。
    ///
    /// 【为什么需要它】
    /// SolidWorks 2018 打开某些装配体时，会在**文档所在目录**里建出
    /// `%SystemDrive%\ProgramData\Microsoft\Windows\Caches` 这样一串空目录
    /// （未展开的环境变量被当成普通文件夹名）。实测：把本插件停用、第三方插件全关，
    /// 只要打开那个总装就会出现，所以它来自 SolidWorks 本身，不是插件写出来的。
    /// 用户在自己的项目文件夹里看到这种目录只会以为程序出错了，而且还得手工删。
    ///
    /// 【清理守则：宁可少删】
    ///   · 只看整理目标目录下的**第一层**子目录；
    ///   · 名字里必须带 `%`（`%SystemDrive%` 这类），其它名字一律不碰；
    ///   · 必须完全空（递归下去一个文件都没有）；
    ///   · 删不掉就跳过，不报错、不重试。
    /// 这四条少一条都可能误删用户的东西，所以写死在这里，不当参数。
    /// </summary>
    public static class FileOrgCleaner
    {
        /// <summary>清理目标目录下第一层的"空 + 名字带 % 的文件夹"，返回被删掉的目录名</summary>
        public static List<string> RemoveStrayEnvFolders(string root)
        {
            List<string> removed = new List<string>();

            if (string.IsNullOrEmpty(root)) return removed;

            string[] dirs = null;
            try { dirs = Directory.GetDirectories(root); }
            catch { return removed; }

            if (dirs == null) return removed;

            foreach (string dir in dirs)
            {
                try
                {
                    string name = Path.GetFileName(dir);
                    if (string.IsNullOrEmpty(name)) continue;
                    if (name.IndexOf('%') < 0) continue;       // 只认 %XXX% 这种名字
                    if (!IsEmptyTree(dir)) continue;           // 必须一个文件都没有

                    Directory.Delete(dir, true);
                    removed.Add(name);
                }
                catch
                {
                    // 删不掉（被占用、没权限）就算了 —— 清理是顺手做的事，不能影响整理结果
                }
            }

            return removed;
        }

        /// <summary>整棵树里有没有文件（有任何一个文件就返回 false）</summary>
        private static bool IsEmptyTree(string dir)
        {
            try
            {
                foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    return false;
                }
            }
            catch
            {
                // 读不进去就当"不空"，宁可不删
                return false;
            }

            return true;
        }
    }
}