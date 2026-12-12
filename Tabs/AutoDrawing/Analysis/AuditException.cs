using System;

namespace ConvenientToolbox.Tabs.AutoDrawing
{
    /// <summary>
    /// 只读扫描阶段的结构化异常。
    /// 页面层只显示 ChineseMessage，完整 inner exception 由 AddinLog 记录。
    /// </summary>
    public sealed class AuditException : Exception
    {
        public string Code { get; private set; }
        public string Stage { get; private set; }
        public string ChineseMessage { get; private set; }

        public AuditException(string code, string stage, string chineseMessage, Exception inner)
            : base(code + " " + stage + "：" + chineseMessage, inner)
        {
            Code = code;
            Stage = stage;
            ChineseMessage = chineseMessage;
        }
    }
}
