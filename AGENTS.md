# ExileKit 界面视觉一致性约束

改任何 XAML / 样式 / 主题前先读这份。目标是五套主题下看起来是同一个设计系统，而不是逐页拼出来的。

设计基调：克制的工具型桌面应用（Ant Design 气质）。主色跟随主题，默认靛蓝；信息密度优先，装饰从简。

## 1. 颜色：业务 XAML 只用语义画刷

- 一律 `{DynamicResource XxxBrush}`，**禁止在业务 XAML 里写 `#RRGGBB` 字面量**。主题切换靠 `Utils/ThemePalette.cs` 的 `Apply()` 整批替换画刷对象，写死颜色的地方换主题时不会跟着变。
- 新增语义色必须三处同步，缺一不可：
  1. `Styles/UiKit.xaml` 里加默认画刷（默认 = 靛蓝主题取值）；
  2. `Utils/ThemePalette.cs` 加 `K…` 常量 + `Palette` 字段；
  3. 五套主题（靛蓝 / 青碧 / 紫罗兰 / 石墨 / 流放）各给一个取值，并在 `Apply()` 里加 `Set` 调用。
- 已有的语义分组，别再自造：
  - 弹窗遮罩 → `ScrimBrush`（常规）/ `ScrimStrongBrush`（必须先确认才能继续的，如风险确认）；
  - 加载幕 → `VeilBrush` / `VeilHeavyBrush`；
  - 警示条 / 风险提示 → `WarnBgBrush` + `WarnStrokeBrush` + `WarnTextBrush`；
  - 正文 `TextMain`、说明 `SecondaryText`、弱化 `MutedText`、卡片 `CardBgBrush` + `CardStroke`、次级面 `SurfaceAltBrush`、输入 `Input*`、按钮 `Btn*`、链接 `Link*`。
- 对比度：`MutedText`（≈2.6:1）只允许用于时间戳、占位符这类"可读可不读"的文字；说明性文字一律用 `SecondaryText`（≈4.7:1）。
- 允许字面量的例外只有下面这些，不要扩大范围：
  - `Styles/UiKit.xaml` 里的画刷定义本身（那是默认主题的基色）；
  - 游戏语义色（如 `MainWindow.xaml` 里稀有度色点 `#E6E6E6` / `#8C008C` / `#F26699` / `#F28C1A` / `#3373F2`）——它们描述游戏内容，不属于 UI 主题；
  - `Views/RiskConfirmDialog.xaml` 的深色卡片（`#1E1F22` 等）——刻意保持与主题无关的深色风险确认。
  - 主按钮/强调徽标上的 `White`（AccentBrush 在五套主题里都够深，白字恒定可读）。
- 历史遗留色值：`Views/CoordinateDebugger/CoordinateDebugWindow.xaml`（刻意独立的浅色工具窗）与 `Views/BeastConfigDialog.xaml` 的 `SystemColors` 覆盖——这些是待收敛项，不要以此为由扩大例外清单。`Controls/NoticeDrawer.xaml` 的 `Mask` 已改用 `ScrimBrush`。

## 2. 字号：只有 11 / 12 / 13 / 16 四档

- 11 = 辅助/脚注/表格次要列；12 = 正文默认/表格内容/说明；13 = 强调正文与按钮；16 = 弹窗标题、关键数值。
- 唯一例外：风险确认弹窗标题 18。
- 不允许出现 10.5 / 11.5 / 12.5 / 13.5 / 15 这类"看着差不多"的中间值。发现就归到最近一档。
- 数值/统计类用 `FontWeight="SemiBold"`，不要靠加字号制造层级。

## 3. 按钮：一套样式，三档高度

- 只用 `AppPrimaryButton`（主操作）/ `AppWhiteButton`（次操作）/ `TextButton`（行内文字按钮）/ `IconButton`。
  `AppBlueButton`、`AppSplitLeftButton`、`AppSplitRightButton` 已定义但当前没有引用——需要蓝色次按钮或分裂按钮时直接用它们，**不要新造按钮样式**。
  `AppBlueSolidButton`、`AppSolidButtonTemplate` 已删除，不要再引用。
- 高度三档，**带底色的按钮必须显式写 `Height`**（`TextButton` 是行内文字按钮，不设高度）：
  - 28 = 卡片内/表格工具条的小按钮；
  - 30 = 工具栏、输入框同排的按钮（与输入框等高）；
  - 32 = 弹窗底部按钮、页面主操作（也是 `AppButton` 的默认值）。
