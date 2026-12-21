# ExileKit 代码质量审计交接单

> 给接手 agent：这份文档自包含，先读第 0–6 节再动手。第 7 节起是待修清单。
> 审计基线：分支 `main` @ `0d281bb`（2026-12-20），工作树干净。
> 注意：`dev/0.0.1` 指向 2026-12-06 的旧提交 `c522c46`，不要在那个分支上改。

## 0. 项目是什么

ExileKit 是一个 C#/WPF 桌面工具（`net8.0-windows`，`Nullable` 工程级 disable），给《流放之路》国服客户端打**同尺寸原地补丁**：改写客户端 `Bundles2/` 里的 bundle 与 `_.index.bin`，实现小地图全开、视距、去雾、尸体/粒子/泥人/技能屏蔽/灵体等性能补丁，以及按清单隐藏魔物。仓库是个人项目，非团队协作。

目录结构：

- `Core/` —— 纯 C# 解析与写回核心（bundle/索引/DatTable/写回事务/网络请求/配置）。约定不依赖 UI，但有两处例外（见 P3）。
- `MainWindow/` —— 主窗口的 15 个 partial 分部类（共约 5067 行）+ `MainWindow.xaml` / `MainWindow.xaml.cs`。
- `Views/`、`Controls/`、`Styles/UiKit.xaml` —— 视图、控件与主题资源。
- `ViewModels/`、`Utils/` —— VM 与工具类。
- `tests/ExileKit.Tests/` —— xUnit 测试（6 个文件），**当前从未被编译过**（见 D3）。

## 1. 改动前必须理解的不变量（破坏其中任何一条都会写坏客户端）

1. **同尺寸原地补丁**：替换后的文件字节数必须与原文件完全相同。bundle 头、索引 file entry、DatTable 行都只能等长覆盖。
2. **写回三阶段**（`Core/GameSession.cs` `WriteBack2`）：① 备份原版 → ② 并行重压缩，产物落地为 `.tmp_patch` → ③ 提交：bundle 在前、**`Bundles2/_.index.bin` 最后原子替换**。失败时回滚内存索引。注释里明确写了「索引放最后则失败时索引仍是原版」。
3. **备份只存原版、只存一份**；备份清单 `BackupManifest` 记录长度与客户端版本戳（用 exe 戳而非 index 作版本基线）。
4. **纯净存档**（`Core/PatchStore.cs` + `__POE_Tools_Backup`）：首次打补丁时记下原始内容，用于「单独关掉某一项」而不必整包还原。
5. **魔物表写回口径**（`Core/GameSession.cs` `ApplyBeastToggles`）：只改「原本就是红兽」的行（`OriginalRedRows()`）；逻辑值没变就**不碰该字节**（保留原版 `0xFE` 之类非 0/1 值）；`dryRun` 不分配。
6. **路径预筛只会多滤掉不可能命中的记录，绝不能漏命中**（`Core/Bundle.cs` `PathQuery`）。漏命中在技能屏蔽里表现为「勾了却没屏蔽」，用户很难归因。
7. **索引解析的路径校验**：解析出的路径必须落在游戏目录内；`Bundle.cs` 里 `Array.IndexOf` 的搜索范围严格限定在 `[ptr, end)`。
8. **凭证**：POESESSID 只以 DPAPI（CurrentUser）密文落盘，日志只记长度。`dist/` 已在 `.gitignore`，运行时 config.ini 不会入库。

## 2. 主窗口的状态模型（最容易踩坑的地方）

一个「客户端事实」同时存在于五处，裁决规则只以注释形式散落在 `MainWindow.Catalog.cs` / `MainWindow.Graphics.cs` / `MainWindow.Apply.cs` / `MainWindow.Config.cs`：

- `_ui*` = 用户目标态（界面开关/芯片/勾选清单）
- `_disk*` = 客户端实测态（探测/写回后同步）
- `_man*` = 上次写回清单态（`manifest.json`）
- `session.Rows[*].Shown` / `session.BestiaryBytes` = 内存目标态 / 客户端字节
- `StartupSnapshot` = 跨启动缓存

典型判定入口：`ComputeCardPending`（`MainWindow.Graphics.cs`）、`PerfPending()`（同文件）、`BuildApplyPlanCore`（`MainWindow.Apply.cs`）、`BeastToggleMap()`（Apply.cs，被 Apply 与 Graphics 共用，是唯一做对了的复用范例）。

## 3. 环境与验证约束

- **本机（macOS）没有 .NET SDK，不能编译、不能运行 WPF。** 只能静态校验：
  - `xmllint --noout` 跑全部 XAML 确认良构；
  - grep 检查字号档位、硬编码颜色、已删除样式键是否仍被引用。
- **编译与界面验证在另一台 Windows 机器上**（便携 dotnet + `build.bat`）。改动涉及图标造型、动画、滚动条时必须实机看一眼才算完成。
- 任何改动都要在汇报里明确区分「已静态核验」与「需 Windows 编译/实机验证」。

## 4. 项目规范（动手前先读仓库根 `AGENTS.md`）

要点（完整版见文件）：

- 业务 XAML 只用 `{DynamicResource XxxBrush}`，**禁止 `#RRGGBB` 字面量**；例外只有 UiKit 画刷定义本身、游戏语义色、`Views/RiskConfirmDialog.xaml` 深色卡、主按钮上的 `White`。新增语义色必须三处同步（`Styles/UiKit.xaml` + `Utils/ThemePalette.cs` 的 `K…` 常量与 `Palette` 字段 + 五套主题各取值并在 `Apply()` 里 `Set`）。
- 字号只有 11 / 12 / 13 / 16 四档（唯一例外：风险确认弹窗标题 18）。
- 按钮只用 `AppPrimaryButton` / `AppWhiteButton` / `TextButton` / `IconButton`，高度三档 28 / 30 / 32，带底色的必须显式写 `Height`；不要新造按钮样式。
- 弹窗内边距只有 `20,16`（大数据量）与 `24,20`（小弹窗）两种；遮罩挂根 `Grid` 的 `Background`，用 `ScrimBrush` / `ScrimStrongBrush`。
- 图标统一 `<Path>` + `Stroke`（线宽 1.4、圆头圆角），卡片图标走 `CardIcon` + `CardIconPath`；**Path 没有 `Foreground`**，触发器要设 `Stroke`。
- 会显隐的元素一律 overlay，不占布局槽位；滚动区统一 `Template="{StaticResource OverlayScrollViewerTemplate}"`。
- UiKit 资源按 `StaticResource` 顺序解析：被引用的资源必须声明在引用之前。
- 事件处理器必须写在**该 XAML 的同类分部类**里；UserControl 拆分后跨文件 `ElementName` 绑定会失效，`RelativeSource AncestorType=Window` 仍可用。

## 5. 这份清单怎么用

- 编号：`A*` = P0（会损坏客户端或不可逆丢数据），`B*` = P1（错误行为/状态漂移），`C*` = P2（违反规范/重复逻辑），`D*` = P4（工程配置与文档），P3 是清理项。
- **状态含义**：
  - `✅` = 审计者已逐行核过源码，结论可信；
  - `⚠️` = 子代理报告，**未独立复核，动手前先自己读一遍源码确认**；
  - `❌` = 已排除的误报（见第 13 节），不要重复调查。
- **行号只是线索**：改过几处后行号就会漂移，定位请用符号名（方法名/字段名）而不是行号。
- 每条都给了「修法」和（对 P0/P1）「触发场景 / 验收」。验收标准是判断「修好了」的依据，别只看代码改没改。

## 6. 修的时候不要做的事

- 不要顺手重构、扩大范围或引入抽象；一处 bug 修一处。
- 不要引入新的运行时或依赖（不要为测试加新框架/新 SDK）。
- 不要启用工程级 `<Nullable>enable</Nullable>`（`Core/` 里 Bundle.cs、CnTrade.cs 等已单独 `#nullable enable`；GameSession.cs、StartupSnapshot.cs、BackupManifest.cs、PatchStore.cs、NoticeCenter.cs 五个文件**尚未**启用，体量大、警告数不可预知，要单独一批做）。
- 不要动 `dist/`、不要覆盖用户运行时 `config.ini`；不要把凭证写进日志/异常消息/临时文件。
- 不确定的取舍（尤其是会改变观感或交互结构的）提出来交给用户决策，不要自行推进；大面积改动拆成后续独立步骤。

---

## 7. P0 · 会损坏客户端或不可逆丢用户数据（7 条）

### A1 · `RestoreAll` 还原顺序与写回相反：索引最先被覆盖
- 位置：`Core/GameSession.cs:1186-1202`（按 `manifest.Entries` 插入顺序生成 plan）、`:720`（写回时索引放 `targets` 第 0 位）、`:917-930`（写回时索引最后替换）、`:1204-1216`（目录枚举兜底分支按 Ordinal 排序，同样不保证索引在最后）
- 机制：写回严格「索引最后替换」，还原却是「索引最先覆盖」，两条路径的顺序原则不一致。
- 触发场景：还原 2.6 万个 bundle 中途失败（磁盘满 / 杀软占用 / 进程被杀）→ 索引已是原版、部分 bundle 还是补丁版，索引里登记的 uncompressed size 与 bundle 实际内容对不上，客户端进不去，只能靠游戏「修复文件」。
- 修法：生成 plan 后把索引那一条挪到末尾；或改成两阶段——先全部复制到 `dest + ".tmp_restore"` 并校验通过，再按「bundle 在前、索引在最后」`File.Move`。
- 验收：还原失败时索引要么仍是补丁版、要么全部文件都是原版，不存在「索引原版 + 部分 bundle 补丁版」的中间态。
- 状态：✅

