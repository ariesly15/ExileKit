using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using ExileKit.Core;
using static ExileKit.Utils.TextFormat;

namespace ExileKit
{
    partial class MainWindow
    {
        /// <summary>展示目录选择；扫描在构造时已后台启动。allowCancel=false 为启动强制选择，设置页打开可取消。</summary>
        async Task ShowClientPickerAsync(bool allowCancel = false)
        {
            List<ClientPathCandidate> candidates;
            try
            {
                candidates = _clientScanTask != null
                    ? await _clientScanTask
                    : await ClientPathScanner.ScanAsync(_cfgGameDir);
            }
            catch (Exception ex)
            {
                Log.Warn("客户端路径扫描失败：" + ex.Message);
                candidates = [];
            }

            ClientPickerView.SetCandidates(candidates, _cfgGameDir);
            ClientPickerView.SetAllowCancel(allowCancel);
            ClientPickerOverlay.Visibility = Visibility.Visible;
        }

        void OnClientPathConfirmed(ClientPathCandidate candidate)
        {
            ClientPickerOverlay.Visibility = Visibility.Collapsed;
            if (candidate == null)
            {
                ClientPickerOverlay.Visibility = Visibility.Visible;
                return;
            }
            Log.Info($"选择游戏目录（{candidate.Source}）：{candidate.Path}");
            _ = ConfirmAndApplyAsync(candidate.Path, candidate.Source);
        }

        async Task ConfirmAndApplyAsync(string dir, string source)
        {
            if (!await ApplyGameDirectory(dir, source)) ShowClientPicker();
        }

        void OnClientPathManual()
        {
            ClientPickerOverlay.Visibility = Visibility.Collapsed;
            var dlg = new OpenFolderDialog { Title = "选择流放之路安装目录" };
            // 手动选择取消或目录无效都重新弹出选择层：启动必须确定目录才能继续
            if (dlg.ShowDialog(this) != true) { ShowClientPicker(); return; }
            _ = ConfirmAndApplyAsync(dlg.FolderName, "手动选择");
        }

        void ShowClientPicker() => ClientPickerOverlay.Visibility = Visibility.Visible;

        /// <summary>选择 / 扫描共用的目录落地逻辑：校验 → 优先检查本软件补丁清单 → 写配置 → 加载。</summary>
        async Task<bool> ApplyGameDirectory(string pickedDir, string source)
        {
            string gameDir = NormalizeDir(ResolveGameDir(pickedDir));
            if (string.IsNullOrEmpty(gameDir))
            {
                Log.Warn("所选目录无 Bundles2\\_.index.bin: " + pickedDir);
                MessageBox.Show(this,
                    "所选目录（含一级子目录）下没有 Bundles2\\_.index.bin。\n请选择流放之路安装目录，例如 F:\\WeGameApps\\流放之路。",
                    "未找到游戏数据", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            // 同一目录已经加载过：跳过重复加载，避免确认弹窗后又闪一次加载遮罩。
            if (_session != null &&
                string.Equals(NormalizeDir(_session.GameDir), gameDir, StringComparison.OrdinalIgnoreCase))
            {
                _cfgGameDir = gameDir;
                SaveConfig();
                Log.Info($"所选目录与当前已加载目录一致，跳过重复加载 · {gameDir}");
                return true;
            }

            // 用户确认目录后先看本软件写过的补丁清单：存在则 LoadAsync 优先走清单里的启动快照
            // （不解析索引、不扫客户端文件）；不存在才完整解析。清单过期/快照不匹配时仍回退完整加载。
            string manifestPath = StartupSnapshotStore.ManifestPath(gameDir);
            bool hasManifest = File.Exists(manifestPath);
            Log.Info(hasManifest
                ? $"所选目录存在本软件补丁清单，优先按清单恢复 · {manifestPath}"
                : $"所选目录无本软件补丁清单，将完整解析客户端 · {gameDir}");

            _cfgGameDir = gameDir;
            SaveConfig();
            return await LoadAsync(gameDir);
        }
    }
}
