using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ExileKit.ViewModels
{
    /// <summary>写入反馈遮罩的视图模型（进度条 + 当前步骤 + 时间戳日志）。
    /// 进度回调可能来自后台线程，宿主负责切回 UI 线程后再写这里。</summary>
    public partial class WriteBusyVm : ObservableObject
    {
        [ObservableProperty] string message = "准备中…";

        [ObservableProperty] int percent;

        [ObservableProperty] string percentText = "0%";

        [ObservableProperty] string log = "";

        /// <summary>打开前复位，避免上一轮的日志残留。</summary>
        public void Reset(string msg = "准备中…")
        {
            Log = "";
            Percent = 0;
            PercentText = "0%";
            Message = msg;
        }

        /// <summary>补丁构建回调：百分比 0-100 + 当前文件说明。</summary>
        public void Report(int pct, string msg)
        {
            int v = Math.Max(0, Math.Min(100, pct));
            Percent = v;
            PercentText = v + "%";
            if (string.IsNullOrEmpty(msg)) return;
            Message = msg;
            string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg;
            Log = string.IsNullOrEmpty(Log) ? line : Log + "\n" + line;
        }
    }
}