### A2 · 提交阶段回滚失败只记日志，随后仍删掉本次备份
- 位置：`Core/GameSession.cs:966-978`（回滚循环 `catch` 只 `Log.Warn`）、`:987-999`（随后 `Directory.Delete(bdir, true)`）
- 机制：回滚失败被当成「可继续」处理，紧接着把本次新建的备份整目录删掉。
- 触发场景：`forceBackup=true`，提交阶段某个 `File.Move` 失败 → 回滚时某个 bundle 的 `File.Copy` 又失败（同一磁盘/占用原因，概率不低）→ 该文件停留在补丁版，而最精确的那份快照被删掉；用户只看到「写回失败」，不知道客户端可能处于半写回态。
- 修法：回滚失败必须升级为致命错误并中止后续清理——收集失败项，只要有一条失败就跳过 `Directory.Delete(bdir)`（保留 `bdir` 作为还原点），并抛独立异常类型提示「客户端处于半写回状态，请用 `__POE_Tools_Backup` 手动还原」。
- 验收：注入一次「提交失败 + 回滚失败」，`bdir` 仍然存在，异常消息明确指向手动还原。
- 状态：✅（原报告说「原版彻底丢失，连 RestoreAll 都救不回来」过重：`oldBackup` 会复位回 `__POE_Tools_Backup`）

### A3 · 备份目录有文件但清单缺失时，给来历不明的旧备份盖上当前版本戳
- 位置：`Core/GameSession.cs:713-719`（打版本戳的门槛是 `manifest.IndexHash` 为空 **且** `Entries.Count == 0`）、`:735-748`（`known == null` 且 `File.Exists(dest)` 时直接 `continue`，跳过长度校验也不 `manifest.Add`）、`Core/BackupManifest.cs:49`（清单文件不存在时返回空实例）
- 机制：门槛只看清单是否为空，看不到「目录里已经有文件」。
- 触发场景：(a) 用户手工删了 `_backup_manifest.json`；(b) 上一次 `WriteBack2` 在备份复制循环（`:727-763`）中途被强杀，`manifest.Save`（`:764`）没执行。→ `StampClient` 记下当前 exe 戳 → `MatchesClient` 判定「适用」→ `RestoreAll` 走 `Entries.Count == 0` 的目录枚举分支，把**旧版原版覆盖回新版客户端**；`ExtractPristine`（`:548-583`）同样会拿旧版内容当纯净内容写回。
- 修法：打版本戳前先判备份目录是否真的为空（排除两个 manifest 文件），非空就抛「备份目录里有未登记的文件，请重建还原点」；或在 `known == null && File.Exists(dest)` 时直接抛异常中止。
- 验收：构造「目录有文件 + 清单缺失」，写回必须中止而不是给旧备份盖当前戳。
- 状态：✅

### A4 · 写回期间关窗即进程退出，无 `Closing` 拦截、无提交日志
- 位置：`Core/GameSession.cs:648`（`WriteBack2` 签名无 `CancellationToken`）、`:921-931`（提交阶段）；`MainWindow/MainWindow.Dialogs.cs:70-82`（`SetBusy` 只禁用按钮）；`MainWindow/MainWindow.Apply.cs:536`（`Task.Run` 里跑写回）
- 机制：全仓没有 MainWindow 的 `Closing` 处理器（只有 `Views/CoordinateDebugger/CoordinateDebugWindow.xaml.cs:371` 和 `App.xaml.cs:19`），WPF 关窗即进程退出，后台线程被直接终止，`catch` 回滚路径根本不会执行。
- 触发场景：2.6 万个 bundle 重压缩耗时数分钟到数十分钟，用户在提交阶段关窗 / 被系统杀进程 → 部分 bundle 已 `File.Move`、索引还是原版 → 客户端损坏且没有还原点。
- 修法：加 `MainWindow.Closing` 拦截（写回期间 `e.Cancel = true` 并提示）；更稳的做法是写 `__POE_Tools_Backup/.commit_journal`，启动时检测未完成的提交并自动回滚。
- 验收：写回进行中关窗被拦下并提示；或强杀进程后重启能检测到未完成提交。
- 状态：✅

### A5 · config.ini 读失败后构造函数无条件 `SaveConfig()`，抹掉 POESESSID 密文与全部设置
- 位置：`MainWindow.xaml.cs:275-277`（`LoadConfig(); InitThemeCombo(); SaveConfig();`）、`MainWindow/MainWindow.Config.cs:114`（`File.ReadAllText(ConfigPath)`）、`:122-125`（`catch` 只 `Log.Warn`，不设任何标志）、`:412-429`（`WriteConfig` 把内存字段全量写回）
- 机制：字段表是惰性构建的（`Config.cs:45`），读失败时 `ConfigStore.Apply` 从未执行，`_cfgSessEnc` 仍是空串，随后被全量写回。
- 触发场景：config.ini 被杀毒软件或另一个 ExileKit 实例占用、瞬时 IO 错误、exe 目录权限变化。概率低但后果不可逆：写出 `Poesessid=`，DPAPI 密文永久丢失；GameDir / 坐标 / 热键 / 技能勾选清单一起回落默认值，且无备份。
- 修法：`LoadConfig` 失败时置 `_cfgLoadFailed = true`，构造里的 `SaveConfig()` 在该标志为真时跳过（只保留「文件不存在 → 生成默认配置」这一条语义）；或 `WriteConfig` 覆盖前先滚动一份 `config.ini.bak`。
- 验收：让 config.ini 读失败一次（例如临时占用），重启后原有配置与密文都还在。
- 状态：✅

### A6 · `PatchStore` 用公共字段，`System.Text.Json` 默认不序列化字段 → `patchstore.json` 恒为 `{}`
- 位置：`Core/PatchStore.cs:12-17`（四个成员全是**公共字段**，没有一个属性）、`:22-45`（`Load` / `Save`，`Save` 把异常全吞）；全仓 `IncludeFields` 零命中；对照 `Core/BackupManifest.cs:17-38` 与 `Core/StartupSnapshot.cs:29-76` 用的都是属性
- 机制：默认序列化只处理属性，字段被整体丢弃，`Save()` 又吞异常，所以一直没报错。
- 影响链：① 每次启动存档都是空的 → `Base()`（`Core/PerformancePatches.cs:241-248`）回退到 `session.ExtractFile(path)`，把当前（可能已打过补丁的）内容当纯净基准（各条编辑有 `unless:` / `onlyIf:` 幂等保护，不会累乘）；② `BuildPlan` 的还原扫描 `foreach (var path in store.Files.Keys)`（`Core/PerformancePatches.cs:405-423`）永远为空 → **重启后关掉粒子/尸体/技能/灵体任一项再应用，客户端里的补丁不会被还原**，只能靠顶部「还原」走整包备份；③ `PlanRestore`（`MainWindow/MainWindow.Apply.cs:347-348`）回退到 `ExtractPristine`，所以小地图/去雾/视距的单独关闭还能工作——这也是这个 bug 一直没被发现的原因。
- 修法：四个字段改成属性，或 `Save`/`Load` 传 `new JsonSerializerOptions { IncludeFields = true }`；补一条往返序列化单测（现有 `tests/ExileKit.Tests/PatchStoreTests.cs` 只测 `IsForGame` 与默认值，测不出来）。
- 验收：往返单测通过；重启后关掉某项性能补丁再应用，客户端里的补丁确实被还原。
- 状态：✅

### A7 · 市集 URL 模板来自 config.ini，scheme 零校验就交给 ShellExecute
- 位置：`MainWindow/MainWindow.Prices.cs:126-143`，关键在 `:139-140`：`Uri.IsWellFormedUriString(url, UriKind.Absolute) ? new Uri(url).AbsoluteUri : url`——**两个分支最终都把字符串交给 `Process.Start(new ProcessStartInfo(finalUrl) { UseShellExecute = true })`**；模板来源 `MainWindow/MainWindow.Config.cs:56-57`，默认值 `MainWindow.xaml.cs:88,91`
- 机制：`IsWellFormedUriString` 只做归一化、不做拒绝，也不判 scheme；`UseShellExecute=true` 会按系统关联直接执行。
- 触发场景：裸路径 `C:\Windows\System32\calc.exe` 连 `file://` 都不用写就能执行。任何能写 exe 目录的东西（改 config.ini 换赛季名的教程、共享盘、其它程序）把 `MarketUrl` 改成非 http(s) 值，用户下次点「市集」即触发。
- 说明：`CnTrade` / `CnPrices` / `NinjaPrices` 三处的 Host/Base 都是常量，联赛名走 `Uri.EscapeDataString`，**没有**配置注入面——问题只在这一个入口。
- 修法：`Uri.TryCreate` + scheme 白名单（只允许 http/https），否则拒绝并提示。
- 验收：把 `MarketUrl` 改成 `file:///C:/Windows/System32/calc.exe` 或裸路径，点「市集」被拒绝并提示，不再启动进程。
- 状态：✅（比原报告更严重：等于完全没有校验）

## 8. P1 · 会导致错误行为或状态漂移（20 条）

