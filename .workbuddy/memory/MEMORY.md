# ExileKit 项目长期记忆

## 项目
- 路径：`D:\S\PoeTools\__ExileKit`（原 `__RedBeastTool` / `RedBeastTool.Wpf`，已改名，注意旧名残留）
- WPF + .NET 8，便携 SDK 在 `.tools/dotnet`，输出 `dist\`
- 构建：双击 `build.bat`（会 taskkill 旧实例、清 obj、全量重建、恢复 config.ini、启动）
- 手写编译：`DOTNET_CLI_HOME=".tools/cli-home" ".tools/dotnet/dotnet.exe" build ExileKit.csproj -c Release --no-incremental -v:minimal`
- 规则：ASCII + CRLF，batch 文件不能有中文

## Git
- 远端：`git@github.com:ariesly15/ExileKit.git`，主分支 `main`（已跟踪 origin/main）
- **github.com:443 直连超时、系统代理返回 502**；`github.com:22` 通 → 必须用 SSH
- SSH 密钥在项目内：`.workbuddy/ssh/id_ed25519`（已 gitignore），不碰 `~/.ssh`
- 身份由 `core.sshCommand` 指定（含项目内 `known_hosts`、`StrictHostKeyChecking=accept-new`）
- 若 22 被拦，可改 `ssh.github.com:443`
- 当前仓库仅个人使用，未配置 CI

## 核心模块
- `Core/PerformancePatches.cs`：五项性能补丁（尸体/粒子/泥人/技能屏蔽/灵体去除），统一"目标态"重建模型，开关/换档/取消都从纯净内容重算
- `Core/PatchRules.cs`：小地图、视野、去雾等原有补丁
- `Core/GameSession.cs`：bundle index 读取、`WriteBack2`、`RestoreAll`、`ListBackupFiles`
- manifest：`__POE_Tools_Backup/exilekit_manifest.json`，只记本软件写回状态，启动秒读，还原时清除
- `Assets/SkillsMap.json`：技能/灵体中文名+路径映射（手工维护），`dist/user_skills.json` 可覆盖
- 技能路径在打开弹窗时用 `FindFiles` 实测，不依赖 JSON 里的 `verified` 静态值

## 易踩的坑
- **WPF 数据绑定只认属性，不认公共字段**。`SkillItemVm` 曾因字段写成 `public string Cn = ""` 导致中文名全空。
- 主界面/弹窗滚动条用 `Hidden`（保留滚轮），不要用 `Disabled`。
- 开关关闭时，勾选清单变化不应计入"待应用"（`CountPendingFiles` / `PerfPending` 已按此处理）。
- 去雾和泥人都碰 `league_affliction*.ao`，泥人侧用负向前瞻排除。
