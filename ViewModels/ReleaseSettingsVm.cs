using System;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ExileKit.Utils;

namespace ExileKit.ViewModels
{
    /// <summary>释放设置的一次完整取值（已解析；宿主写回配置 / 驱动释放循环用）。</summary>
    public sealed class ReleaseSettingsValues
    {
        // 快捷键解析结果（mod: 1=Ctrl 2=Alt 4=Shift）+ 规范化文本
        public int StartMod, StartVk, StopMod, StopVk;
        public string StartHotkey = "", StopHotkey = "";

        public int Count, Interval;                 // 次数（0 = 不限制）/ 每轮间隔 ms
        public int HoverWait, MoveWait, DialogWait; // 三步之间的等待 ms

        public double HoverX, HoverY, RemoveX, RemoveY, OkX, OkY; // 三个标定点（客户区百分比）
    }

    /// <summary>释放设置弹窗的视图模型。
    /// 输入框一律按「文本」持有，保存时集中解析 + 校验：这样非法输入能给出与拆分前逐字一致的
    /// 中文提示，而不是绑定失败时的红框。宿主通过三个回调接管保存 / 取消 / 坐标预览
    /// （预览需要窗口级的 Win32 能力，不属于这个视图模型）。</summary>
    public partial class ReleaseSettingsVm : ObservableObject
    {
        readonly Action<ReleaseSettingsValues> _onSave;
        readonly Action _onCancel;
        readonly Action _onPreview;

        public ReleaseSettingsVm(Action<ReleaseSettingsValues> onSave, Action onCancel, Action onPreview)
        {
            _onSave = onSave;
            _onCancel = onCancel;
            _onPreview = onPreview;
        }

        // ---------- 12 个输入框（文本） ----------
        [ObservableProperty] string startHotkey = "";
        [ObservableProperty] string stopHotkey = "";
        [ObservableProperty] string countText = "";
        [ObservableProperty] string intervalText = "";
        [ObservableProperty] string hoverWaitText = "";
        [ObservableProperty] string moveWaitText = "";
        [ObservableProperty] string dialogWaitText = "";
        [ObservableProperty] string hoverXText = "";
        [ObservableProperty] string hoverYText = "";
        [ObservableProperty] string removeXText = "";
        [ObservableProperty] string removeYText = "";
        [ObservableProperty] string okXText = "";
        [ObservableProperty] string okYText = "";

        /// <summary>校验提示（空 = 隐藏）。</summary>
        [ObservableProperty] string hint = "";

        /// <summary>坐标预览是否进行中（决定按钮显示「预览」还是「确定」）。</summary>
        [ObservableProperty] bool previewing;

        /// <summary>打开弹窗时从当前配置回填。</summary>
        public void Load(ReleaseSettingsValues v)
        {
            StartHotkey = v.StartHotkey;
            StopHotkey = v.StopHotkey;
            CountText = v.Count.ToString();
            IntervalText = v.Interval.ToString();
            HoverWaitText = v.HoverWait.ToString();
            MoveWaitText = v.MoveWait.ToString();
            DialogWaitText = v.DialogWait.ToString();
            HoverXText = v.HoverX.ToString("0.#", CultureInfo.InvariantCulture);
            HoverYText = v.HoverY.ToString("0.#", CultureInfo.InvariantCulture);
            RemoveXText = v.RemoveX.ToString("0.#", CultureInfo.InvariantCulture);
            RemoveYText = v.RemoveY.ToString("0.#", CultureInfo.InvariantCulture);
            OkXText = v.OkX.ToString("0.#", CultureInfo.InvariantCulture);
            OkYText = v.OkY.ToString("0.#", CultureInfo.InvariantCulture);
            Hint = "";
        }