### B1 · 写回计划在后台线程读 UI 字段，且非性能补丁路径没有输入遮罩
- 位置：`MainWindow/MainWindow.Apply.cs:395`（`await Task.Run(() => BuildApplyPlan(progress))`）、`:68-184`（`BuildApplyPlanCore` 在后台读 `_uiBeastShow` / `_uiMinimap` / `_disk*` / `_man*` / `_cfg*` / `_selected*` / `_session.Rows`，并调用 `FilteredVm()`）、`:424-425`（`bool perf = PerfPending(); if (perf) ShowWriteBusy(...)`）、`:398`（`finally` 里 `_session?.ClearExtractCache()`）；`MainWindow/MainWindow.Dialogs.cs:78`（`ToolbarEnabled = !busy && _session != null`，**不含** `_planBusy`）；`MainWindow/MainWindow.Graphics.cs:719`（只有 `BtnApplyTop.IsEnabled` 带了 `!_planBusy`）
- 机制：只有性能补丁路径会弹全窗遮罩（`Views/WriteBusyView.xaml` 会拦输入），小地图/去雾/视距/魔物改动时没有任何遮罩；卡片开关、颜色芯片、魔物表格、「重新检测」「重选目录」全部仍可点。
- 触发场景：完整态会话下只改了魔物清单就点「应用」→ 后台开始扫描索引（数秒）→ 用户在弹窗里继续勾选 → `BeastToggleMap`（`Apply.cs:53-54`）拿到「前半旧值 + 后半新值」的撕裂快照，预览的「N 行变更」与真正写出的字节对不上；同窗口点「重新检测」或「重选目录」会换掉 `_session`，而 `finally` 的 `ClearExtractCache` 作用在**新**会话上，预览展示的是旧会话的计划。不损坏客户端，但用户得再点一次应用。
- 修法：`BuildApplyPlanSafeAsync` 无条件加一层输入遮罩（或至少 `SetBusy(true)`），期间禁用 `BtnRescan` / `BtnChooseDir`；或按 `DetectPatchStatesAsync`（`Graphics.cs:451-453` 注释明确要求「后台只碰本地副本…全部经返回值带回 UI 线程」）的做法，进入 `Task.Run` 前把 `_ui*`/`_man*`/`_cfg*`/`_selected*` 快照成不可变 record，`BeastToggleMap` 也在 UI 线程物化后传进去。
- 验收：规划期间点勾选/换目录不会影响本次预览与写回的一致性。
- 状态：✅

### B2 · 「恢复显示」写回后卡片副标题与表头三态不刷新
- 位置：`MainWindow/MainWindow.Apply.cs:563-569`（`r.Shown = true` + `foreach (var vm in _all) vm.Refresh();`）、`ViewModels/BeastVm.cs:122-128`（`Refresh()` 只发 `PropertyChanged`，**不触发**静态事件 `ShownChanged`）、`MainWindow/MainWindow.Graphics.cs:109`/`:134`/`:705`（`UpdateBeastCountText` 仅有的三个调用点）、`:697-707`（`QueueShownDerivedRefresh` 才会同时刷 `UpdateShowHeader` + `UpdateBeastCountText`）
- 机制：写回成功后走 `SetBusy(false)` → `Dialogs.cs:79` `RefreshPendingUi()`，而 `RefreshPendingUi`（`Graphics.cs:709-732`）只更新顶部计数、`MarkCard`×9 与 `UpdateMoreLabel`，不碰副标题与表头三态。
- 触发场景：关掉「魔物显示控制」→ 点「应用」→ 写回成功。卡片副标题仍显示「清单已选 N 个魔物待隐藏 · 开关未开启，尚未写入客户端」（应为「按清单隐藏指定魔物，保留要抓的」），魔物弹窗表头三态仍显示「部分选中」，一直错到用户下次拨开关或重开弹窗。
- 修法：`Apply.cs:568` 之后补 `UpdateBeastCountText(); UpdateShowHeader();`（或统一改走 `BeastVm.Shown` setter 以复用 `ShownChanged` 通道）。
- 验收：关开关并写回后，副标题与表头三态立即正确。
- 状态：✅

### B3 · `_perfReset` 一旦置真永不复位
- 位置：`MainWindow/MainWindow.Config.cs:256`（声明）、`:273`（唯一置真点，在 `ResetPerfToVanilla` 里）、`MainWindow/MainWindow.Catalog.cs:145`（`bool beastVanillaInClient = _perfReset || (snap != null && !_manBeastShow);`）；全仓无 `= false`
- 机制：`ResetPerfToVanilla` 只在 `LoadManifest`（`Config.cs:243`）里被调，而 `LoadManifest` 每次 `LoadAsync` 都调（`Catalog.cs:116`）。
- 触发场景：加载目录 A（清单指纹过期 → 重置）→ 应用补丁（`SaveManifest` 更新 `_manIndexHash`）→ 点「重新检测」→ `_perfReset` 仍是上一轮的 `true`，`Catalog.cs:148` 把 `_diskShown` 强行全置 `true`，进而让 `Catalog.cs:154-160` 的「无清单时按客户端推断魔物开关」被跳过。
- 修法：在 `LoadManifest` 开头（`Config.cs:195` 那组归零旁边）加 `_perfReset = false;`。
- 验收：过期重置一次后，重新检测不再误判客户端魔物为全显示。
- 状态：✅

### B4 · 用户配置的小地图颜色被磁盘实测值静默覆盖
- 位置：写 `_cfgMinimapColor`：`MainWindow/MainWindow.Config.cs:62`（从 config.ini 读）、`MainWindow/MainWindow.Graphics.cs:290`；读 `_cfgMinimapColor`：**只有** `Config.cs:117`。写 `_uiMinimapColor`：`Config.cs:117`、`Graphics.cs:289`、`Graphics.cs:556`（`EchoPatchUi`，`= _diskMinimapColor`）；序列化 getter 是 `() => _uiMinimapColor`（`Config.cs:62`）
- 机制：`EchoPatchUi` 把 `_uiMinimapColor` 改成磁盘实测值却不动 `_cfgMinimapColor`，从此两者不同；而序列化读的是 `_ui`。
- 触发场景：任意一次 `EchoPatchUi` 之后，用户 config.ini 里配置的 `minimapcolor` 会在下一次任意 `SaveConfig` 时被磁盘实测值静默覆盖；`_cfgMinimapColor` 在 `LoadConfig` 之后变成纯只写字段。
- 修法：删掉 `_cfgMinimapColor`，`Config.cs:62` 的 apply 直接写 `_uiMinimapColor`；或明确加注释「config 存的是上次磁盘实测值」。
- 验收：改 config.ini 里的 `minimapcolor` 后触发一次探测与保存，配置值不被磁盘值覆盖（或行为被注释明确为设计意图）。
- 状态：✅

### B5 · `BundleFile` 构造不校验 `UncompressedSize` / `CompressedSize` 的符号与上界
- 位置：`Core/Bundle.cs:42-55`（唯一完整性检查是 `60L + ChunkCount*4L + CompressedSize > data.Length`）、`:201-211`（`ReadAll()` 直接 `new byte[UncompressedSize]`）、`:36`（`MaxChunkCount = 1_000_000`，这个上界有效）
- 机制：`CompressedSize` 为负时该不等式恒不成立，截断检查被完全绕过；`UncompressedSize` 没和 `data.Length` 关联。
- 触发场景：损坏的 bundle 头写 `UncompressedSize = 2^31-1` → `ReadAll()` 分配 2GB，而 `WriteBack2:829` 正是这么调的；负 `CompressedSize` 则跳过截断检测。
- 修法：补 `if (UncompressedSize <= 0 || CompressedSize < 0) throw new IOException(...)`，再补一条「各 `ChunkSizes` 之和 + 60 + cc*4 ≤ `data.Length`」的显式检查（比现在只看头字段可靠）。
- 验收：现有 `tests/ExileKit.Tests/BundleFileTests.cs` 仍全绿，新增负值/超界用例被拒。
- 状态：✅

### B6 · 索引解析对损坏头没有内存上界
- 位置：`Core/Bundle.cs:549-550`（`_bundleSizePos = new long[nBundles]`，`nBundles` 是 uint 零校验）、`:572-575`（`pos += (int)nDirs * 20` 有符号溢出）、`:597-605`（`new byte[data.Length - blobPos]`）、`:663`（blanket catch 吞掉）
- 触发场景：索引头 `nBundles` 被写坏成 5 亿 → 直接 `new long[5e8]` = 4GB，OOM 发生在任何边界检查之前；`nDirs` 溢出后 `pos` 变负，分配变成几 GB。
- 修法：分配前加 `if (nBundles > (uint)(data.Length / 5)) throw new IOException(...)`（每条 bundle 记录至少 4+1+4 字节）；`nDirs` 用 `long` 算偏移并按 `data.Length` 夹紧。
- 验收：构造一个 `nBundles` 巨大的损坏索引，解析抛 `IOException` 而不是 OOM。
- 状态：⚠️

### B7 · 并行重压缩抛异常时，已写好的 `.tmp_patch` 清理不到
- 位置：`Core/GameSession.cs:684`（`staged` 声明）、`:816`（`stagedBag`）、`:879`（`stagedBag.Add(tmp)`）、`:906`（一次性 `staged.AddRange(stagedBag)`）、`:981-982`（catch 只清理 `staged`）
- 触发场景：重压缩阶段任一 bundle 失败（Oodle 压缩失败 / 磁盘满 / OOM）→ `staged` 还是空的 → 其它线程已写完的 `.tmp_patch` 全部留在 `Bundles2/` 下，2.6 万个包最坏残留几十 GB。
- 修法：catch 里同时枚举 `stagedBag`（`ConcurrentBag` 可安全枚举）一起删；或直接把 `staged` 换成 `ConcurrentBag` 并在 try 之前就往里加。
- 验收：注入一次压缩失败，`Bundles2/` 下不留任何 `.tmp_patch`。
- 状态：✅

