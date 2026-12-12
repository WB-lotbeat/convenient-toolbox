using System;
using System.Collections.Generic;
using ConvenientToolbox.Models;

namespace ConvenientToolbox.Tabs.ConfigOrganizer
{
    /// <summary>
    /// 白名单存储：把「合法零件类型」清单存到磁盘，下次打开 SolidWorks 还在。
    ///
    /// 每个类型除了名字，还带一个开关：**是否生成同名配置**。
    /// 这个开关的意义：
    ///   · 勾上（默认）—— 生成配置时会为它建一个同名配置，比如「钣金件」；
    ///   · 不勾     —— 仍然算合法类型（不报异常、可以写入），但**不建配置**。
    ///     典型用法：「装配体」这类只作类型标识、不需要单独视图的项。
    ///
    /// 存放位置：C:\Users\你的用户名\AppData\Roaming\ConvenientToolbox\whitelist.txt
    /// 文件格式（每行一条）：`类型名|1` 表示生成配置，`类型名|0` 表示不生成。
    /// 老版本文件是纯 `类型名`，读到时按"生成配置"处理，不会丢失数据。
    /// </summary>
    public class WhitelistStore
    {
        /// <summary>当前白名单（按添加顺序）</summary>
        private readonly List<string> _items = new List<string>();

        /// <summary>每个类型是否生成同名配置；没有记录的按 true 处理</summary>
        private readonly Dictionary<string, bool> _generate =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>当前白名单（按添加顺序）</summary>
        public IList<string> Items
        {
            get { return _items; }
        }

        /// <summary>需要生成配置的类型（白名单里勾了"生成配置"的那些）</summary>
        public IList<string> ConfigItems
        {
            get
            {
                List<string> list = new List<string>();
                foreach (string t in _items)
                {
                    if (GeneratesConfig(t)) list.Add(t);
                }
                return list;
            }
        }

        /// <summary>清单文件的完整路径</summary>
        public string FilePath { get; private set; }

        public WhitelistStore()
        {
            string dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ConvenientToolbox");

            FilePath = System.IO.Path.Combine(dir, "whitelist.txt");
            Load();
        }

        /// <summary>从磁盘读取；文件不存在时用出厂默认值初始化</summary>
        public void Load()
        {
            _items.Clear();
            _generate.Clear();

            try
            {
                if (System.IO.File.Exists(FilePath))
                {
                    string[] lines = System.IO.File.ReadAllLines(FilePath);

                    foreach (string raw in lines)
                    {
                        string line = raw == null ? "" : raw.Trim();
                        if (line.Length == 0) continue;

                        string name = line;
                        bool gen = true;

                        int bar = line.LastIndexOf('|');
                        if (bar > 0 && bar < line.Length - 1)
                        {
                            name = line.Substring(0, bar).Trim();
                            string flag = line.Substring(bar + 1).Trim();
                            gen = (flag != "0");
                        }

                        if (name.Length == 0) continue;
                        if (_items.Contains(name)) continue;

                        _items.Add(name);
                        _generate[name] = gen;
                    }
                }
            }
            catch
            {
                // 读不到就当没有，下面会用默认值兜底
            }

            if (_items.Count == 0)
            {
                Reset();
            }
        }

        /// <summary>恢复出厂默认清单（全部生成配置）</summary>
        public void Reset()
        {
            _items.Clear();
            _generate.Clear();

            foreach (string t in PartTypeCatalog.DefaultWhitelist())
            {
                _items.Add(t);
                // 「装配体」默认不生成配置，其余默认生成（规则在 PartTypeCatalog 里，只写一处）
                _generate[t] = PartTypeCatalog.DefaultGeneratesConfig(t);
            }

            Save();
        }

        /// <summary>写回磁盘</summary>
        public void Save()
        {
            try
            {
                string dir = System.IO.Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                {
                    System.IO.Directory.CreateDirectory(dir);
                }

                string[] lines = new string[_items.Count];
                for (int i = 0; i < _items.Count; i++)
                {
                    string t = _items[i];
                    lines[i] = t + "|" + (GeneratesConfig(t) ? "1" : "0");
                }

                System.IO.File.WriteAllLines(FilePath, lines);
            }
            catch
            {
                // 存不了不致命，本次运行内存里依然有效
            }
        }

        /// <summary>整体替换（弹窗点保存时用）</summary>
        public void ReplaceAll(IList<string> names, IDictionary<string, bool> generateFlags)
        {
            _items.Clear();
            _generate.Clear();

            if (names != null)
            {
                foreach (string raw in names)
                {
                    string t = raw == null ? "" : raw.Trim();
                    if (t.Length == 0 || _items.Contains(t)) continue;

                    _items.Add(t);

                    bool gen = true;
                    if (generateFlags != null)
                    {
                        bool v;
                        if (generateFlags.TryGetValue(t, out v)) gen = v;
                    }
                    _generate[t] = gen;
                }
            }

            Save();
        }

        /// <summary>某个类型是否在白名单内</summary>
        public bool Contains(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return false;

            string t = typeName.Trim();
            foreach (string item in _items)
            {
                if (string.Equals(item, t, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>某个类型是否要生成同名配置</summary>
        public bool GeneratesConfig(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return false;

            bool v;
            if (_generate.TryGetValue(typeName.Trim(), out v)) return v;
            return true;   // 没有记录 = 默认生成
        }

        /// <summary>设置某个类型是否生成配置</summary>
        public void SetGeneratesConfig(string typeName, bool value)
        {
            if (string.IsNullOrEmpty(typeName)) return;
            _generate[typeName.Trim()] = value;
        }

        /// <summary>新增一项（默认生成配置），已存在则返回 false</summary>
        public bool Add(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return false;

            string t = typeName.Trim();
            if (t.Length == 0 || _items.Contains(t)) return false;

            _items.Add(t);
            _generate[t] = true;
            Save();
            return true;
        }

        /// <summary>删除一项</summary>
        public void Remove(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return;

            string t = typeName.Trim();
            _items.Remove(t);
            _generate.Remove(t);
            Save();
        }
    }
}