        /// <summary>读三个标定点（预览用）；坐标非法时写提示并返回 false。</summary>
        public bool TryReadPoints(out double[] points)
        {
            points = null;
            if (!TextFormat.TryPercent(HoverXText, out var hvx) || !TextFormat.TryPercent(HoverYText, out var hvy)
                || !TextFormat.TryPercent(RemoveXText, out var rvx) || !TextFormat.TryPercent(RemoveYText, out var rvy)
                || !TextFormat.TryPercent(OkXText, out var okx) || !TextFormat.TryPercent(OkYText, out var oky))
            {
                Hint = "点击坐标需为 0 ~ 100 的百分比";
                return false;
            }
            points = new[] { hvx, hvy, rvx, rvy, okx, oky };
            return true;
        }

        /// <summary>预览结束后把圆点位置回填到输入框。</summary>
        public void WritePoints(double[] p)
        {
            if (p == null || p.Length < 6) return;
            HoverXText = p[0].ToString("0.#", CultureInfo.InvariantCulture);
            HoverYText = p[1].ToString("0.#", CultureInfo.InvariantCulture);
            RemoveXText = p[2].ToString("0.#", CultureInfo.InvariantCulture);
            RemoveYText = p[3].ToString("0.#", CultureInfo.InvariantCulture);
            OkXText = p[4].ToString("0.#", CultureInfo.InvariantCulture);
            OkYText = p[5].ToString("0.#", CultureInfo.InvariantCulture);
            Hint = "";
        }

        /// <summary>解析并校验全部输入；失败时写提示并返回 false。</summary>
        bool TryBuild(out ReleaseSettingsValues v)
        {
            v = null;
            if (!HotkeyUtil.TryParseHotkey(StartHotkey, out var sm, out var sv))
            {
                Hint = "开启快捷键无效：请点输入框后按 Ctrl / Alt / Shift + 主键";
                return false;
            }
            if (!HotkeyUtil.TryParseHotkey(StopHotkey, out var pm, out var pv))
            {
                Hint = "停止快捷键无效：请点输入框后按 Ctrl / Alt / Shift + 主键";
                return false;
            }
            if (sm == pm && sv == pv)
            {
                Hint = "开启与停止快捷键不能相同";
                return false;
            }
            if (!int.TryParse(CountText.Trim(), out var count) || count < 0)
            {
                Hint = "执行次数需为 0 或正整数（0 = 不限制）";
                return false;
            }
            if (!int.TryParse(IntervalText.Trim(), out var interval) || interval < 0)
            {
                Hint = "间隔时间需为不小于 0 的整数（毫秒）";
                return false;
            }
            if (!int.TryParse(HoverWaitText.Trim(), out var hoverWait) || hoverWait < 0)
            {
                Hint = "步骤①悬停后等待需为不小于 0 的整数（毫秒）";
                return false;
            }
            if (!int.TryParse(MoveWaitText.Trim(), out var moveWait) || moveWait < 0)
            {
                Hint = "点击前缓冲需为不小于 0 的整数（毫秒）";
                return false;
            }
            if (!int.TryParse(DialogWaitText.Trim(), out var dialogWait) || dialogWait < 0)
            {
                Hint = "步骤②点击后等待需为不小于 0 的整数（毫秒）";
                return false;
            }
            if (!TryReadPoints(out var p))
            {
                return false; // 提示已由 TryReadPoints 写好
            }
            v = new ReleaseSettingsValues
            {
                StartMod = sm,
                StartVk = sv,
                StopMod = pm,
                StopVk = pv,
                StartHotkey = HotkeyUtil.HotkeyText(sm, sv),
                StopHotkey = HotkeyUtil.HotkeyText(pm, pv),
                Count = count,
                Interval = interval,
                HoverWait = hoverWait,
                MoveWait = moveWait,
                DialogWait = dialogWait,
                HoverX = p[0],
                HoverY = p[1],
                RemoveX = p[2],
                RemoveY = p[3],
                OkX = p[4],
                OkY = p[5],
            };
            return true;
        }

        // ---------- 命令（[RelayCommand] 生成 SaveCommand / CancelCommand / PreviewCommand） ----------
        [RelayCommand]
        void Save()
        {
            if (TryBuild(out var v)) _onSave(v);
        }

        [RelayCommand]
        void Cancel() => _onCancel();

        [RelayCommand]
        void Preview() => _onPreview();
    }
}