### B8 · `forceBackup` + 降档还原：把刚重建的备份当成纯净内容写回
- 位置：`Core/GameSession.cs:657`（`ClearAllExtractCaches` 把 `_pristineIndex` 置空、`_pristineTried=false`）→ `:690`（`StageOldBackup`）→ `:548-583`（`ExtractPristine` 懒加载）；`Core/PerformancePatches.cs:391-398`（还原工厂）
- 触发场景：备份过期 → 用户选「重建备份并写回」，同时把泥人从中/高档降到低/关（`restoreAllDds` / `restoreLegionDds` 为 true）→ 还原工厂从刚建好的备份（内容 = 当前客户端 = 已打过占位贴图）取「原版」→ **把占位图当成纯净内容写回去**，DDS 占位静默不还原。
- 修法：`forceBackup` 路径下不要重置 `_pristineTried`（或给 `FileWrite` 加「备份重建后工厂失效」标记），让这类还原工厂在 `forceBackup` 时直接失败并提示，而不是拿新备份当原版。
- 验收：forceBackup + 降档时，降档文件要么按真原版还原，要么明确报错，不出现「占位图被当原版写回」。
- 状态：⚠️

### B9 · 入口闸门只检查一次，提交前不复查
- 位置：`Core/GameSession.cs:660-673`（`IndexStampMatches` / `IsGameRunning`）vs `:917-931`（提交）；`:283-285` 注释自述这是「唯一能真正弄坏客户端的路径」
- 触发场景：闸门之后还有备份（`:707-764`）与并行重压缩（`:819-885`，几分钟到数十分钟），期间平台后台完成客户端更新或用户启动游戏 → 提交阶段把旧索引 + 新 bundle 盖到刚更新的客户端上。
- 修法：在 `:917` 提交之前重跑一次两道闸门（此时还没有任何正式文件被替换，不通过直接走回滚，成本为零）。
- 验收：写回期间更新客户端或启动游戏，提交前被拦下并回滚。
- 状态：⚠️

### B10 · `RestoreAll` 失败不回滚、`.tmp_restore` 不清理
- 位置：`Core/GameSession.cs:1218-1231`（覆盖循环无 try/catch、无回滚）、`:1226-1229`（`File.Copy` 后直接 `File.Move`）
- 机制：`:1218-1219` 注释说「预检全部通过后才开始覆盖」，但预检只校验「文件存在 + 长度匹配」，不校验磁盘空间与权限。
- 修法：记录已还原列表，失败时明确提示「已还原 N 个，剩余 M 个未还原，请重新点还原」；包 try/catch，失败时 `File.Delete(tmp)`；开头顺手清掉遗留的 `*.tmp_restore`。
- 验收：还原中途失败不留半截 `.tmp_restore`，且用户知道还原到了哪一步。
- 状态：⚠️

### B11 · 换客户端目录时旧 `GameSession` 的内存映射句柄不释放
- 位置：`MainWindow/MainWindow.Catalog.cs:114`（`_session = session;` 直接覆盖）vs `Core/Bundle.cs:971` 注释「映射句柄必须显式释放，不能等 GC」
- 触发场景：换目录或点「重新检测」→ 旧索引的 2 槽 `BundleFile` 缓存（可能是 MMF）没有 Dispose 路径 → 句柄只能等终结器，期间可能挡住游戏平台覆盖这些 bundle。
- 修法：`LoadAsync` 赋值前调 `_session?.ClearAllExtractCaches()`，或让 `GameSession` 实现 `IDisposable`。
- 验收：反复换目录后旧索引句柄被释放（可用句柄计数或平台覆盖行为验证）。
- 状态：⚠️

### B12 · 写回失败抛 `AggregateException`，用户只看到「One or more errors occurred.」
- 位置：`Core/GameSession.cs:819-885`（`Parallel.ForEach`）→ `:949-1000`（`throw;`）→ `MainWindow/MainWindow.Apply.cs:596-601`
- 修法：catch 里改成 `throw new IOException("写回失败：" + ex.Flatten().InnerExceptions[0].Message, ex)`。
- 验收：注入一次 bundle 失败，用户看到具体 IO 原因。
- 状态：⚠️

### B13 · `CancellationToken` 只有形参，调用方从不传
- 位置：形参 `Core/Bundle.cs:737`、`Core/GameSession.cs:1085`；不传的两处 `Core/PerformancePatches.cs:699`、`Core/PatchStateProbe.cs:67`；唯一传的是 `MainWindow/MainWindow.SkillConfig.cs:90`
- 影响：规划阶段的全量扫描（`FindFiles(DdsPath)` 命中 14.5 万个文件、`FindFilesGrouped`）不可取消；`WriteBack2` 完全没有取消通道。
- 修法：把 `ct` 一路传到 `BuildPlan` / `WriteBack2`（至少挂到 `ParallelOptions.CancellationToken`），让 `ApplyPlanAsync` 持有 `CancellationTokenSource`。
- 验收：换目录/取消时扫描能真正停下。
- 状态：⚠️

### B14 · poe.ninja「缓存新鲜」分支的 `Parse` 在 `try` 之外
- 位置：`Core/NinjaPrices.cs:159-168`（`Parse(File.ReadAllText(bodyPath))` 在 `:164`，而 `try` 从 `:172` 才开始）、`:212-242`（catch 分支从不重写损坏的 body 文件，`:217-218` 注释已承认缓存可能是上次崩溃留下的半截文件）、`:102-114`（`WriteAtomic` 在 `WriteAllText` 与 `File.Move` 之间仍有窗口）
- 触发场景：缓存文件损坏且还在 TTL 内 → `JsonException` 冒出方法外，每次启动都抛。
- 修法：把 `:159-168` 整段纳入 try；catch 里删掉或重写坏文件，让下次走网络。
- 验收：放一个损坏的缓存 body，程序能自愈而不是每次启动报错。
- 状态：✅

### B15 · 三个网络模块的响应体都没有大小上界
- 位置：`Core/CnTrade.cs:252`、`:316`；`Core/CnPrices.cs:64`；`Core/NinjaPrices.cs:193`（全部 `ReadAsStringAsync` 后 `JsonDocument.Parse`）
- 机制：没有 `MaxResponseContentBufferSize`、没有 `HttpCompletionOption.ResponseHeadersRead`、没有限长流式读取。
- 修法：给 `HttpClient` 设 `MaxResponseContentBufferSize`（几十 MB），或改 `ResponseHeadersRead` + 限长读取，超限按「接口异常」处理。
- 验收：上游返回超大响应时按接口异常处理，不 OOM。
- 状态：⚠️

### B16 · 客户端路径扫描超时后不取消底层任务
- 位置：`Core/ClientPathScanner.cs:44-55`（`Task.Run` + `Task.WhenAll(tasks).WaitAsync(2500ms, ct)`）、`:60-61`（只取 `IsCompletedSuccessfully`）、`:91-99`（`Safe`）
- 机制：`WaitAsync` 超时只让 await 侧返回，`ct` 是调用方 token 而非超时 token，5 个扫描任务继续在后台跑（`ScanDriveRoots` 遍历所有盘符顶层目录），结果被丢弃；反复点「重新检测」（`MainWindow.xaml.cs:311`）会叠加。
- 修法：`CancellationTokenSource.CreateLinkedTokenSource(ct)` + `CancelAfter(ScanTimeoutMs)`，把 token 传进 `Safe`。
- 验收：超时后后台扫描任务确实停止。
- 状态：⚠️

### B17 · 检测子进程超时被 kill 后不清理临时文件
- 位置：`MainWindow/MainWindow.Graphics.cs:313-330`（超时 → `p.Kill(true)` → `return null`，**没删 `outPath`**）、`:332-366`（两次尝试复用同一 `outPath`，只在两次都失败时才删）；`Core/PatchStateProbe.cs:141-142`（`WriteResult` 的 `catch {}` 吞掉写失败）
- 触发场景：第 1 次超时被杀后留下完整 JSON，第 2 次退出码为 0 但写文件失败（被 `catch {}` 吞掉）→ 父进程把第 1 次的结果当成第 2 次的成功结果。
- 修法：`WaitProbe` 每次尝试前先 `File.Delete(outPath)`；`PatchStateProbe.WriteResult` 写失败时把 `Ok` 置 false。
- 验收：两次尝试的结果不会互相污染。
- 状态：⚠️

### B18 · 没有单实例保护，两个实例抢同一个 `config.ini.tmp`
- 位置：`MainWindow/MainWindow.Config.cs:419-421`（固定文件名 `ConfigPath + ".tmp"`）；全仓无 `Mutex`
- 影响：交错写同一 `.tmp` 时 `File.Move` 抛 `IOException` 被 `:423` 接住；已有的 config.ini 不会被写坏（Move 是原子的），但这次保存会丢。
- 修法：tmp 名加 pid / Guid，或加单实例 Mutex。
- 验收：两个实例同时保存不丢配置。
- 状态：⚠️

