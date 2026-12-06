# 全局表面明暗分层优化（导航层加深 + 边界阴影）

## Context

用户反馈「目录菜单与内容之间的明暗分界太弱、没有质感」。核查现状确认问题有数值证据：

- 侧栏底色 `Theme.SidebarBg` `#F0F2F5` 与内容区 `Theme.Background` `#F7F8FA` 只差 7/255，肉眼几乎分不出。
- 分隔线 `Theme.Separator` `#E5E8EE` 比侧栏底色还**亮**，侧栏内的分隔线、侧栏与内容的交界线都读不出来。
- 「分类」栏与「集合」栏共用同一个 `SidebarBg`，二级导航读起来是一整块灰。
- 内容区卡片只有 1px 浅描边，阴影仅悬停时出现，内容面没有浮起感。

目标：在不改布局、不改交互的前提下，把「导航层（暗）→ 内容层（亮）→ 卡片（最亮）」做成明确的三级明暗层级，并让导航与内容的边界有高度感。

已确认的方向：**加深导航层 + 边界阴影**；范围：**全局表面分层**（主窗口三栏 + 顶栏/底栏 + 设置页目录 + 弹窗/菜单核对），不改各控件交互与尺寸，不做卡片/行质感重做。

## 任务卡

```text
目标：导航层加深一档、两栏做出层级差、导航↔内容边界改为更强结构线 + 内侧短投影，全局表面统一到同一套明暗阶梯。
不做什么：不改布局与尺寸；不改交互与命中区；不重做卡片/列表行的阴影与选中态；不改弹窗/菜单/查看器的色值（只做回归核对）；不加配置项或主题开关。
允许改的文件：src/Theme.cs、src/Draw.cs、src/Controls/SidebarControl.cs、src/Controls/CollectionSidebar.cs、src/Controls/SettingsPage.cs、src/MainForm.cs、tools/RegressionTests.cs
验收命令：tools\verify-regressions.ps1；build.ps1 -OutputPath <临时路径>（程序退出后）
主要风险：导航面上前景色对比度；已有像素级断言需同步；集合栏显隐时边界状态同步；高 DPI 下 1px 线与投影宽度换算。
```

## 设计：新的明暗阶梯

| 表面 | 令牌 | 值 | 说明 |
| --- | --- | --- | --- |
| 一级导航（分类栏 / 设置页目录） | `SidebarBg`（改值） | `#F0F2F5` → `#E2E7ED` | 明显暗于内容区 |
| 二级导航（集合栏） | `SidebarSubBg`（新增） | `#EBEEF3` | 比一级亮一档、比内容暗一档 |
| 导航面内的分隔线 | `NavDivider`（新增） | `#CFD5DD` | 必须比导航底色**暗**（现状是更亮，所以看不见） |
| 导航↔内容边界线 | `NavEdge`（新增） | `#C3CAD4` | 全局最强结构线 |
| 导航面悬停 | `NavHover`（新增） | `#D9DEE6` | 比导航底色暗一档，两栏都可见 |
| 导航面选中 | `NavSelected`（新增） | `#D3E3FF` | 蓝调更浓，配 `AccentText` 文字/图标 |
| 导航面分段控件底 | `NavSegmentBg`（新增） | `#D5DAE2` | 激活段仍为白底 |
| 边界内侧投影 | `NavShadow`（新增） | `Color.FromArgb(26, 15, 23, 42)`，宽 `Dpi(10)`，由边界向内渐隐到 0 | 表达「内容面高于导航面」 |

保持不变：`Background` `#F7F8FA`、`TopBarBg`、`Card`、`StatusBarBg`、`Separator`、`ControlBorder`、`SearchBg` `#F0F2F5`、`SelectionBg`、`RowHover`、`SegmentBg`、`CardHover`。

阶梯（需写进断言）：`SidebarBg < SidebarSubBg < SearchBg < Background < TopBarBg < Card`。

对比度已核算（相对亮度）：`TextSecondary`/`AccentText` 在 `#E2E7ED` 上均 ≥ 4.8:1，`TextPrimary` ≈ 12.9:1，`IconColor` ≈ 7.2:1，满足小字号可读。

**关键约束**：`SelectionBg`/`RowHover`/`SegmentBg`/`CardHover`/`SearchBg` 被弹窗、查看器、面板等几十处引用，本轮**不改它们的值**；导航面改用上面新增的专用令牌，避免连带影响内容面与弹窗。

## 实施步骤

### 1. `src/Theme.cs`
- `SidebarBg` 改为 `#E2E7ED`；新增上表 7 个导航令牌（`static readonly Color`，与现有风格一致）。
- 更新顶部注释：写清「导航层（暗）→ 内容层 → 卡片」三级阶梯与新令牌用途。

### 2. `src/Draw.cs`：新增一个共用原语（避免 4 处各画各的）
```text
DrawRailEdge(Graphics g, Rectangle rail, int dpi, bool elevated)
```
- 在 `rail` 右缘内侧画 1px 线：`elevated ? Theme.NavEdge : Theme.NavDivider`。
- `elevated` 时再画 `Dpi(10)` 宽的水平渐变（`LinearGradientBrush`，右侧 `NavShadow` → 左侧透明），线与渐变都按 `DpiHelper.Scale` 换算。
- 画刷用 `using` 释放；投影条只在导航控件重绘时画一次，频率低，不需要缓存。