- 弹窗底部按钮统一 `Height="32"`、`MinWidth`/`Width` 100，成对时 `Margin="0,0,8,0"`。
- 禁用态不自己写 `Opacity` 触发器，模板已带 0.45。
- 开关/单选/勾选同理，先用现成的：`ToggleSwitch`（开关）、`ChipRadio`（分段芯片）、`SegTab`（页签）、`CellTriCheck`（表格三态勾选）、`LabeledTriCheck`（带文字三态勾选）。自绘 CheckBox 模板只在现有组件确实覆盖不了时才做。

## 4. 弹窗：两种内边距，不要第三种

- 卡片：`Background="{DynamicResource CardBgBrush}" CornerRadius="12"`，`Effect="{StaticResource PopShadow}"`，外层 `Margin="20,0"`，`MaxWidth` + `HorizontalAlignment="Stretch"`（宽窗口固定居中，窄窗口自动收缩，不会被裁）。
- `Padding="20,16"`：大数据量弹窗（魔物表、技能屏蔽、价格、预览清单）。
- `Padding="24,20"`：小弹窗（结果提示、释放设置、写回进度、风险确认）。
- 遮罩层统一挂在根 `Grid` 的 `Background` 上，用 `ScrimBrush` / `ScrimStrongBrush`。
- 标题区、列表区、底部按钮区用 `Grid.RowDefinitions` 的 Auto / Auto / \* / Auto 四行结构，列表区可滚动、按钮区永远可见。

## 5. 图标：统一线性 Path

- 全部用 `<Path>` + `Stroke`（线宽 1.4、圆头圆角），**不再使用 Segoe MDL2 Assets 字体图标**。
- 卡片图标统一走 `CardIcon` + `CardIconPath`：
  `<ContentControl Style="{StaticResource CardIcon}"><Path Style="{StaticResource CardIconPath}" Width=".." Height=".." Data="..." /></ContentControl>`
- **Path 没有 `Foreground` 属性**。把图标包进 ControlTemplate 时，触发器要设 `Stroke`，写 `Foreground` 会在运行期静默失效。
- 图标坐标按 16×16 视口绘制，再靠 `Width`/`Height` + `Stretch="Uniform"` 缩放；同一处图标的线宽保持一致。
- 新图标优先复用现有 `Data`（价格标签、复制、滑杆、锁、缓存、主题）。

## 6. 布局稳定性：会显隐的东西一律 overlay

- 任何"有时出现、有时不出现"的元素（通知条、加载幕、展开的芯片行、悬浮滚动条）都不要占布局槽位，否则出现/消失时整页会跳。用 overlay 叠放，或给所在行留固定高度。
- 底部浮层（如通知条）出现时，滚动内容底部预留 `Margin="0,0,0,44"`，避免遮住最后一行。
- 滚动区统一 `Template="{StaticResource OverlayScrollViewerTemplate}"` + `VerticalScrollBarVisibility="Auto"`；不要用系统默认滚动条样式。
- 卡片内条件展开的芯片行用 `Height` + `Opacity` 的 `DoubleAnimation`（约 180ms、`CubicEase`），不要切 `GridLength`——`GridLength` 没有现成的 AnimationTimeline，手写插值容易出错。
- 需要在代码里同步显隐的行，用 `Tag` 记录目标状态，避免重复动画。

## 7. UiKit 资源声明顺序（StaticResource 按顺序解析）

`NoBarScrollViewerTemplate` → `OverlayScrollBar` → `OverlayScrollViewerTemplate` → `PopShadow` → `DataGridOverlayTemplate`

（按资源键顺序：`NoBarScrollViewerTemplate` → `OverlayScrollBar` → `OverlayScrollViewerTemplate` → `PopShadow` → `DataGridOverlayTemplate`；行号易腐，不要靠行号定位）新增模板时注意：被 `StaticResource` 引用的资源必须声明在引用之前。

## 8. 改 XAML 的硬性约束

- 事件处理器必须写在**该 XAML 的同类分部类**里（`MainWindow.xaml` → `MainWindow/*.cs`；`Views/Xxx.xaml` → `Views/Xxx.xaml.cs`）。
- UserControl 拆分后各自独立 namescope：跨文件的 `ElementName` 绑定会失效，`RelativeSource AncestorType=Window` 仍然可用。
- 视图只做"怎么呈现、浮层何时开合"，数据筛选/请求/写回交给宿主通过事件回调处理。

## 9. 验证

- 本机（macOS）只能静态校验：`xmllint --noout` 跑全部 XAML 确认良构，再 grep 检查字号档位、硬编码颜色、已删除样式键是否还有引用。
- 编译与界面验证在 Windows 上做（便携 dotnet + `build.bat`）。改动涉及图标造型、动画、滚动条时，必须实机看一眼再算完成。