### B19 · `CnTrade` 的 result id 未转义就拼进 URL 路径段，且该请求带 POESESSID
- 位置：`Core/CnTrade.cs:294-298`（ids 只过滤「是字符串 / 非空」）、`:312-313`（`$"{Host}/api/trade/fetch/{string.Join(",", ids)}?query=..."`，同一行的 `query` 做了 `Uri.EscapeDataString` 而路径段没有）、`:314` + `:404-405`（`AddCookie` 挂 POESESSID）
- 机制：`ids` 是服务端可控字符串，可含 `../`；.NET `Uri` 默认折叠 dot-segment，会让这个**带凭证的**请求落到同域任意路径。
- 触发场景：需要官方接口响应被篡改（服务端被攻破；TLS 在，所以不是普通中间人）。影响面被 `Host` 常量（`:58`）限制在同域，不是完整 SSRF。
- 修法：校验 id（长度上界 + `[A-Za-z0-9]` 字符集），或逐个 `Uri.EscapeDataString`；同时给 fetch URL 长度设上界。
- 验收：含 `../` 的 id 不会改变请求路径。
- 状态：✅（审计者把它从「漏洞」降级为加固项：需攻破官方接口或篡改响应才触发）

### B20 · POESESSID 明文启动时无条件写进隐藏的文本框
- 位置：`MainWindow/MainWindow.Config.cs:132-135`（启动时无条件把 `_cnSess` 同时写进 `PwdSess.Password` 和 `TxtSess.Text`，即使 `_sessRevealed == false`）
- 修法：只在用户点「显示」时才填 `TxtSess`。
- 验收：未点显示时 `TxtSess.Text` 为空。
- 状态：⚠️

## 9. P2 · 违反 AGENTS.md / 重复逻辑 / 一致性（16 条）

### C1 · 坐标调试窗整体脱离主题系统
- 位置：`Views/CoordinateDebugger/CoordinateDebugWindow.xaml:7`（窗口底 `#F7F8FA`）、`:20-24`（自建 `CDText`/`CDSub`/`CDCard`/`CDCard2`/`CDStroke`）、`:28,34,37`（小按钮模板）、`:56,61,64`（主按钮模板）、`:86,92`（开关）、`:125,130`（行悬停/选中底色）；文件头 `:16` 自称「配色独立」
- 问题：全是 `StaticResource` 固定的浅色值，主题切换不会替换它 → 石墨 / 流放两套深色主题下这个窗口仍是浅色；AGENTS §1 的例外清单是封闭的，不含它。
- 修法：`CDText→TextMain`、`CDSub→SecondaryText`、`CDCard`/`CDCard2→SurfaceAltBrush`、`CDStroke→CardStroke` 全部改 `DynamicResource`；`CDSmallBtn`/`CDPrimaryBtn` 换 `AppWhiteButton`/`AppPrimaryButton`，`CDToggle` 换 `ToggleSwitch`。
- 状态：✅（12+ 处硬编码色）

### C2 · 三态勾选框的未选中描边写死浅灰
- 位置：`Styles/UiKit.xaml:1017`（`CellTriCheck`）、`:1064`（`LabeledTriCheck`），值 `BorderBrush="#BFC5D1"`；使用方 `Views/BeastConfigDialog.xaml:275,283`、`Views/SkillConfigDialog.xaml:86`
- 问题：这是模板内「使用」而非画刷定义，不在 §1 例外内；深色主题下卡片底是 `#1C1D22`/`#211B15`、`CtrlStroke` 是 `#383B45`/`#4A3B2C`，这根浅灰会比其余描边亮一截。
- 修法：改 `{DynamicResource CtrlStroke}`（或 `CtrlStrokeHover`）；若要单独一档语义色，按 §1 三处同步补齐。
- 状态：✅

### C3 · 字号四档被违反 8 处
- 位置：`Views/CoordinateDebugger/CoordinateDebugWindow.xaml:104`、`:143`、`:155`、`:184`、`:190`、`:196`、`:202`（均 12.5）、`:210`（11.5）；`MainWindow/MainWindow.CoordinateOverlay.cs:251`（code-behind `FontSize = 10.5`）
- 修法：12.5 → 13，11.5 → 11，10.5 → 11。
- 状态：✅

### C4 · `BeastConfigDialog` 覆盖系统色用了写死的浅色值
- 位置：`Views/BeastConfigDialog.xaml:110-112`（`SystemColors.HighlightBrushKey = #EFF6FF`、`HighlightTextBrushKey = #1F2937`、`InactiveSelectionHighlightBrushKey = #F7F8FA`）
- 问题：这三值等于靛蓝主题的 `AccentSoftBrush`/`TextMain`/`SurfaceAltBrush`，写死后深色主题不跟随。**未确认**：同文件 `:114` 的 `DataGridCell` 隐式样式与 `:241` 的 `DataGrid.RowStyle` 都没有 `BasedOn` 主题默认样式，各自重写了 `IsSelected` 背景，所以这三条**可能完全是死代码**。
- 修法：若确认无用直接删；若确实生效，改成引用语义画刷。
- 状态：✅（是否死代码需实机确认）

### C5 · 自造按钮样式 3 处
- 位置：`Views/BeastConfigDialog.xaml:295-320`（名称列头筛选图标，24×24 圆）、`:365-420`（价格刷新图标，带自转动画）、`Views/SkillConfigDialog.xaml:31-60`（搜索框清除按钮，22×22）
- 问题：AGENTS §3「不要新造按钮样式」，UiKit 已有 `IconButton`（24×24、圆角 6、悬停浅底）；SkillConfigDialog 的清除按钮还与 `ui:Input.ShowClearButton`（`Controls/Input.cs:38`）功能重复，两套清除按钮并存。
- 修法：改 `Style="{StaticResource IconButton}"`；清除按钮改用 `ui:Input.ShowClearButton="True"`（`BeastConfigDialog.xaml:48` 已是这个用法）。
- 状态：⚠️

### C6 · `ScrollViewer` 未用 `OverlayScrollViewerTemplate`
- 位置：`Views/CoordinateDebugger/CoordinateDebugWindow.xaml:165`（`VerticalScrollBarVisibility="Hidden"` + 系统默认样式）、`Views/PriceDialog.xaml:65`（`Disabled` 且无模板；数据源上限 10 条，当前不会裁剪）
- 修法：两处都加 `Template="{StaticResource OverlayScrollViewerTemplate}"` + `VerticalScrollBarVisibility="Auto"`。
- 状态：⚠️

### C7 · 会显隐的元素占了布局槽位
- 位置：`Views/ResultDialog.xaml:28-40`（取消按钮）、`:42-54`（次按钮）；`Views/ClientPickerDialog.xaml:108-110` + `Views/ClientPickerDialog.xaml.cs:56`（`SetAllowCancel` 运行期切换 `BtnCancel.Visibility`）
- 问题：`Collapsed↔Visible` 切换时主按钮会横向位移，违反 AGENTS §6。
- 修法：给这两个按钮各留固定宽度的占位列，或改成 overlay。
- 状态：⚠️

### C8 · `MutedText`（≈2.6:1）用于说明性文字
- 位置：`Views/ReleaseSettingsView.xaml:58,68,80,91,102`、`Views/ClientPickerDialog.xaml:99`、`Views/SkillConfigDialog.xaml:97`
- 问题：AGENTS §1 只允许 `MutedText` 用于时间戳/占位符，说明文字一律 `SecondaryText`；合规用法可对照 `Views/PriceDialog.xaml:89`、`Controls/NoticeDrawer.xaml:102`（都是时间）。
- 修法：全部换 `SecondaryText`。
- 状态：⚠️

### C9 · ViewModel 里下沉了 WPF 类型（10 处）
- 位置：`ViewModels/BeastVm.cs:62`（`Visibility FirstBornTag`）、`:65`（`Brush TintBrush`）、`:81`、`:84`；`ViewModels/ResultVm.cs:80,82,84,85`（`Brush` + `Geometry`）；`ViewModels/ApplyItemVm.cs:10`（`Brush TagBrush`）；范围外同类 `Core/NoticeCenter.cs:50,53,56`
- 说明：`ResultVm.cs:13-15` 的注释表明这是刻意沿用既有做法，但与「VM 不依赖 WPF 类型」冲突；`ResultVm` 里成对写死的浅/深色画刷（`:16-36`）也没走 `ThemePalette`。
- 修法：改成 `bool`/`string` + `BooleanToVisibilityConverter` 或 XAML `DataTrigger`；`ResultVm` 的图标几何可留在 View 层用 `DataTrigger` 选。**这是大范围改绑定，建议单独一批做。**
- 状态：⚠️

### C10 · 同一「是否有待应用改动」判定写了三遍
- 位置：`MainWindow/MainWindow.Graphics.cs:668-678`（`PerfPending()`）↔ `:637-647`（`ComputeCardPending` 的五项）；第三份是 `MainWindow/MainWindow.Apply.cs:83-92`（只用于 `hiddenChanged`/`lockedChanged` 警告文案）
- 问题：`PerfPending()` 与那五项当前**逐字等价**（已逐项核对 legionProtect 的四条 `>0` 条件），调用点有四个（`Graphics.cs:731`、`Apply.cs:170`、`Apply.cs:424`）。唯一潜在分歧是 `ComputeCardPending` 在 `Graphics.cs:620` 有早退而 `PerfPending()` 没有（实际不可达）。现在没坏，但下一次改判定必然只改一处。
- 修法：`PerfPending()` 改成复用 `ComputeCardPending(out _)` 的结果，删掉重复表达式。
- 状态：✅

