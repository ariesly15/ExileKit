using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using ExileKit.Core;

namespace ExileKit
{
    public partial class MainWindow
    {
        // ============ 通知中心接入 ============
        // 底部通知条（Controls/NoticeBar）与通知抽屉（Controls/NoticeDrawer）都只认 Core.NoticeCenter；
        // 这里只做三件事：把老的 SetStatus(...) 调用点映射成通知级别、维护右侧目录 chip、打开抽屉。
        // 级别约定：info 只在状态条飘 4 秒；success / warning / error 都进抽屉留档；warning / error 额外常驻。

        string _lastGameDir;
        Button _dirChip;

        /// <summary>右侧目录 chip 是运行时造的：跨 UserControl 名字域，XAML 里起不了 x:Name。</summary>
        Button EnsureDirChip()
        {
            if (_dirChip != null) return _dirChip;
            _dirChip = new Button
            {
                Style = (Style)FindResource("NoticeChip"),
                Visibility = Visibility.Collapsed,
            };
            ToolTipService.SetInitialShowDelay(_dirChip, 200);
            _dirChip.Click += DirChip_Click;
            NoticeBar.TrailingContent = _dirChip;
            return _dirChip;
        }

        void SetStatus(string text)
        {
            if (string.IsNullOrEmpty(text)) { NoticeBar.Clear(); return; }
            NoticeCenter.Post(NoticeLevel.Info, text);
        }

        void SetStatus(NoticeLevel level, string text, string actionText = null, Action action = null)
            => NoticeCenter.Post(level, text, null, actionText, action);

        void PostNotice(NoticeLevel level, string text, string detail, string actionText = null, Action action = null)
            => NoticeCenter.Post(level, text, detail, actionText, action);

        /// <summary>底部右侧的客户端目录 chip：显示末级目录名 + 客户端版本，悬停给全路径，点击复制。</summary>
        void SetDirChip(string dir, string version = null)
        {
            _lastGameDir = dir;
            var chip = EnsureDirChip();

            if (string.IsNullOrWhiteSpace(dir))
            {
                chip.Content = null;
                chip.Visibility = Visibility.Collapsed;
                return;
            }

            string trimmed = dir.TrimEnd('\\', '/');
            string name = Path.GetFileName(trimmed);
            if (string.IsNullOrEmpty(name)) name = trimmed;

            chip.Content = string.IsNullOrEmpty(version) ? name : name + " · " + version;
            chip.ToolTip = "客户端目录：" + dir +
                           (string.IsNullOrEmpty(version) ? "" : "\n客户端版本：" + version) +
                           "\n点击复制路径";
            chip.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// 客户端变化提示。游戏更新 → 常驻警告并给出「重新检测」动作；
        /// 本工具写回 → 只记日志（正常流程，不该打扰用户）；
        /// 旧快照无法归因 → 只记日志，避免为一句猜测弹窗。
        /// </summary>
        void NotifyClientChange(ClientChange change, ClientStamp stamp)
        {
            if (change == null) return;
            switch (change.Kind)
            {
                case ClientChangeKind.GameUpdated:
                {
                    string ver = string.IsNullOrEmpty(change.NewVersion) ? "未知版本" : change.NewVersion;
                    string title = string.IsNullOrEmpty(change.OldVersion)
                        ? "检测到客户端已更新（" + ver + "）"
                        : "客户端已更新：" + change.OldVersion + " → " + ver;
                    PostNotice(NoticeLevel.Warning, title, change.Detail,
                        "重新检测", () => BtnRescan_Click(this, null));
                    Log.Warn($"客户端更新 · {change.OldVersion} → {ver} · 渠道构建={change.ChannelBuild} · " +
                             $"index={stamp?.IndexLength}/{stamp?.IndexWriteUtcTicks}");
                    break;
                }
                case ClientChangeKind.ToolWrite:
                    Log.Info("客户端索引有变化但版本未变（本工具写回/其它工具），已重新读取。" + change.Detail);
                    break;
                case ClientChangeKind.Unknown:
                    Log.Warn("客户端变化无法归因：" + change.Detail);
                    break;
            }
        }

        /// <summary>
        /// 原版备份适用性检查：只读文件元数据，零额外成本。
        /// 备份建立后游戏更新过，备份里的原版文件就是旧版客户端的，还原会把旧 index / 旧 bundle
        /// 盖到新客户端上。以前只在「还原」那一刻才可能在写回途中失败，现在启动即告知。
        /// </summary>
        void CheckBackupFreshness(ClientStamp stamp)
        {
            if (_session == null || stamp == null) return;
            try
            {
                string root = Path.Combine(_session.GameDir, "__POE_Tools_Backup");
                if (!File.Exists(Path.Combine(root, BackupManifest.FileName))) return;
                var m = BackupManifest.Load(root);
                if (m.Entries.Count == 0) return;
                if (m.MatchesClient(stamp, out string why) != false) return;

                PostNotice(NoticeLevel.Warning, "原版备份已失效",
                    why + "\n这份备份已不能用于还原；下次应用补丁时会提示你「重建备份并写回」，用当前客户端重新采集原版。");
                Log.Warn("原版备份已失效 · " + why);
            }
            catch (Exception ex) { Log.Warn("备份适用性检查失败：" + ex.Message); }
        }

        void DirChip_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_lastGameDir)) return;
            try
            {
                Clipboard.SetText(_lastGameDir);
                // 复制只是即时反馈，用 Info 飘一下即可；否则每点一次 chip 就往抽屉里塞一条留档
                SetStatus(NoticeLevel.Info, "已复制客户端目录");
            }
            catch (Exception ex)
            {
                SetStatus(NoticeLevel.Error, "复制目录失败：" + ex.Message);
            }
        }

        void NoticeBar_OpenRequested(object sender, EventArgs e) => OpenNoticeDrawer();

        /// <summary>打开通知抽屉（抽屉里没有留档时不弹，避免点出一片空白）。</summary>
        void OpenNoticeDrawer()
        {
            if (NoticeCenter.Items.Count == 0) return;
            NoticeDrawer.IsOpen = true;
        }
    }
}
