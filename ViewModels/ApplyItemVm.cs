using System;
using System.Windows.Media;

namespace ExileKit.ViewModels
{
    /// <summary>应用预览弹窗的改动条目（只展示来源/文件/摘要，不展示具体内容差异）。</summary>
    public class ApplyItemVm
    {
        public string Tag { get; init; } = "";
        public Brush TagBrush { get; init; } = Brushes.Gray;
        public string File { get; init; } = "";
        public string Summary { get; init; } = "";
    }
}