### C11 · 小地图 / 视距 / 去雾的 pending 谓词在两个分部类各写一遍
- 位置：`MainWindow/MainWindow.Apply.cs:141-142`、`:151-152`、`:160` ↔ `MainWindow/MainWindow.Graphics.cs:630-631`、`:632-633`、`:634`
- 问题：三段表达式逐字相同，守卫条件也等价（`Graphics.cs:628` vs `Apply.cs:138`）。
- 修法：抽成 `MinimapPending()` / `ViewPending()` / `FogPending()` 三个私有方法，两处共用——`BeastToggleMap`（`Apply.cs:53`，被 `Apply.cs:99` 与 `Graphics.cs:625` 共用）已经是这么做的，照抄即可。
- 状态：✅

### C12 · `_man*` 八个字段的归零块写了三遍，语义微妙不同
- 位置：`MainWindow.xaml.cs:212-220`（`ClearManifest`）、`MainWindow/MainWindow.Config.cs:195-201`（`LoadManifest` 开头）、`:265-269`（`ResetPerfToVanilla`，**故意不清**勾选清单，见 `:253` 注释）
- 修法：抽 `ResetManifestState(bool keepLists)`。
- 状态：⚠️

### C13 · `_diskShown` 已不是真相来源却仍在维护
- 位置：声明 `MainWindow.xaml.cs:149`；写 `MainWindow/MainWindow.Catalog.cs:125`、`:148`、`MainWindow/MainWindow.Apply.cs:570`；读 `Catalog.cs:156`（无清单时的开关推断）与 `Graphics.cs:620`（**只用 `.Count`**）
- 问题：`ComputeCardPending` 已改用 `_session.CountBeastWrites(BeastToggleMap(...))`（`Graphics.cs:622-625` 的注释「不依赖 `_diskShown`，快照路径下它可能被修正过」就是漂移后打补丁的证据）。480 条的字典只剩「非空判断 + 一次推断」，三处写入都可能与 `session.CurrentBeastToggles()`（`Core/GameSession.cs:498`）漂移。
- 修法：`Graphics.cs:620` 的守卫改成只判 `_session == null`，`Catalog.cs:154-160` 的推断改用 `session.CurrentBeastToggles()`，删掉 `_diskShown`。
- 状态：✅

### C14 · 纯净索引三元组无锁，跨线程可见
- 位置：`MainWindow/MainWindow.Graphics.cs:437-444`（fire-and-forget `Task.Run(() => { _session?.ClearAllExtractCaches(); ... })`）↔ `MainWindow/MainWindow.Apply.cs:348`（`Task.Run` 内 `ExtractPristine`）；`Core/GameSession.cs:548-583`（`ExtractPristine` 无锁读写）、`:1105-1112`（`ClearAllExtractCaches` 无锁写）；对照 `Core/Bundle.cs:1053-1064` 的解压缓存是 `lock (_cacheLock)` 保护的
- 触发场景：`Catalog.cs:177` 的 `SetBusy(false)` 早于该 fire-and-forget 任务结束，用户可立刻点「应用」；若交错，`ExtractPristine` 可能看到 `_pristineTried == true` 而 `_pristineIndex == null` → 返回 null → `Apply.cs:349` 计入 `missing++` → 预览谎报「缺少 N 个文件的纯净存档」并建议点「还原」。不损坏数据，但误导用户。
- 修法：给这三个字段加锁，或把 `ClearAllExtractCaches` 从 fire-and-forget 挪到 `LoadAsync` 收尾（`Catalog.cs:177` 之前）。
- 状态：⚠️

### C15 · `StartRelease` 在 `_releaseRunning = true` 之后、`try` 之前有 14 行裸奔
- 位置：`MainWindow/MainWindow.Release.cs:155`（`async void StartRelease`）、`:175`（置真）、`:176`（`GameInput.Activate`）、`:177`（`GetClientScreenRect`）、`:187`（`WindowState = Minimized`）、`:188`（`new CancellationTokenSource()`）、`:190`（`try`）
- 触发场景：任一 P/Invoke 抛异常 → `async void` 逃到 `App.xaml.cs:25` 的 `DispatcherUnhandledException`（只弹 MessageBox，`a.Handled = true`，进程继续）→ `_releaseRunning` 永久为 true、无 `_releaseCts`、窗口已最小化；`PollHotkeys`（`:116`）一直走「正在释放，忽略」，只能靠停止快捷键（`:119`）脱困。
- 修法：把 `_releaseRunning = true` 挪到 try 内第一行，或把 176-189 包进 try 并在 catch 里 `StopRelease(...)`。
- 状态：⚠️

### C16 · 静态委托持有窗口实例 / `CancellationTokenSource` 只 Cancel 不 Dispose
- 位置：`MainWindow/MainWindow.Settings.cs:102-105`（`CoordinateDebugWindow` 的四个静态委托 `GetActiveBoxes`/`GetZones`/`DrawToggleChanged`/`DebugStateChanged`，定义在 `Views/CoordinateDebugger/CoordinateDebugWindow.xaml.cs:67/95/109/143`，全仓无 `= null`）、`:108`（`Show()` 未挂 `Closed` 清理）；`MainWindow/MainWindow.SkillConfig.cs:76-78`（每次 `VerifySkillPathsAsync` 都 `new` 覆盖旧 `_verifyCts`，旧的不 Dispose），`:114` 与 `MainWindow.xaml.cs:290` 只 `Cancel()`
- 对照：`_releaseCts` 在 `MainWindow.Release.cs:207` 正确 `Dispose()` 了。
- 修法：`Settings.cs:108` 之后挂 `Closed` 把四个静态字段置 null（或在 `MainWindow.xaml.cs:285` 的 `Closed` 里统一清）；`_verifyCts` 改成「先 `Cancel()` + `Dispose()` 旧的再换新的」（`CancelSkillConfig` 的 `catch (ObjectDisposedException)` 已为此留了口子）。
- 状态：⚠️

## 10. P3 · 清理项 / 死代码（按文件分组）

`Core/`：
- `Core/Bundle.cs:219-277` `BundleFile.Save()`：生产只走 `SaveToFile`（`GameSession.cs:878`、`:913`），测试也没调它；它和 `SaveToFile`（`:366-380`）各自维护一份**完全相同**的 60 字节头 + size 表布局，改一处忘另一处就会分叉——这条真正的风险在这里。
- `Core/Bundle.cs:189-199` `ReadChunk()`（只被 `Save` 用）、`:699-704` `CountNulls()`（零调用）、`:810-815` `PatchFileEntry(string,…)`（零调用，且内部 `FileList.IndexOf` 是 300 万条线性扫描）。
- `Core/Bundle.cs:829-834` `PatchBundleSize` 越界静默 `return`，与 `PatchFileEntryAt`（`:818-826`）抛异常不一致，会把「索引被写坏」这种真错误吞掉。
- `Core/Bundle.cs:748` `ScanPaths` 每次都 `new Regex`，而 `Core/PatchRules.cs:292-306` 有 `_rxCache`（技能屏蔽几十个查询就是几十次重新解析）。
- `Core/Bundle.cs:843-857` `_rootFileCache` 目录枚举结果永久缓存，客户端运行期间被更新后大小写兜底匹配会用到过期列表（建议在 `ClearExtractCache` 里一并清空）。
- `Core/NameHash.cs:16-22` `Compute(byte[],int,int)` 为了切片先整段拷贝，`TryParsePaths` 对 300 万条记录各调一次 = 300 万次小数组分配（改成 `ComputeCore(byte[] data, int offset, int len)`）。
- `Core/DatTable.cs:94-95` `WriteBool()`（零调用）、`Core/GameSession.cs:532-535` `WriteBack()`（已被 `WriteBack2` 取代）、`:1234-1279` `SchemeJson()`/`ApplySchemeJson()`/`ExportZip()`、`Core/BackupManifest.cs:92-93` `Has()`（只有测试用）。
- `Core/GameSession.cs:634-640` `Process.GetProcessesByName` 的数组不 Dispose（改 `using var`）。
- `Core/CnPrices.cs:26` 注释声称「缓存 1 小时」，`:52-73` 实现里没有任何缓存（每次启动 + 每次切联赛各打一次请求）。
- `Core/ConfigStore.cs:85-108` 配置头注释承诺「再次保存时保留这些注释」，实际只保留表里写死的注释。
- 分层违规：`Core/NoticeCenter.cs` 是 `Core/` 里唯一的 WPF 反向依赖（`Visibility`×2、`:37` `ICommand`、`:56`/`:151-169` `Brush`/`Color`、`:153`/`:161` `ThemePalette`），搬走代价低到中（改动集中在 `Controls/NoticeDrawer.xaml`、`Controls/NoticeBar.xaml.cs`、`MainWindow/MainWindow.Notices.cs:34-44`）；`Core/ClientPathScanner.cs:10` 与 `Utils/TextFormat.cs:4` 互指（把 `TextFormat.ShortPath` / `ResolveGameDir` 下沉到 `Core` 即可）。

