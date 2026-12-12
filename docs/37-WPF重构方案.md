# 37 · WPF 重构方案与可行性验证

> 验证：2026-12-11 ｜ 结论：**可行，已用真机渲染出图**（非效果图）
> 现状：WinForms（`UI/` 约 7,300 行）+ 3 个功能页 + 7 个弹窗
> 本文：验证结论 / 架构方案 / 风险 / 分期计划

---

## 1. 技术验证结论（已跑通，不是推测）

| 验证项 | 方法 | 结果 |
|---|---|---|
| 工程能否编译 WPF | 新建 net48 老式 csproj，引用 `PresentationFramework / PresentationCore / WindowsBase / System.Xaml` | ✅ 一次通过 |
| 圆角 / 阴影 / 渐变 | `Border.CornerRadius` + `DropShadowEffect` + `LinearGradientBrush` | ✅ 正常 |
| 矢量图标 | `Path.Data` 几何，描边圆头 | ✅ 清晰无锯齿 |
| 中文排版 | `Microsoft YaHei UI` + ClearType | ✅ 正常 |
| 离屏渲染 | `RenderTargetBitmap` + `PngBitmapEncoder`，不显示窗口 | ✅ 1.5× DPI 出图 |
| 产物 | `prototype/WpfPreview/`（约 900 行，纯代码 WPF） | `main.png` / `narrow.png` |

**这条最关键**：WPF 渲染不依赖窗口，所以以后每一版界面我都能**先出图给你看，再动真代码**。

---

## 2. 为什么 WPF 更适合这个插件

| 能力 | WinForms（现在） | WPF |
|---|---|---|
| 圆角卡片 + 阴影 | 自绘 `OnPaint`，每加一个控件都要重写一遍 | 声明式，一个 `Border` 搞定 |
| 高 DPI | 4K 屏上文字发虚，要手算缩放 | 原生 DPI 无关 |
| 深色主题 | 颜色硬编码在各个控件里 | 换一份资源字典即可 |
| 动画 | 手写 Timer 逐帧 | `Storyboard`，可硬件加速 |
| 布局响应 | 手算 `Location/Size` | `Grid` 星号比例自动分配 |
| 界面与逻辑 | 事件里塞业务，页面 1,000+ 行 | 绑定 + ViewModel，可单测 |
| 图标 | 位图资源，放大发虚 | 矢量，任意缩放 |

---

## 3. 架构方案

### 3.1 目录（新老并存，可回退）

```
UI2/                        ← 新增，WPF
  App/
    Theme.xaml              颜色/字号/圆角/阴影 资源字典
    Controls.xaml           按钮/卡片/标签/表格 样式
    ShellWindow.xaml        窗口骨架（自绘标题栏 + WindowChrome）
  Views/
    ConfigOrganizerView.xaml
    FileOrganizerView.xaml
    UpdaterView.xaml
    Dialogs/*.xaml
  ViewModels/
    ConfigOrganizerViewModel.cs
    ...
  Interop/
    SwHost.cs               托管到 SW 的桥
UI/                         ← 保留，逐个下线
Core/ Tabs/*/Analysis       ← 不动（业务逻辑原样复用）
```

### 3.2 关键设计

1. **业务逻辑不重写**：`PartScanner`、`ConfigPlan`、`PropertyWriter`、`PartAuditor` 等纯逻辑原样调用；WPF 只做视图层。
2. **MVVM-lite**：ViewModel 暴露 `ObservableCollection` + `ICommand`，页面用 `DataTemplate` 渲染列表。表格不用 `DataGrid`（样式难改），用 `ItemsControl` + 自定义行模板，保证和预览一致。
3. **主题令牌**：预览里那套（黄 `#F5B301`、底 `#F4F6FA`、线 `#E6EBF2`、圆角 10/8、间距 12/8/4）全部进 `Theme.xaml`，一处改全局变。
4. **窗口**：`WindowChrome` 做无边框 + 圆角 + 自定义标题栏，`ResizeMode=CanResize` 保留缩放和吸附。

### 3.3 托管到 SolidWorks 的三种方式

| 方式 | 难度 | 优点 | 风险 |
|---|---|---|---|
| **独立 WPF 窗口** | 低 | 最稳，完全控制，动画/Dpi 都正常 | 不是任务窗格，要用户点按钮弹出（和现在一样） |
| 任务窗格 + `ElementHost` | 中 | 常驻右侧 | 需引 `WindowsFormsIntegration`；高 DPI 可能发虚；焦点/键盘事件偶发吞键 |
| 任务窗格 + `HwndSource` 直接嵌 HWND | 高 | 无 WinForms 中间层，DPI 最干净 | 需要自己处理消息循环和尺寸同步，调试成本高 |

**建议**：先做**独立 WPF 窗口**（和现在行为一致，风险最低），任务窗格作为第二阶段用 `ElementHost` 试；如果 DPI 有问题再上 `HwndSource`。

