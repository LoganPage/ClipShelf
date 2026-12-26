# ClipShelf UI 布局与空间网格规范（Phase 1–3）

本文档定义 ClipShelf Windows 端的空间网格（4px 步长）、字号阶梯、对齐基准线，以及开发者实验板（`LabWindow`）的使用与清理规则。新增或修改 UI 时，应优先复用 `ClipShelf/DesignTokens.xaml` 中的命名资源，避免在 XAML 或 C# 中手写零散像素值。

---

## 1. 4px 空间网格（Spacing Scale）

所有新写或迁移后的内外边距（`Margin` / `Padding`）与元素间距均以 **4 DIP** 为基本步长：

| Token | 数值 (DIP) | 适用场景 |
| --- | --- | --- |
| `SpaceXS` | `4` | 紧凑控件间距（行内操作按钮间距、徽章内边距、小图标偏移） |
| `SpaceSM` | `8` | 区块内垂直节奏（搜索框与筛选栏间距、卡片间距、列表上下边距） |
| `SpaceMD` | `12` | 卡片内边距、行内左右内边距、工具栏与筛选栏间距 |
| `SpaceLG` | `16` | 页面左右外边距（Page Keyline）、区块大间距 |
| `SpaceXL` | `24` | 独立分区间隔 |

## 2. 控件高度阶梯（Control Heights）

| Token | 数值 (DIP) | 适用场景 |
| --- | --- | --- |
| `ControlHeightCompact` | `24` | 内联微按钮、徽章、清除搜索按钮 |
| `ControlHeightStandard` | `32` | 标准按钮、工具栏按钮、标题栏、下拉框 |
| `ControlHeightTall` | `36` | 搜索框、类型筛选条、设置开关行 |

## 3. 字号阶梯（Typography Scale）

收敛到整数档位，避免出现 `.5` 零碎字号：

| Token | 数值 (DIP) | 适用场景 |
| --- | --- | --- |
| `FontSizeBadge` | `11` | 多选角标、极紧凑标签 |
| `FontSizeCaption` | `12` | 辅助说明、时间戳、版本文字、右键菜单快捷键 |
| `FontSizeBody` | `13` | 常规正文、筛选按钮、输入框默认文字 |
| `FontSizeBodyStrong` | `14` | 列表主标题、搜索框输入文字 |
| `FontSizeSubtitle` | `16` | 空状态标题、区块标题 |
| `FontSizeTitle` | `18` | 设置页主标题 |

## 4. 主窗口与设置页纵轴对齐基准线（Keylines）

* **外边界线（16 DIP）**：标题栏图标左边缘、搜索框左边缘、筛选条左边缘、列表容器左边缘，以及右侧工具栏右边缘，统一对齐 `16 DIP`。
* **行内内容起点（28 DIP）**：外边界 `16 DIP` + 行内左内边距 `12 DIP`；在 `Grid4px` 方案下，搜索框内边距收敛为 `12,0,8,0`，搜索图标同步对齐 `28 DIP`。
* **右侧滚轮槽位**：列表卡片右侧保留统一 `12 DIP` 槽位，避免滚动条与行内删除按钮重叠。
* **设置页表单网格与最大宽度（Phase 3）**：
  * `SettingsPanel` 头部与内容区共同绑定 `SettingsContentMaxWidth`（`Grid4px` 为 `800 DIP`，`Compact4px` 为 `720 DIP`，大屏下自动居中不无限拉伸）。
  * 卡片内边距（`SettingsCardPadding`）、行间距（`SettingsRowMargin`）、标签字号（`SettingsLabelFontSize`）与右侧控件列宽（`SettingsControlColumnWidth`：`184 DIP` / `168 DIP`）全部通过 `DynamicResource` 统一驱动，可在实验板中实时热切换对照。
  * 全局控件（`ToolTip`、`SoftButton`、`ComboBox`、`TextBox`、`FluentMenuItem`、`Toast`）同步接入 `DesignTokens.xaml`（Phase 2）。

---

## 5. 开发者实验板（`LabWindow`）与 A/B 对照

### 如何打开
* **快捷键**：在主窗口按 `Ctrl + Shift + Alt + D` 呼出/关闭独立浮动实验板。
* **命令行**：启动时附加 `--lab` 参数（可选 `--layout=grid4px` 或 `--layout=compact`）。

### 当前提供的实时对照能力
1. **布局方案 A/B 热切换**（通过 `ThemeManager` 批量更新 `DynamicResource`，无需重启）：
   * `Default`：与当前已发布版本完全一致的像素基线（零回归）。
   * `Grid4px`：4px 空间网格实验版（行高 `72`、间距严格 4px 倍数、整数字号）。
   * `Compact4px`：4px 紧凑密度实验版（行高 `60`，适合高密度浏览）。
2. **对齐参考线叠加层（`LayoutGridOverlay`）**：
   * 可独立开关 `16px 外边距基准线` 与 `4px / 16px 像素网格`，绘制在主窗口最顶层且不拦截鼠标事件；关闭时完全折叠（零渲染开销）。
3. **运行时开关可视化**：
   * 实时切换主题覆盖（跟随设置 / 浅色 / 深色）、关闭 Mica 背景、滚轮手感预设、全局动效开关，并提供一键“重置全部”。
4. **测试数据填充**：
   * 可自定义数量批量生成文本、文件（真实临时文本/代码文件）与图片（真实缩略图 PNG），并支持一键“清除已填充”只移除本次生成的测试记录，不影响真实剪贴板历史。

### 实验生命周期规则（防止实验代码堆积）
* 每个新实验方案默认关闭，只通过 `RuntimeFeatureSwitches` 挂载在实验板中。
* 肉眼对照并跑完回归测试后：
  * **确认新版更好** → 将新版数值转正为 `Default`，删除旧分支。
  * **确认新版不理想** → 直接删除实验分支，保持主代码简洁。
