using System;

namespace ExileKit.ViewModels
{
    /// <summary>国服价格弹窗的单行挂单。</summary>
    public sealed class CnPriceRowVm
    {
        public string Price { get; init; } = "";
        public string ChaosText { get; init; } = "";
        public string Seller { get; init; } = "";
        public string Time { get; init; } = "";
    }
}
