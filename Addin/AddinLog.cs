using System;
using System.IO;
using System.Text;

namespace ConvenientToolbox.Addin
{
    /// <summary>
    /// 极简日志：往 %AppData%\ConvenientToolbox\addin-log.txt 追加一行。
    ///
    /// 【为什么需要它】插件在 SolidWorks 里是"哑运行"的 —— 出错了既不弹框也不好调试，
    /// 只能靠这种落盘日志看出到底哪一步失败了。比如"工具栏选项卡没出现"，
    /// 日志里就能直接看到是 CreateCommandGroup 失败、还是 AddCommandTab 返回了 null。
    ///
    /// 日志文件位置：%AppData%\ConvenientToolbox\addin-log.txt
    /// 每次插件加载会清空重写，所以文件里永远只保留"本次加载"的过程。
    /// </summary>
    public static class AddinLog
    {
        private static readonly object _lock = new object();

        /// <summary>日志目录，顺便保证它存在</summary>
        public static string Folder
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "ConvenientToolbox");

                try
                {
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                }
                catch
                {
                    // 连目录都建不了就退到临时目录，保证不因为日志把插件搞崩
                    dir = Path.GetTempPath();
                }
                return dir;
            }
        }

        public static string FilePath
        {
            get { return Path.Combine(Folder, "addin-log.txt"); }
        }

        /// <summary>清空日志（每次插件加载时调用，避免多天的记录混在一起）</summary>
        public static void Clear()
        {
            try
            {
                lock (_lock)
                {
                    if (File.Exists(FilePath)) File.Delete(FilePath);
                }
            }
            catch
            {
            }
        }

        /// <summary>写一行日志</summary>
        public static void Write(string message)
        {
            try
            {
                lock (_lock)
                {
                    string line = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message + Environment.NewLine;
                    File.AppendAllText(FilePath, line, Encoding.UTF8);
                }
            }
            catch
            {
                // 日志写失败绝不能影响插件本身
            }
        }

        /// <summary>写一行"缩进"日志，用来表示这是上一步的细节</summary>
        public static void Detail(string message)
        {
            Write("        " + message);
        }
    }
}
