using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ExileKit.ViewModels
{
    /// <summary>国服价格查询弹窗的视图模型：统计三格 + 挂单列表 + 空态 / 加载态 / 错误态文案。
    /// 网络请求、凭证与联赛都由宿主负责，这里只承载呈现状态。</summary>
    public partial class PriceVm : ObservableObject
    {
        readonly Action _onClose;

        readonly Action _onRefresh;

        public PriceVm(Action onClose, Action onRefresh)
        {
            _onClose = onClose;
            _onRefresh = onRefresh;
        }

        [ObservableProperty] string subtitle = "";

        [ObservableProperty] string median = "—";

        [ObservableProperty] string average = "—";

        [ObservableProperty] string sample = "—";

        [ObservableProperty] string hint = "";

        /// <summary>空态 / 加载态 / 错误态文案；<see cref="EmptyVisible"/> 为 false 时不显示。</summary>
        [ObservableProperty] string empty = "正在查询…";

        [ObservableProperty] bool emptyVisible = true;

        [ObservableProperty] bool refreshEnabled = true;

        [ObservableProperty] IReadOnlyList<CnPriceRowVm> listings;

        /// <summary>打开 / 重新查询前复位：统计清空、列表清空、回到加载态。</summary>
        public void Begin(string subtitle)
        {
            Subtitle = subtitle;
            Median = Average = Sample = "—";
            Hint = "";
            ShowEmpty("正在查询…");
        }

        /// <summary>只显示文案（未设置凭证 / 无挂单 / 查询失败），同时清空列表。</summary>
        public void ShowEmpty(string text)
        {
            Listings = null;
            Empty = text;
            EmptyVisible = true;
        }

        /// <summary>显示查询结果。</summary>
        public void ShowResult(string median, string average, string sample,
                               IReadOnlyList<CnPriceRowVm> rows, string hint)
        {
            Median = median;
            Average = average;
            Sample = sample;
            Listings = rows;
            Hint = hint;
            EmptyVisible = false;
        }

        [RelayCommand]
        void Close() => _onClose();

        [RelayCommand]
        void Refresh() => _onRefresh();
    }
}