### 3. `src/Controls/SidebarControl.cs`
- 分段控件：底 `SegmentBg` → `NavSegmentBg`；非激活段悬停 `CardHover` → `NavHover`；激活段保持白底。
- 条目：选中 `SelectionBg` → `NavSelected`；悬停 `RowHover` → `NavHover`。
- 折叠按钮、底部「新建分类」悬停 `CardHover` → `NavHover`。
- 表头下缘线、底部按钮栏上缘线、条目分隔线 `Separator` → `NavDivider`。
- 新增 `public bool SubRailVisible { get; set; }`（默认 false）：由 MainForm 同步集合栏显隐。
- 在 OnPaint 背景之后、条目之前调用 `Draw.DrawRailEdge(g, ClientRectangle, dpi, elevated: !SubRailVisible)`；收起态（`collapsed`）路径同样要画。

### 4. `src/Controls/CollectionSidebar.cs`
- `BackColor` 与 `OnPaint` 的 `g.Clear(Theme.SidebarBg)` → `Theme.SidebarSubBg`。
- 预创建画刷 `activeBrush`/`hoverBrush` 改为 `NavSelected`/`NavHover`（Dispose 路径不变）；折叠按钮与底部按钮悬停 `CardHover` → `NavHover`。
- 表头下缘线、底部按钮栏上缘线 `Separator` → `NavDivider`。
- 右缘结构线改由 `Draw.DrawRailEdge(g, ClientRectangle, dpi, elevated: true)` 绘制（替换现有 `ClientSize.Width - 1` 那条 `Separator`），在条目绘制之前。

### 5. `src/Controls/SettingsPage.cs`
- `PaintNav`：目录底色仍用 `SidebarBg`（值已加深）；选中项 `SelectionBg` → `NavSelected`；悬停 `RowHover` → `NavHover`；按下 `SegmentBg` → `NavSegmentBg`。
- 右缘线改由 `Draw.DrawRailEdge(g, new Rectangle(0, 0, navW, Height), dpi, elevated: true)` 绘制。

### 6. `src/MainForm.cs`
- `OnPaintBackground`：删除侧栏右缘那条 `Separator`（改由 `SidebarControl` 自己画，避免同一处出现两条线）；侧栏底色矩形与顶栏下缘线保持不变。
- 设置页分支（标题行内的目录列）：`Separator` → `NavEdge`，并调用同一个 `DrawRailEdge` 画标题行高度的边界，保证与下方设置页目录连成一条。
- `LayoutControls()` 与 `SetCollectionSidebarVisible()` 中同步 `sidebar.SubRailVisible = collectionSidebarShown`（集合栏可见时两栏之间只画 `NavDivider`，集合栏隐藏时主侧栏右缘直接对内容区画 `NavEdge` + 投影）。
- 实现时确认：侧栏被隐藏（`SetMainContentVisible(false)`）时不会留下没有边界线的导航底色矩形；若存在这种状态，在 MainForm 保留一条 `NavEdge` 兜底线。

### 7. `tools/RegressionTests.cs`（同步既有断言 + 补回归用例）
`VisualSurfaceHierarchy()`（约 L11191）需更新：
- L11197 `SearchBg == SidebarBg` 改为阶梯断言：`SidebarBg < SidebarSubBg < SearchBg < Background`（本轮有意让导航层比空闲输入框更深一档，属行为变更，需在交付说明中写明）。
- L11215-11216 侧栏分段像素断言 `SegmentBg`/`CardHover` → `NavSegmentBg`/`NavHover`。
- 新增：`Luminance(NavDivider) < Luminance(SidebarBg)`、`Luminance(NavEdge) < Luminance(NavDivider)`；`Contrast(TextSecondary, SidebarBg) >= 4.5`、`Contrast(AccentText, SidebarBg) >= 4.5`。
- 新增边界回归：侧栏右缘内侧 `Dpi(10)` 内像素比导航底色更暗、远离右缘的像素等于导航底色；`SubRailVisible = true` 时只画线不画投影。
- 现有设置页断言（约 L3146-3153：目录底色在 x=4 处等于 `Theme.SidebarBg`、内容行悬停等于 `Theme.CardHover`）应保持通过——投影只画在目录右缘，不影响 x=4。

## 验证

1. `tools\verify-regressions.ps1`（任何代码改动必跑）——退出码必须为 0；重点看上面更新/新增的表面层级与边界用例。
2. `build.ps1 -OutputPath <临时路径>`（程序退出后再构建）——确认发布构建通过。
3. 目视验收（需实际运行）：主窗口三栏在 100% / 125% / 150% 缩放下的分界与投影；集合栏显示/隐藏两种状态下边界是否正确；侧栏收起态；设置页目录与内容的分界；选中/悬停/分段控件在加深后的导航面上是否清晰。
4. 未运行项需明确说明：`tools\verify-viewers.ps1`、`verify-import.ps1`、`verify-database-ingestion.ps1` 与本次纯配色改动无关（本轮不触碰查看器、导入、数据库），计划不跑。

## 回滚

改动仅涉及颜色令牌、3 个导航控件的绘制与 1 个测试文件，不涉及数据、配置、数据库与布局。回滚 = 还原上述 7 个文件（`git checkout -- <文件>`），无残留状态。
