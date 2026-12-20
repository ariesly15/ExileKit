# ExileKit 项目长期记忆

## 项目
- 路径：`D:\S\PoeTools\__ExileKit`（原 `__RedBeastTool` / `RedBeastTool.Wpf`，已改名，注意旧名残留）
- WPF + .NET 8，便携 SDK 在 `.tools/dotnet`，输出 `dist\`
- 构建：双击 `build.bat`（会 taskkill 旧实例、清 obj、全量重建、恢复 config.ini、启动）
- 手写编译：`.tools/dotnet` 便携 SDK 已不在仓库里，改用系统 SDK `"/c/Program Files/dotnet/dotnet.exe"`；隔离构建加 `-p:OutputPath=obj/verify-xxx/` 避免 dist 被运行实例锁住。
  `DOTNET_CLI_HOME=".tools/cli-home" "/c/Program Files/dotnet/dotnet.exe" build ExileKit.csproj -c Release --no-incremental -v:minimal`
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
- 五军保护：内部配置 `LegionProtect`，**默认开启**（`_cfgLegionProtect = true`；显式 `=0`/false 才关），无 UI。军团路径 `league_legion` / `legionleague` / `legionmaraketh` 下粒子封顶「大量」、泥人封顶「低级」；manifest `features.legionprotect` 记上次写回值，切换需点「应用」。粒子/泥人都关闭时不计入待应用。
- `Core/PatchRules.cs`：小地图、视野、去雾等原有补丁
- `Core/ClientPathScanner.cs`：启动时后台只读探测客户端目录（Steam 注册表+VDF/清单、WeGame 注册表+固定根目录、卸载注册表、国际服独立默认目录、盘符一层候选），2.5s 超时；候选必须过 `Bundles2\_.index.bin` 校验。去重要在解析后的目录上做，父目录候选会解析成同一个游戏目录。风险确认后由 `ClientPickerDialog` 每次启动列出候选，选择走 `ApplyGameDirectory`。
- `Core/GameSession.cs`：bundle index 读取、`WriteBack2`、`RestoreAll`、`ListBackupFiles`；支持轻量态 `IsLight`/`FromSnapshot`/`EnsureFull`（懒加载完整索引）
- `Core/PatchStateProbe.cs`：`--detect` 无窗口状态检测子进程（1466 env / 3 aff / 三项画面增强 + index 指纹），结果写无 BOM JSON
- `Core/StartupSnapshot.cs`：`exilekit_manifest.json` 的 v2 `snapshot` 节点，存画面增强三项 + 魔物清单 482 行 + BestiaryBytes + env/aff 文件表
- manifest：`__POE_Tools_Backup/exilekit_manifest.json`。`features` 记五项性能补丁写回状态（待应用唯一基准）；`snapshot` 记启动快照。命中 snapshot 时启动不读客户端文件内容、不解析索引、不启子进程，稳态约 160MB；失效判定只读 `_.index.bin` 的 `FileInfo.Length + LastWriteTimeUtc.Ticks`。游戏更新/其它工具改过客户端需点「重新检测客户端状态」。还原时整个文件清除。
- `Core/StartupSnapshot.cs` 的 `ClientStamp` / `ClientChangeKind`：**客户端更新检测的两级指纹**。index 的 length+mtime 只答"变没变"，决定快照能否命中；exe 的 PE 版本（`FileVersionInfo`，国服 3.30.0.119）决定归因——exe 变 = 游戏更新，仅 index 变 = 本工具写回。启动时目录 chip 显示版本号，GameUpdated 发常驻 warning，ToolWrite 只记日志。`BackupManifest.ClientVersion/ExeLength/ExeWriteUtcTicks` 是**还原前的版本闸门**：补丁不改 exe，所以只有游戏更新会让备份失效；旧备份无版本字段时用 `Created` 与 exe mtime 比较兜底。
- `Assets/SkillsMap.json`：技能/灵体中文名+路径映射（手工维护），`dist/user_skills.json` 可覆盖
- 技能路径在打开弹窗时用 `FindFiles` 实测，不依赖 JSON 里的 `verified` 静态值

## 可复用基础组件（放 Controls/，直接写一行就能用）
- `Controls/Input.cs`：附加属性 `ui:Input.Placeholder`，TextBox/PasswordBox 写占位文字即可，无需包裹
- `Controls/NoticeBar`：24px 单行通知条（色点/文案/动作链接/未读徽标/`TrailingContent` 插槽/×），事件 `OpenRequested`
- `Controls/NoticeDrawer`：底部通知抽屉，`IsOpen` / `OpenRatio`(默认 0.75) / `PanelHeight`，Esc 与点遮罩关闭
- `Core/NoticeCenter`：通知投递与留档（success/warning/error 进抽屉，info 只飘过；warning/error 额外在通知条常驻）。宿主用 `NoticeCenter.Post(level, text, detail, actionText, action)`，老的 `SetStatus(string)` 等价 Info
- 弹窗：宿主 `ShowResult(ok,msg)` / `ShowConfirm(msg, onConfirm)` / `ShowChoice(title,msg, 主文案,onPrimary, 次文案,onSecondary)`，对应 `Views/ResultDialog` + `ViewModels/ResultVm`。三种形态都用同一张卡片，Esc/取消只关闭不执行。
- `Views/CoordinateDebugger/CoordinateDebugWindow`：从 `__ThreadTool/CoordinateDebugger` 移植的**自包含坐标调试工具窗**（Win32/1080 换算/INI 全内联，配色独立于主题）。入口在设置页最后一张「坐标调试」卡片 → `MainWindow.Settings.cs/BtnCoordDebug_Click`，重复点击只置前。取点按 Ctrl+Insert、Esc 取消。**坐标基准唯一来源 = `Assets/coordinate_debug_builtin.ini`（随程序发布、只读）；代码里不再内嵌任何坐标**（`Add` 只建行结构，坐标由 `LoadBuiltin()` 填）。用户改动写 exe 同目录 `coordinate_debug.ini` 覆盖基准；「还原默认」从内置恢复（用户存过 `coordinate_debug_default.ini` 则优先用户的），内置缺失时提示且不改动。静态回调 `GetActiveBoxes`/`GetZones`/`DebugStateChanged`/`DrawToggleChanged`/`IsPicking` 已接宿主 `MainWindow.CoordinateOverlay.cs`（黄框 + 三组网格覆盖层）；取点时 `PollHotkeys` 暂停释放魔物热键。
- `Controls/BeamBorder`：Border 子类，`BeamActive` 驱动边框流光（自绘，别设 IsHitTestVisible=false，会把整卡点死）
- `Styles/UiKit.xaml` 里的 `TextButton`（文字按钮/链接）、`IconButton`（24x24 图标按钮、内容居中）、`NoticeChip`（胶囊 chip）可直接引用；该文件同时把系统焦点虚线框覆盖成了空模板（全局去点线框）
- 主题系统：`Utils/ThemePalette.cs` 管五套配色（靛蓝/青碧/紫罗兰/石墨/**流放余烬**），`ThemeId.Exile=4` 配置键 `exile`，深色判定 `IsDark` 含石墨+流放；新增主题语义色必须同步 UiKit 默认画刷、Palette、`Apply()`，并在设置页 `ThemeOptions` 加下拉项。流放主题煤黑 `#17130F` + 氧化铜 `#A9541C` + 羊皮纸 `#E8DDC7`；`IsExile` 分支让魔物染色/结果弹窗中性色/通知信息色走暖调，避免沿用石墨的冷蓝灰。
- 主页底部「更多」：`MainWindow/MainWindow.Overflow.cs` 的 `OverflowCards` 数组是代码级收纳配置（当前：泥人 / 技能屏蔽 / 灵体去除）。改这里即可调整收进「更多」的卡片；`InitializeOverflow()` 在构造时移卡，`UpdateMoreLabel()` 让链接显示隐藏卡片的待应用数。展开区是**内联平铺**（不用 Popup），`BtnMore_Click` 展开/收起前后保存并恢复 `GraphicsPage.VerticalOffset` 来防跳动，ticket 防连点竞态。折叠箭头必须换 `Path.Data`，不要用 `RotateTransform`。

