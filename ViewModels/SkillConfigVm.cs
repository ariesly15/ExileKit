using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ExileKit.ViewModels
{
    /// <summary>技能 / 灵体配置弹窗的视图模型：条目清单、搜索过滤、勾选统计与 Boss 保护开关。
    /// 静态技能表的读取、路径实测核对、写回选中集合都由宿主负责。</summary>
    public partial class SkillConfigVm : ObservableObject
    {
        readonly Action<IReadOnlyList<SkillItemVm>, bool> _onOk;

        readonly Action _onCancel;

        public SkillConfigVm(Action<IReadOnlyList<SkillItemVm>, bool> onOk, Action onCancel)
        {
            _onOk = onOk;
            _onCancel = onCancel;
        }

        List<SkillItemVm> _all = [];

        /// <summary>本次打开的全量条目（确定时按它写回选中集合）。</summary>
        public IReadOnlyList<SkillItemVm> All => _all;

        [ObservableProperty] string title = "技能配置";

        [ObservableProperty] string search = "";

        [ObservableProperty] string countInfo = "已选 0 · 显示 0";

        [ObservableProperty] bool bossProtect = true;

        /// <summary>Boss 保护只对「技能屏蔽」有意义（灵体去除不涉及 Boss 抬手提示）。</summary>
        [ObservableProperty] bool bossVisible;

        /// <summary>按搜索词过滤后的条目。</summary>
        [ObservableProperty] IReadOnlyList<SkillItemVm> shown;

        /// <summary>打开弹窗：标题、条目、Boss 保护状态一次写好，搜索词清空。</summary>
        public void Load(string title, List<SkillItemVm> items, bool bossProtect, bool bossVisible)
        {
            Title = title;
            _all = items ?? [];
            BossProtect = bossProtect;
            BossVisible = bossVisible;
            Search = "";
            Refresh();
        }

        partial void OnSearchChanged(string value) => Refresh();

        /// <summary>重算过滤结果与计数（路径核对改过 ✓/? 后也走这里刷新列表）。</summary>
        public void Refresh()
        {
            string q = (Search ?? "").Trim().ToLowerInvariant();
            Shown = string.IsNullOrEmpty(q)
                ? _all
                : _all.Where(i => i.Cn.ToLowerInvariant().Contains(q) || i.En.ToLowerInvariant().Contains(q)).ToList();
            CountInfo = $"已选 {_all.Count(i => i.Checked)} · 显示 {Shown.Count}";
        }

        /// <summary>点击整行切换勾选（CheckBox 本身 IsHitTestVisible=false，避免与行点击重复触发）。</summary>
        public void Toggle(SkillItemVm item)
        {
            if (item == null) return;
            item.Checked = !item.Checked;
            CountInfo = $"已选 {_all.Count(i => i.Checked)} · 显示 {Shown?.Count ?? 0}";
        }

        [RelayCommand]
        void ClearSearch() => Search = "";

        [RelayCommand]
        void SelectAll()
        {
            foreach (var i in Shown ?? []) i.Checked = true;
            Refresh();
        }

        [RelayCommand]
        void SelectNone()
        {
            foreach (var i in Shown ?? []) i.Checked = false;
            Refresh();
        }

        [RelayCommand]
        void Cancel() => _onCancel();

        [RelayCommand]
        void Ok() => _onOk(_all, BossProtect);
    }
}