---

## 4. 风险清单（提前说清楚）

| # | 风险 | 影响 | 应对 |
|---|---|---|---|
| R1 | 任务窗格托管 WPF 在高 DPI 下发虚 | 中 | 先只做独立窗口；实测后再决定是否上 `HwndSource` |
| R2 | WPF 首次加载比 WinForms 慢（1–2 秒） | 中 | 插件加载时预热资源字典；窗口先显示骨架再填数据 |
| R3 | 线程模型 | 高 | WPF 有 Dispatcher，必须 STA。沿用现有「界面中转控件」思路，SW 回调统一 `Dispatcher.BeginInvoke` |
| R4 | 3 个页面 + 7 个弹窗要重写 | 高 | 分期，按页灰度切换，旧页保留可回退 |
| R5 | 打包/自动更新脚本要适配 | 低 | 产物仍是单个 DLL，脚本基本不动 |
| R6 | 团队/后续维护要会 XAML | 低 | 全部中文注释，和现在风格一致 |

---

## 4.5 P0 已完成（2026-12-11）

| 交付 | 位置 |
|---|---|
| 主题令牌（浅/深两套，键名一致） | `UI2/App/Theme.Light.xaml`、`Theme.Dark.xaml` |
| 控件样式（卡片/按钮/胶囊/文字） | `UI2/App/Controls.xaml` |
| 窗口骨架（自绘标题栏 + WindowChrome） | `UI2/ShellWindow.xaml` |
| 样板页 | `UI2/Views/ConfigOrganizerView.xaml` |
| 主题切换 | `UI2/ThemeManager.cs`（整份替换字典） |
| 离屏渲染器 | `UI2/Preview/UiPreview.cs` |

**已经接入真实插件工程**：`ConvenientToolbox.csproj` 已加 WPF 引用与 5 个 `Page` 项，
`ConvenientToolbox.dll` 编译通过（0 错误）。浅色 / 深色两版都由真实 XAML 渲染出图。

遇到的坑（已解决，记录备查）：
1. 老式 csproj 加 WPF 必须**手动**加 `System.Xaml / WindowsBase / PresentationCore / PresentationFramework` 四个引用；
2. XAML 里 `{StaticResource}` 在资源字典还没挂上时会在**解析期**抛 `XamlParseException`，
   必须改用 `{DynamicResource}`（本方案故意全用 DynamicResource，正是为了支持运行时换主题）；
3. 预览渲染器若为 AnyCPU 会被当成 32 位进程，加载 x64 插件 DLL 报 `BadImageFormatException`，必须指定 `PlatformTarget=x64`；
4. `ShellWindow` 不能在没有 HWND 时 `Measure/Arrange`，渲染时要把 `Content` 摘出来单独排版。

## 5. 分期计划

| 期 | 内容 | 验收 |
|---|---|---|
| **P0** 骨架 | `Theme.xaml` + `Controls.xaml` + `ShellWindow` + 一个空页面跑起来 | 窗口能开、圆角阴影正常、拖动缩放正常 |
| **P1** 样板页 | 配置整理（数据最多，最能暴露问题） | 功能与现有 WinForms 版**逐项等价** |
| **P2** 另两页 | 文件整理、插件更新 | 同上 |
| **P3** 弹窗 | 7 个（确认/报告/白名单/检查/更新…） | 同上 |
| **P4** 切换 | 功能注册表指向新视图，旧 `UI/` 下线 | 装插件后全流程回归 |
| **P5** 打磨 | 动画、深色主题、快捷键 | 观感达标 |

工作量估计：P0 约 600 行，P1 约 1,200 行，P2 共约 1,500 行，P3 共约 1,200 行。

---

## 6. 需要你拍板的三件事

1. **托管形态**：先只做独立窗口（稳），还是一开始就上任务窗格（好看但 DPI 有风险）？
2. **主题**：只要浅色，还是同时做深色（跟随 SolidWorks 深浅）？
3. **迁移方式**：一次全量重写完成再切，还是按页灰度（配好一页切一页，随时可回退）？

我的建议：**独立窗口 + 只做浅色（预留深色令牌但不做切换器）+ 按页灰度**。理由是先把风险压到最低、每页都能单独验收，深色等骨架稳了再加不过几十行。

内容由AI生成

---
AIGC:
  Label: "1"
  ContentProducer: 001191340100MA8QP9WJ5400000
  ProduceID: ac39db52-7386-4986-9669-7b6b4f78a47d:af74c9fe-ffe3-4027-a8ca-7aa5ba7ccf53
  ReservedCode1: ""
  ContentPropagator: 001191340100MA8QP9WJ5400000
  PropagateID: ac39db52-7386-4986-9669-7b6b4f78a47d:af74c9fe-ffe3-4027-a8ca-7aa5ba7ccf53
  ReservedCode2: ""
---