`MainWindow/`：
- `MainWindow.xaml.cs:174` `_autoSelectedSkills` / `_autoSelectedSpectres`：全仓只有声明处，注释描述的功能不存在。
- `MainWindow/NotificationOverlay.cs:126` `NIIF_INFO`/`NIIF_WARNING`/`NIIF_ERROR` 三个常量从未被引用（只用了 `NIIF_NONE`）。
- `MainWindow/MainWindow.Config.cs:238-239`：`if (_session.IsLight) stale = ManifestHashStale(); else { try { stale = ManifestHashStale(); } catch { stale = false; } }`——两个分支等价，`ManifestHashStale()`（`:294-307`）内部已把唯一会抛的 `IndexFingerprint()` 包在 try/catch 里，整块是死代码。
- `MainWindow/MainWindow.Config.cs:179-184`：`MarkPerfChanged()` 首行的 `_loadingPerf` 守卫与全部 8 个调用点（`Graphics.cs:48/56/74/82/88/94/100/110`）自带的同一守卫重复。
- `MainWindow/MainWindow.Config.cs:60-61`：`divinerate`/`chromarate` 下界从 `> 0` 放宽成 `>= double.Epsilon`（对比重构前的 `dr > 0`）→ `DivineRate=0` 现在生效，`Core/CnTrade.cs:384` 的 `divineRate > 0` 让神圣石挂单不再折算，`FillStats`（`:389-402`）只统计混沌石；上界 `double.MaxValue` 会让 `ConfigStore.Dbl` 写出几百位数字串。
- `MainWindow/MainWindow.Apply.cs:432-435`：注释描述的「`HideWriteBusy` 放在 await 之后永远跑不到、遮罩会卡死」已被 `:440-443` 的 `finally` 修好，注释现在会误导读者。
- `_affFiles`（`MainWindow.xaml.cs:151`）：只写不读（`Graphics.cs:389/417/423`、`Catalog.cs:200` 写，`Catalog.cs:241` 写进快照再读回），`PlanRestore` 走的是 `_session.FindFiles(Patches.PatAffliction)`（`Apply.cs:339`）。要么删掉，要么在 `PlanRestore` 里真正用上它省一次索引扫描。
- `MainWindow.xaml:23` `MiRestore`：全仓唯一的 `Mi*` 命名，处理器却叫 `BtnRestore_Click`（`Apply.cs:605`）。
- 命名两套：主窗口用 `PwdSess`/`TxtSess`（类型前缀，`Txt*` 只有这一个），视图用 `FilterBox`/`SearchBox`（`*Box` 后缀）。
- `MainWindow/MainWindow.CoordinateOverlay.cs:251`、`MainWindow/NotificationOverlay.cs:45,52`：code-behind 里的字号越档与硬编码色（`#1F2937`/`#4B5563`/`#E5E7EB` + `Brushes.White`/`Colors.Black`），顶层提示卡片不跟随主题。严格说 AGENTS §1 的字面范围是 XAML，但精神一致。

`Styles/`、`Views/`、`ViewModels/`：
- `Styles/UiKit.xaml:131-155` `AppButtonTemplate`：唯一引用是 `:192` 的 `AppButton`，而 `AppPrimaryButton`/`AppBlueButton`/`AppWhiteButton`/`AppSplitLeft/Right` 全部覆盖 `Template` → 永不实例化；顺带带着 `:141` 的 `Background="#000000"` 硬编码。`:771` `TopMenuItem`、`:1103` `DiffToggle` 零引用（`AppBlueButton`/`AppSplitLeftButton`/`AppSplitRightButton` 零引用是 AGENTS 预期状态，不算）。
- `Views/BeastConfigDialog.xaml:135-142`：`DataGrid.Resources` 里的隐式 `DataGridRow` 样式被 `:241` 的 `DataGrid.RowStyle` 覆盖（显式 Style 优先），悬停触发器与 `:254-257` 重复且永不生效。
- `Views/BeastConfigDialog.xaml:349`：用 `Opacity="0.55"` 制造弱化层级（英文名），不随主题。
- `ViewModels/BeastVm.cs:59` `TypeLabel`、`:79` `FullName`、`:84` `HasUse`、`:96-105` `UsePopupOpen`：无任何绑定或调用（`UsePopupOpen` 的职责实际由 `Views/BeastConfigDialog.xaml.cs:64` 直接操作 `UsePopup.IsOpen` 承担）。
- 无用 `x:Name`：`Views/RiskConfirmDialog.xaml:89` `BtnConfirm`、`Controls/NoticeDrawer.xaml:10` `Host`、6 个文件的 `x:Name="Root"`（`PriceDialog` 与 `PreviewDialog` 的 `Root` 确实在 `OnShown()` 里用了）。
- 弹窗底部按钮宽度偏离 `MinWidth/Width 100`：`Views/ReleaseSettingsView.xaml:181,202,205`（`Width="90"`）、`Views/RiskConfirmDialog.xaml:91`（`Width="120"`）、`Views/ClientPickerDialog.xaml:106`（无宽度）、`:112`（`MinWidth="110"`）。
- `TextButton`/`IconButton` 覆盖了样式默认高度：`Controls/NoticeDrawer.xaml:53`（24，默认 20）、`:96`（20）；`Controls/NoticeBar.xaml:31`（18）、`:45`（IconButton 压成 18×18，默认 24×24）。
- 卡片图标未走 `CardIcon`：`Views/PriceDialog.xaml:22-26`、`Views/PreviewDialog.xaml:21-26`、`Views/ResultDialog.xaml:14-20`（后两个连 `CardIconPath` 都没用，线宽/圆头各自手写）。
- 字体族不一致：`Views/CoordinateDebugger/CoordinateDebugWindow.xaml:8` `FontFamily="Microsoft YaHei, Segoe UI"`，全工程只有这一个窗口设置。
- `Views/SkillConfigDialog.xaml:73-78`：`Border` 样式默认与 `IsMouseOver` 都设 `SurfaceAltBrush`，触发器等于无效，悬停无反馈。
- `Views/CoordinateDebugger/CoordinateDebugWindow.xaml:186,192` 写了 `IsChecked="False"`，`:198,204` 同组开关没写，写法不一致。
- `Views/ClientPickerDialog.xaml:6` 注释称「遮罩点击由基类接管」，但 `Views/ClientPickerDialog.xaml.cs` 没有 `override OnScrimClicked`（`SkillConfigDialog`/`ResultDialog`/`PreviewDialog` 同样没有）→ 点遮罩实际不会关闭，`Views/OverlayDialog.cs:35` 提供的钩子没人接。

## 11. P4 · 工程配置与文档（7 条）

### D1 · AGENTS.md 已与代码脱节 4 处
- §1「已知遗留：`Controls/NoticeDrawer.xaml` 的 `Mask` 仍是 `#40000000`」→ 实际 `Controls/NoticeDrawer.xaml:11` 已是 `Fill="{DynamicResource ScrimBrush}"`。
- §7 声明行号 `564 / 576 / 619 / 790 / 827` → 实际 `Styles/UiKit.xaml` 是 `564 / 576 / 629 / 806 / 867`（5 个错 3 个，文件已长到 1127 行）。**行号是易腐信息，建议改成资源键名描述。**
- §2 字号四档 → 见 C3（8 处违规）。
- §1 字面量例外清单漏了两个文件：`Views/CoordinateDebugger/CoordinateDebugWindow.xaml`（15 处）、`Views/BeastConfigDialog.xaml`（3 处）。
- 状态：✅

### D2 · `build.bat` 的 config.ini 保护有陈旧备份漏洞
- 位置：`build.bat:45`（`if exist "%CFG%" copy /Y "%CFG%" "%CFGBAK%" >nul 2>nul`，**失败被 `2>nul` 完全吞掉**）、`:54`（`if exist "%CFGBAK%" copy /Y "%CFGBAK%" "%CFG%" >nul 2>nul`，无条件回写）、`CFGBAK` 从不删除
- 机制：备份失败时 `CFGBAK` 保留上一轮构建的旧备份，`:54` 会把它写回去 → 用户最新配置被静默回退，且这个陈旧状态会永久持续。
- 触发场景：`dist\config.ini` 被占用（刚被 `taskkill` 的进程尚未释放句柄，或杀进程本身失败）。
- 修法：备份前先 `del /F /Q "%CFGBAK%"`；备份后校验 `if not exist "%CFGBAK%"` 则报警并跳过还原；还原失败要 `echo` 出来而不是 `2>nul`。
- 状态：✅

### D3 · 测试工程从来没被编译过
- 位置：`tests/ExileKit.Tests/ExileKit.Tests.csproj:5` 与 `ExileKit.csproj:5` 都是 `net8.0-windows`，两边都没有 `<EnableWindowsTargeting>true</EnableWindowsTargeting>`（全仓 grep 无命中）；`build.bat:12` 只构建主工程；仓库无 `.sln`
- 机制：非 Windows 上 SDK 会报 NETSDK1100；Windows 上 `build.bat` 也不构建测试，主工程又用 `ExileKit.csproj:42` 排除了 `tests\**\*.cs`。
- 现状：6 个测试文件（`PatchStoreTests` / `BundleFileTests` / `PathQueryTests` / `BackupManifestTests` / `LegionProtectTests` / `CoordinateConfigTests`）逐条静态核对**未发现签名不匹配**，但这不能替代一次真实编译。
- 修法：两个 csproj 都加 `<EnableWindowsTargeting>true</EnableWindowsTargeting>`（只影响交叉编译，不影响 Windows 行为）；`build.bat` 加一步构建测试工程。
- 状态：✅