## 易踩的坑
- **1px 描边在 125% 缩放下「看着被截断」= 元素落在小数设备坐标**，描边被劈成两列各半浓度。`UseLayoutRounding` 管不住；要在**布局盒所在的元素**上开 `SnapsToDevicePixels`（开在模板内部 Border 上无效）。ComboBox 样式已统一打开。验证工具：`.workbuddy/probe-snap/`（120 DPI 离屏渲染 + 逐列亮度扫描）。注意 `VisualBrush(window)` 渲染含窗口边框（偏移约 4px），要改成渲染 `win.Content`；透明 Canvas 会被算成黑。
- **WPF 数据绑定只认属性，不认公共字段**。`SkillItemVm` 曾因字段写成 `public string Cn = ""` 导致中文名全空。
- 主界面/弹窗滚动条用 `Hidden`（保留滚轮），不要用 `Disabled`。
- 开关关闭时，勾选清单变化不应计入"待应用"（`CountPendingFiles` / `PerfPending` 已按此处理）。
- 去雾和泥人都碰 `league_affliction*.ao`，泥人侧用负向前瞻排除。
- **轻量态下任何 `_session.FindFiles/ExtractFile/WriteBack2` 都会 `EnsureFull()` 触发完整索引加载**；启动路径里 `LoadManifest()` 已在 `IsLight` 时跳过 `IndexFingerprint()`（否则会读 78MB 客户端文件），`VerifySkillPathsAsync` 也跳过实测。
- `SaveManifest()` 必须**合并写入**（读回 JsonObject 再改），整体重写会抹掉 `snapshot` 节点。
- 快照 Rows 保存的是 `BeastsCatalog.Attach` **之后**的值；`Attach` 会给 `MonsterId` 为空的行补 `pid0`，所以「未 Attach 的完整会话」与快照 Rows 会有 2 行差异，属预期，不是 bug。
- **快照 Rows 的 `shown` 是「上次检测时客户端的隐藏态」，游戏更新后即过期**，而快照的 index 戳会被重写、从此不再失配。所以 `_diskShown`（客户端实际隐藏态）在快照路径下**不能照抄 `snap.Rows`**，要以清单 `features.beastshow` 为准：false = 客户端全显示。否则每次启动都会凭空多一项「魔物还原」待应用。
- XAML `Border` 只能有一个子级：插入卡片时残留重复 `<Border>` 开标签会报 MC3089。
- **跨 UserControl 名字域不能在 XAML 给内容起 `x:Name`**（如塞进 `NoticeBar.TrailingContent` 的 Button）→ 直接 MC3093；改为宿主代码里创建后赋给属性。
- **TextBox/PasswordBox 模板里的 `PART_ContentHost` 不要加 `Margin="{TemplateBinding Padding}"`**。WPF 的 TextBoxView/PasswordBoxView 内部已按 `Padding` 排版正文（且额外恒定 +2px），模板再套一层 Margin 等于把内边距算两遍，表现为「占位文字与光标/输入文字错开一倍 Padding」。用附加属性 `ui:Input.Placeholder` 画占位层时，占位层 Margin 取 `Padding` 再补 `Padding="2,0,0,0"` 才与光标重合（实测差 0.25px）。
- 判断"错位/发糊"这类问题不要靠肉眼：`.workbuddy/probe-input/`（元素级离屏渲染 + 逐列墨迹扫描）、`.workbuddy/probe-beam/`（流光 3 倍放大 + 像素剖面）、`.workbuddy/probe-drop/`（PNG 逐列最暗值/逐行剖面/放大）、`.workbuddy/probe-snap/`（125% 下 ComboBox 多组合对照）是现成的量化手段。**探针渲染必须按用户实际缩放（120 DPI）**：2 倍整数缩放（192 DPI）会把 1px 边框的缺陷掩盖掉；且要渲染 `win.Content`，渲染整个 `window` 会带约 4px 窗口边框偏移。
- **1px 描边在 125% 缩放下「右边被截断」有两种完全不同的病**：① 元素落在小数设备坐标 → 描边被劈成两列（232/242 各半浓度），加 `SnapsToDevicePixels` 解决；② 竖线整条不存在、只有圆角留半截（min=255）→ **`UseLayoutRounding` 与 `SnapsToDevicePixels` 打架**：布局取整把边界舍到整 DIP（125% 下是 1.25 设备像素的非整点），吸附再把 1.25 设备像素的描边压成 0 宽。修法是两者只留一个：ComboBox 样式里 `SnapsToDevicePixels=True` + `UseLayoutRounding=False`。
- **界面冒出 1px 黑点线方框 = WPF 系统焦点框**，不是自己写的 Border。`FocusVisualStyle` 是 `FrameworkElement` 的继承属性（Border / Grid / ScrollViewer 全有），只要系统进入过"键盘提示"状态（按过 Alt / Tab / Esc 一次即可）就会画，鼠标点击后也不消失。已在 `Styles/UiKit.xaml` 用 `{x:Static SystemParameters.FocusVisualStyleKey}` 同名 key 覆盖成空模板，全局生效；排查手法见 `.workbuddy/probe-main/`（遍历可视树打印 `FocusVisualStyle`）。
- `FileInfo.LastWriteTimeUtc.Ticks` 是 **DateTime 刻度（公元 1 年起）不是 FILETIME**（1601 年起）。用 `DateTime.FromFileTimeUtc` 转会把 2026 显示成 3626，要用 `new DateTime(ticks, DateTimeKind.Utc)`。
- `dist\ExileKit.exe` 带 requireAdministrator 清单，**bash 里直接运行报 Permission denied**；非提权验证用 `dotnet dist\ExileKit.dll`（工作目录必须是 dist，`AppDomain.BaseDirectory` 才落在 dist）。
- `TextButton` 的模板把 `ContentPresenter` 定在 `Right`（筛选栏文字按钮用），**固定宽度的图标按钮不能用它**，否则图标被推到右边、悬停底色看着左偏；图标按钮用 `IconButton`（内容居中 + 圆角 6）。`TextButton` 的图标改不透明度/颜色要绑 `{Binding Foreground, RelativeSource={RelativeSource AncestorType=Button}}` 才会跟悬停变色。
- 折叠箭头（▸ / ▾）**不要用 `RotateTransform` 改 Angle**：属性读得到新值，画面不重绘；直接换 `Path.Data` 两种写法最稳。
- 卡片内层内容（标题文字 / 输入行 / 说明文字 / 折叠开关）统一左缩进 **36**；`TextButton` 的 `Padding` 必须**左右对称**（`0,0,6,0` 这种会让悬停底色左侧贴死箭头，视觉上像被截掉一块）。
- **五项性能补丁的界面状态来自 `config.ini`（用户想要的状态），不是客户端实际状态**；`_man*`（清单 `features`）才是「上次写回」基准。客户端被游戏更新覆盖后，靠 `ManifestHashStale()`（清单 `indexHash` ≠ 当前指纹）判定并调用 `ResetPerfToVanilla()` 把两边一起归零——`SaveManifest` 记的是写回后的指纹，所以「不符」只会由外部改动造成，不会误判成自己写回。小地图/去雾/视距三项本来就是回显客户端实际状态，两套模型不要混用。
- **三道写回/还原闸门（缺一不可）**：① `GameSession.IndexStampMatches()`——`_idxLen/_idxTicks` 在 `LoadOodleAndIndex` 里**先记戳再读内容**，`WriteBack2` 入口比对，防「工具开着时游戏更新 → 旧索引覆盖新索引」；**提交后必须重读刷新戳**，否则同会话第二次应用会被自己拒掉。② `ExtractPristine` 的 `_pristineStale`——过期备份里的「原版」是上一版内容，返回 null 让 `PlanRestore` 退化为「缺少纯净存档」。③ `BackupManifest.MatchesClient`：exe 早于 `Created` 判 **true**（旧备份靠时间推断仍可用），`RestoreAll`/`BtnRestore_Click` 对 `null` 一律拒绝；`WriteBack2` 补记版本基线必须同时满足 `IndexHash` 为空**且** `Entries.Count == 0`。
- 当前会话的 PowerShell 禁用了 `Add-Type` 与 `Reflection.Assembly::Load`（UIA、反射探针全部不可用）；需要跑真实代码验证时，用 `obj/verify-harness/` 那种独立 console 工程 `<Reference>` 引用 `obj/verify-*/ExileKit.dll`，并把 `oo2core.dll` 与 `Assets/schema.json` 复制进输出目录。