### D4 · `dotnet test` 会覆盖已发布的 exe
- 位置：`ExileKit.csproj:22`（`<OutputPath>dist\</OutputPath>`）+ `:23-24`（`AppendRuntimeIdentifierToOutputPath=false` / `AppendTargetFrameworkToOutputPath=false`）
- 机制：输出路径不含 Configuration，测试工程的 `ProjectReference` 触发主工程构建时 Debug 与 Release 都写进同一个 `dist\`，会覆盖 `build.bat` 刚产出的 `dist\ExileKit.exe`；若 exe 已被 `build.bat:67` 拉起还会出现 MSB3021。
- 修法：主工程改成 `dist\$(Configuration)\`，或让测试工程用 `Reference` 指向已构建的 dll，或至少在 `dotnet test` 前先 `taskkill`。
- 状态：✅

### D5 · csproj 兜底 glob 漏了 `EmbeddedResource`
- 位置：`ExileKit.csproj:41-46`（移除了 `Compile`/`None`/`Page`/`ApplicationDefinition`，没移除 `EmbeddedResource`）
- 现状无害（tests 下没有 `.resx`），但一旦有人加资源文件就会编进主程序。
- 修法：补 `<EmbeddedResource Remove="tests\**\*.resx" />`。
- 状态：⚠️

### D6 · `dist\` 不在 `DefaultItemExcludes` 里
- 位置：`ExileKit.csproj:22`（只改了 `OutputPath`，没改 `BaseOutputPath`）
- 机制：SDK 的 `DefaultItemExcludes` 用的是 `$(BaseOutputPath)/**`，所以 `dist/**` 不会被默认排除。当前 `dist/` 不存在且产物里没有 `.cs`/`.xaml`/`.resx`，现状无害。
- 修法：显式加 `<DefaultItemExcludes>$(DefaultItemExcludes);dist/**</DefaultItemExcludes>`。
- 状态：⚠️

### D7 · `build.bat` 的 `taskkill` / `rmdir` 失败被吞掉
- 位置：`build.bat:39-42`（三个 `taskkill /F /IM` 全 `>nul 2>nul`）、`:49`（`rmdir /S /Q obj`）
- 机制：进程以更高权限运行或映像名不同 → 句柄不释放 → `:52` 构建失败；`rmdir` 被锁文件时会「部分删除」，留下正是它想清掉的陈旧 `obj`。
- 修法：`taskkill` 后 `if errorlevel 1` 等句柄释放；`rmdir` 后校验 `if exist "%~dp0obj" echo [WARN] obj 未清空`。
- **不要改**：`:53` 的 `set "BUILD_RC=%ERRORLEVEL%"` 紧跟 `:52` 的 build、`:55` 用 `BUILD_RC` 而非 `ERRORLEVEL` 判断，这两点是对的。
- 状态：✅

## 12. 建议补的测试（按危险度排序）

1. **`BundleFile.Save` / `SaveToFile` 的 `Compressor=0` 往返** —— 这是唯一真正往客户端写字节的函数（`Core/Bundle.cs:219` / `:283`，由 `GameSession.cs:878`、`:913` 调用），目前 0 覆盖。关键可行性：`Compressor=0` 时 `oodle` 全程不被解引用（`:180` 的 `ReadChunkRanted` 走 `keepSrc = true`、`:251` 走裸数据分支），**不需要 `oo2core.dll`、不需要 Windows、不需要真实客户端**。要覆盖：头字段往返、某 chunk 未变化时复用原压缩字节、某 chunk 变化时重写。
2. **`BundleIndex.PatchFileEntryAt` / `PatchBundleSize` 的原地改索引 + 回滚重放** —— 回滚的 `basePos = _fileTablePos + idx*20 + 12`（`:821`）算错 4 个字节，回滚就会把索引改成指向垃圾偏移；`GameSession.cs:958-961` 的重放是事务回滚的全部依据。用 `new BundleIndex(data, gameDir, oodle: null, light: true)`（`:539`，`light` 跳过路径段与 bundle 定位）即可测。
3. **`NameHash.Compute` 黄金向量** —— `Core/Bundle.cs:660` 有 `if (nFiles == 0 || assigned * 10 < nFiles * 9) return;`，**校验通过率不足 90% 就静默放弃**，`HasPaths` 变 false，技能屏蔽表现为「勾了却没屏蔽」且无任何报错。零依赖、几行代码，收益极高。
4. **`DatTable` 的 schema 版本闸门 + `ApplyBeastToggles` 的两条不变量** —— 构造器在 `magic != RowsEnd` 时必须抛 `IOException`（`:67-68`，客户端 schema 变了就拒绝写）；只改 `OriginalRedRows()` 内的行（`GameSession.cs:467`）；逻辑值没变就不碰该字节（`:470`，保留原版 `0xFE`）。这条不变量一旦被后人「顺手规范化」，整个魔物表会被写坏且不可逆。
5. **写回事务的闸门** —— `GameSession.cs:735-748`（备份已存在但磁盘长度 ≠ 清单登记 `Size` 时必须抛且不覆盖）；`BackupManifest.Load` 损坏时 `WriteBack2` 整体中止（`:709` 无 try/catch）；`StageOldBackup`（`:605`）与回滚路径的 `Directory.Move(oldBackup, bdir)`（`:987-998`）失败时旧还原点必须复位；`GameSession.cs:660-673` 两道前置闸门必须在写任何文件之前抛出。

## 13. 已排除的误报（不要重复调查）

- ❌ **「凭证入库」**：`dist/` 已在 `.gitignore:3`，运行时那份带 DPAPI 密文的 `config.ini` 不会被提交；被跟踪的只有仓库根的模板，`Poesessid=` 为空。
- ❌ **「回滚失败后原版彻底丢失，连 RestoreAll 都救不回来」**：`oldBackup` 会复位回 `__POE_Tools_Backup`；真正的问题是用户不知道客户端可能处于半写回态，且最精确的那份快照被删掉（见 A2）。
- ❌ **POESESSID 明文泄露**：逐通道核过——日志只记长度（`MainWindow.Settings.cs:128`、`:144`）、异常消息不含凭证、临时文件只有密文（`MainWindow.Config.cs:419`）、剪贴板只用于客户端目录与魔物名（`MainWindow.Notices.cs:129`、`MainWindow.Catalog.cs:389`）、磁盘是 DPAPI `CurrentUser`（`Core/CnTrade.cs:100-123`，`SanitizeSess` 在存/取/发三处都清洗）。无泄露；弱化项见 B20。附带说明：`Core/CnTrade.cs:122` 的 `catch { return ""; }` 让「换机器/换用户后解不开」表现为「未设置」，但**不会**抹掉密文（`_cfgSessEnc` 只在三处被赋值）。
- ❌ **`CoordinateDebugWindow.xaml:123` 的 `MultiDataTrigger` + `RelativeSource Self`**：写法少见，未确认运行期是否解析到该 `Grid`，不建议直接改（稳妥写法是拆成 `Trigger Property="IsMouseOver"`）。
- ❌ **`Core/Bundle.cs:988-1010` `ExtractUncached` 走无锁路径**：当前调用方都是单线程（`hasFactory` 时 `maxPar=1`，见 `GameSession.cs:788-789`），**没有实际竞态**，只是结构上没有防护。
- ❌ **配置读写是否有第二套实现**：读只有 `MainWindow.Config.cs:114` 一处 `ConfigStore.Apply`，写只有 `:418` 一处 `ConfigStore.Serialize`；旧的 `switch (key)` 逐行解析与字符串数组拼装已被整段删除；`Views/CoordinateDebugger/CoordinateDebugWindow.xaml.cs:313` 的 `IniText.Section` 读的是**另一个文件**（`coordinate_debug.ini`）。单源化是彻底的。
- ❌ **`ExileKit.Tests.csproj` 未设 `TreatWarningsAsErrors`**：这是好事，xUnit 分析器只会是警告，不要加。

## 14. 建议修复顺序

1. **P0 七条（A1–A7）**：全部位于失败/异常路径，正常使用碰不到，但一旦碰到就是客户端损坏或凭证丢失。
2. **P1 里已核的几条（B1–B5、B7、B14）**：会误导用户或静默改用户数据，改动都很小、互不依赖，适合一批做完在 Windows 上编译验证一次。
3. **一次结构收敛**：把「目标态 / 客户端态 / 已写回态」收成一个不可变 record（暂称 `ClientState`），由 `LoadAsync` 唯一构造，`ComputeCardPending` 与 `BuildApplyPlan` 都只吃它的副本 —— C10 / C11 / C12 自动消失，B1 的后台读变成「后台只读不可变值」，B2 那种「改了状态忘了刷新」也会因为刷新入口收敛而暴露出来。
4. **文档与工程配置（D1–D4）**：AGENTS.md 对齐、`build.bat` 备份漏洞、让测试工程能被编译。

## 15. 汇报要求

- 明确区分「已静态核验」与「需 Windows 编译 / 实机验证」；本机无法编译运行，不要声称验证过运行行为。
- 改动涉及图标造型、动画、滚动条、主题时，必须说明「需实机看一眼才算完成」。
- 不确定的取舍（尤其会改变观感或交互结构的）提出来交给用户决策，不要自行推进；大面积改动（例如 C9 的 VM 去 WPF 类型、启用工程级 Nullable）拆成后续独立步骤。
- 每修完一条，回报：改了哪些文件、对应清单编号、验收标准是否满足、还有哪些没验证。