# 设计决策 / 历史坑

本页汇总 MarukoBox 演进中踩过的关键坑与对应决策。编号用于在代码评审 / 提交中快速引用。多数已在 v1.10.x 修复。

## 编码器参数（Critical 类）

| ID | 现象 | 根因 | 对策 |
|----|------|------|------|
| **C1** | x264/x265 重编码 100% 失败 | 误写 x264 命令行名 `-keyint` / `-min-keyint`（ffmpeg 不认） | 改为 ffmpeg 参数 `-g` / `-keyint_min`（v1.10.1） |
| **C2** | AMF 报 `Error setting option rc to value vbr` | NVENC/AMF/QSV 共用 NVENC 私有参数（`-rc`/`-preset`） | 按 `EncoderType` 分家：NVENC 保留、AMF 用 `-rc cqp\|cbr\|vbr_peak`+`-quality`+`-usage transcoding`、QSV 用 VBV+`-preset` 映射（v1.10.1） |
| **C3** | 能力检测「假可用」 | 只读 `ffmpeg -encoders` 文本（jellyfin 便携版无条件编进全套，无显卡也列 true） | 对每种编码器**真编 5 帧到 null、退出码 0 才算可用**，探针尺寸须 ≥ 320×240（v1.10.1，见 GpuDetectionService） |
| **A1** | 音频输出里混进视频流（mp4→aac 带 h264、带封面 mp3→flac 带 png） | `BuildAudioArguments` 无 `-map`，ffmpeg 默认「每类流挑一条最佳」；音频页白名单含视频容器，属合法入口 | 统一追加 `-map 0:a:0` 只取主音轨：既杜绝视频流误带，又让无音轨输入明确失败。取舍：内嵌封面被丢弃（曾验证 `-map 0:v:0 -c:v copy -disposition:v attached_pic` 可保留封面，但真视频输入也会被塞入，放弃） |
| **A2** | 批量音频转码后文件数少于队列数 | 音频页 `StartAsync` 漏调 `OutputNaming.DedupeBatch`，不同目录的同名源在「原名」规则下生成同一路径，后一次 `-y` 覆盖前一次 | 仿视频页 N3：`assignedOutputs` HashSet + 逐个 `DedupeBatch`（大小写不敏感），本批次内追号 `_2`/`_3` |
| **A3** | 选「7.1 全景声」后 MP3/WMA/AC3/E-AC3/MP2 必然失败 | UI 声道选项固定 5 档，但实测 mp3/wma/mp2 只认 1/2 声道、ac3/eac3 到 5.1，其余 9 种才支持 7.1 | `AudioPreset.MaxChannelsFor` 集中维护上限（由真实 ffmpeg 实测得出）；ViewModel 派生 `AvailableChannels` 随编码器切换刷新，超限选择自动回退「自动」（参考视频页 `RaiseVisibility`）；不静默钳制，避免用户以为拿到了 7.1 |

## 硬件加速

| ID | 现象 | 根因 | 对策 |
|----|------|------|------|
| **N9 / CUDA** | AMF/QSV 配 `-hwaccel_output_format cuda` + `scale_cuda` 直接 exit 127 | CUDA 显存帧只 NVENC 能消费 | **CUDA 三件套仅限 NVENC**；纯解码侧 `-hwaccel cuda` 对 AMF 无害保留（v1.10.2） |
| **B1'** | `-gpu` 在非 NVENC 报错 | `-gpu` 仅 NVENC 认 | 参数构建时按类型条件追加 |

## 质量与配置

| ID | 现象 | 根因 | 对策 |
|----|------|------|------|
| **B1** | 质量四档（低/中/高/非常高）不生效 | 仅切了单侧控制 | 必须同步切 `RateControl=cqp` & `CpuMode=crf`（CRF 与 CQP 双路径落地，见 QualityPresets） |
| **M2** | 用户自定义 ffmpeg 路径被覆盖 | `ConfigService.Load()` 把解析结果回写 `config.FfmpegPath` | 新增 `[JsonIgnore] ResolvedFfmpegPath` 隔离，7 处 VM 与 4 处设置项改用解析值（v1.10.1） |
| **S-配置重置** | 保存设置静默重置 `AutoCheckUpdates` / `NavPaneExpandedWidth` | `SaveAsync` 用 `new AppConfig{…}` 只赋 9/11 字段 | 改为「载入 → 改字段 → 写穿」（v1.10.1） |

## 更新链路安全

| ID | 现象 / 要求 | 对策 |
|----|------------|------|
| **S1 / S2 / S5 / N8** | 下载投毒 / 完整性 | 下载落 `%LOCALAPPDATA%` 防 TOCTOU；版本号白名单正则；SHA-256 校验，缺失来源显式警告 |
| **S-TOCTOU** | 校验→解压间存在 TOCTOU 窗口 | 临时解压目录从 `%TEMP%` 挪到 `UpdatesDirectory`（同威胁模型，v1.10.2） |
| **S-HttpClient** | ffmpeg zip 被缓冲上限截断 | 元数据走 60s+10MB 专用 client；大文件下载保留无上限 client |
| **NVENC 驱动门槛** | 驱动过低静默失败 | 8.x 需 NVIDIA 驱动 ≥ 610，低于显式提示 |

## UI 与交互

| ID | 现象 | 根因 | 对策 |
|----|------|------|------|
| **N7** | unpackaged 下退出行为未定义 | `Application.Exit()` 在 unpackaged 行为不确定 | 统一用 `App.Shutdown()` |
| **0xc000027b** | 后台 ffmpeg 回调触发闪退 | 跨线程访问 UI | 所有回调经 `App.RunOnUiThread` 封送（见 architecture） |
| **S-并发** | 抽取页并发触发 | 缺 `IsBusy` 守卫 | 补齐守卫（其余页本有，v1.10.1） |
| **S-输出目录** | 目录不存在无兜底 | 部分页面缺回退 | 新增 `EnsureOutputDir` 回退源目录，Audio/Video/Subtitle 接入（v1.10.1） |
| **S-布局** | 设置页内容靠右留大片空白 | 根 `StackPanel` 只设 `MaxWidth` 未设 `HorizontalAlignment`，Stretch 被截断后落位靠右 | 去 `MaxWidth` 铺满视口；`AboutPage` 补 `HorizontalAlignment="Left"`（v1.10.3） |
| **S-格式化** | 时间 / 数值格式化问题 | 缺 `InvariantCulture`、单帧缺 `-y`、队列去重大小写敏感 | 补 `InvariantCulture`、单帧补 `-y`、去重改大小写不敏感（v1.10.1） |

## 系统通知（unpackaged）

| ID | 现象 | 根因 | 对策 |
|----|------|------|------|
| **N-Toast** | 通知永远不弹 | unpackaged 无包身份（AUMID），要求开始菜单存在一条指向当前 exe、且设置了 `System.AppUserModel.ID` 的快捷方式 | `NotificationService.Initialize()` 注册前经 `ShortcutHelper.EnsureShortcut()` 创建 / 修复该快捷方式（文件名刻意与 Inno 的「MarukoBox 2026.lnk」一致，避免重复入口）；`Package.appxmanifest` 的 Identity 在 unpackaged 运行时不生效，不可依赖 |
| **N-Toast-2** | 快捷方式已就绪，但 `Register()` 仍抛 `COMException: 无法遍历该路径，因为它包含不受信任的装入点`（0x800701C0） | WinAppSDK 的 `Register()` 内部枚举开始菜单/资源时会遍历到每个 Windows 用户都有的系统标准 junction `%LOCALAPPDATA%\Application Data`（指向 `%LOCALAPPDATA%` 自身），被判定为不受信任装入点而抛错。与安装路径无关（已用 `fsutil reparsepoint query` 确认 `D:\Programs\MarukoBox` 是真实目录，非装入点）。升级到 2.5.1 后仍偶发 | 不再把 0x800701C0 视为致命错误。与 self-contained unpackaged 下 `0x8007007E`（缺 `Microsoft.WindowsAppRuntime.Insights.Resource.dll`）类似，按 GitHub issue #6774 经验，`Show()` 通常仍可显示 Toast。因此捕获 0x800701C0/0x8007007E 后均把 `_degradedSendAllowed` 置为 true，允许 `IsAvailable` 为真并继续尝试发送通知（v1.10.5） |
| **N-Toast-3** | 显式重载 `Register(displayName, iconUri)` 抛 `文件名、目录名或卷标语法不正确`（0x8007007B） | 在 WinAppSDK 2.4.0 上，显式重载不接受 `file:///` 指向 `Assets\StoreLogo.png` 的 URI；该重载本身在此版本有兼容性问题 | 放弃显式重载，改用无参 `Register()` + WinAppSDK 2.5.1；AUMID 快捷方式继续保留作为应用身份兜底 |

**要点**：`ShortcutHelper` 移植自 Windows App SDK 官方 unpackaged 通知示例——经 `IShellLinkW` + `IPropertyStore` 把 `System.AppUserModel.ID`（键 `{9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3}`, pid 5）写入 `.lnk` 的 extra-data 块，再 `IPersistFile.Save`。该值在 `.lnk` 上走特殊存储，`IPropertyStore.GetValue` 读不到（返回 `VT_EMPTY`），但 Windows 通知子系统按 AUMID 查找快捷方式时能正确取到——验证应直接检查 `.lnk` 字节中是否落盘该字符串，而非 `GetValue`。

## 导航栏拖拽重排（v1.10.6）

| ID | 现象 / 要求 | 根因 / 决策 | 对策 |
| --- | --- | --- | --- |
| **N16** | 导航栏功能页顺序固定，用户无法按习惯调整 | 原 `MenuItems` 全静态写死在 XAML，顺序不可变；**NavigationView 的菜单区内部是 ItemsRepeater，没有内置重排与让位动画**——自绘拖拽（v1.10.6 前两版：先「幽灵卡跟随鼠标」、再「占槽实时换位」）都卡在同一处：换位无动画、跳格生硬，观感远不及 Edge | 改走**官方 drag-reorder**：整个侧栏（8 个功能页 + 设置/关于）统一放进 `NavigationView.PaneCustomContent` 的 `ListView`，启用 `CanDragItems` + `AllowDrop` + `CanReorderItems` 三件套，由系统提供「被拖项跟随鼠标」的拖动视觉、插入指示线与平滑让位动画——一次性解决「无动画 / 与鼠标脱节 / 长按迟钝」三项（改为按下即拖）。硬性前提：数据源必须 `ObservableCollection`（`List` 不会自动更新顺序）、`ItemsPanel` 必须实现 `IInsertionPanel`（默认面板满足，换自定义面板会显示禁止图标）。设置/关于标 `IsFixed=true`：`DragItemsStarting` 里 `Cancel` 禁拖，拖拽完成后 `NormalizeFixedItemsToEnd` 强制归位末尾。`NavItemTemplateSelector` 给固定项套带分组分隔线与徽标位的模板。徽标改为经 `NavItemModel` 的 `UpdateBadgeVisibility`/`RestartBadgeVisibility` 绑定（窗口加载前调用会暂存、构建后套用） |
| **N16-4** | 拖拽时「原地还留了一个」，拖动卡位移过去与残留卡片重叠 | ①**只替换容器 ControlTemplate 会丢失一切内置拖拽视觉**：WinUI 的 `ListViewItem` 由 `ListViewItemPresenter` 呈现，选中/悬停/**拖起视觉与让位动画**都在它内部；我们此前用自定义 `Grid`+`ContentPresenter` 复刻 `NavigationViewItem` 观感，等于把 presenter 换掉，于是源项呆在原地不动、邻居瞬移 → 双卡重叠。②`ListView` 内置重排本身也会把源项继续渲染在列表里（作被拖占位），与系统 drag visual 天然构成「两张卡」 | ①项容器改**轻量样式**（Lightweight styling）：只设 `MinHeight`/`Padding`/`Margin`/`CornerRadius`/对齐等 Setter，**绝不替换 ControlTemplate**——顺带发现 WinUI 3 默认 `ListViewItem` 自带左缘选中竖条（社区有「如何关掉它」的提问），观感本就与 `NavigationViewItem` 一致，自定义模板纯属多余。②`DragItemsStarting` 里把源容器 `Opacity=0` 隐藏（**不是 `Visibility=Collapsed`**：保留占位高度，空槽才能随插入位置移动，即「经过时让出空位」）；`DragItemsCompleted` 无条件恢复（含取消拖拽路径），并全量兜底复位一遍以防容器被虚拟化复用后留下永久透明项 |
| **N16-2** | 与根网格「窗格拖拽调宽」热区冲突 | 两者都吃指针事件 | Grip 在窗格内部、远离右缘 6px 热区；Grip `PointerPressed` 置 `e.Handled=true` 阻止冒泡到根网格，根网格只在 `IsNearPaneEdge` 时响应，互不抢占 |
| **N16-3** | 顺序需「保持习惯」门控 | 顺序属用户习惯，应随「保持习惯」开关 | 仅当 `AppConfig.RememberLastSession` 开启才在 `PersistNavOrder` 写 session；关闭时本次会话可调、退出不记，下次启动回落默认。设置/关于（`IsFixed=true`）固定不参与重排且不写入顺序。设置页「导航顺序自定义」卡片提供「恢复默认导航顺序」按钮（`ResetNavOrderCommand` → `MainWindow.ResetNavOrderToDefault`） |

## 系统通知（续）

| ID | 现象 | 根因 | 对策 |
|----|------|------|------|
| **N-Update** | 启动自动检查发现新版只点亮「设置」徽标，后台/最小化时看不到 | `RunStartupUpdateCheckAsync` 只改 UI 徽标，通知服务原本只有「任务完成」一种 | 复用 `NotificationService.ShowAsync` 加激活参数（`action=update`、`tag`）：发现新版时弹通知（受「系统通知」总开关 + `AutoCheckUpdates` 双重门控）；点击通知 → `MainWindow.OpenUpdateFromNotification()` 提到前台、选中「设置」项导航、执行 `SettingsViewModel.CheckUpdateCommand` 走既有「发现新版本」弹窗——不复制弹窗逻辑 |
| **N-Update-2** | 用户不立即升级时每次启动都弹同一版本通知 | 无节流 | `UpdateNotificationPolicy.Evaluate`：同一 tag 最多 3 次（大小写不敏感），换版本重新计数；状态存 `AppConfig.NotifiedUpdateTag` / `NotifiedUpdateCount`。**仅在通知结果为 `Submitted` 时才写回计数**，通道不可用/开关关闭不白耗配额。注意 `AppNotificationActivatedEventArgs.Arguments` 是 `IDictionary<string,string>`，不是字符串 |

## 更新链路（多架构 / CDN 重定向）

| ID | 现象 | 根因 | 对策 |
|----|------|------|------|
| **A4** | v1.11.0 从 1.10.8 更新时报「SHA-256 与发布的不一致」 | 首次双包同发，GitHub API 按名字排序返回（`-arm64.exe` 在前）；`GetLatestAppReleaseAsync` 取第一个 `MarukoBoxSetup*.exe` 就 break → x64 用户下载了 ARM64 包，而正文哈希是 x64 的。Gitee 顺序相反，故只 GitHub 源踩坑 | 新增 `SelectInstallerAssetIndex(names, arch)` 按 `RuntimeInformation.ProcessArchitecture` 选包。**续修（v1.12.0）**：首修让 ARM64 走 GitHub 资产 `digest`，但 Gitee 无 digest → 回退正文 x64 哈希仍失败；改为正文写两行哈希（`安装包 SHA-256:` + `ARM64 安装包 SHA-256:`，x64 行必须在前以兼容旧客户端的无锚定正则），`ExtractInstallerHash(body, arm64)` 行首锚定按架构各取一行，缺行才回退 digest / 显式确认 |
| **A5** | CN 源报「下载地址不在受信来源白名单内，已中止」 | Gitee 发行附件下载 302 到官方 CDN 子域（实测 `foruda.gitee.com`，用户侧 `fosdb.gitee.com`），白名单只列裸 `gitee.com` | 放宽到 `*.gitee.com` 官方子域；`gitee.com.attacker.net` 之类仍拒绝。C4 白名单/逐跳校验机制不变 |

## 用户级别

- **v1.12.0 移除「普通」（Default）档**：只保留「高级 / 专家」两档。枚举重编号 `Expert=0` / `Developer=1`，使 `default(UserLevel)` 自然落到最低档；老配置 `default` 经 `UserLevels.Parse` 平滑迁移到 Expert，`DisplayToCode("普通"/"默认")` 也回落 expert，避免老用户落到未定义枚举值。连根清理「普通」档专属逻辑：质量档四档（`QualityPresets` 模型 + VideoPage 面板 + SessionState 字段 + Harness B1 断言）、精简编码器分支、`UserLevelEqualsToVisibility` 转换器。`EncodeSettings` 默认值（cqp/crf/22）不受影响。
- **两档差异（当前权威清单）**：`UserLevelToVisibility` 用 `current >= required`，Expert=0 是最低档 → `ConverterParameter='Expert'` 恒为 Visible（死条件，已全部移除）。真正仅专家可见的只有 3 处：VideoPage 的 CPU 自定义 ffmpeg 参数（分隔线 + 输入框，XAML `ConverterParameter='Developer'`）、SettingsPage 的系统通知测试卡片（同）、SettingsViewModel 的 ffmpeg 版本强装列表（`UserLevel == Developer && 有版本`）。其余控件（码率控制 / CQP / Preset / Profile / Tune / 音轨字幕 / 声道采样率 / ffmpeg 路径 / 多 GPU 序号）两档均可见。改档位枚举或拆分粒度时须同步这 3 处。
- **防呆**：`UserLevelToVisibility` 注释明确「最低档参数恒真」陷阱；未来新增档位时重新审视哪些绑定会退化成死条件。

## 安全与脱敏

- **路径脱敏**：日志中路径统一替换为 `<path>`。
- **命令注入**：自定义参数拦截注入字符（`;` / `&` / `|` 等）。
- **不自动下载更新**：仅提示，符合既有安全立场（见 UpdateService）。

> 以上 ID 与 `release-notes-v1.10.3.md` 的 C1/C2/C3、CUDA 三件套、Harness 假绿等条目一一对应。

## 窗口背景材质（亚克力）

- **主题下拉 4 档**：跟随系统 / 浅色 / 深色 / 亚克力。按 Master 决定并入现有主题下拉（不另开独立设置项），选亚克力时明暗固定跟随系统，不提供「无背景」档。
- **云母档已移除**：云母（Mica）本就是 System/Light/Dark 三档一直使用的默认背景，单列一档在系统为深色时与「深色模式」视觉完全相同，无区分意义。移除后内部默认 Mica 保留（三档观感不变），旧配置值 `Mica` 由 `CodeToDisplay` 回落「跟随系统」。
- **明暗与材质正交**：`App.ApplyThemeFromConfig` 只在代码为 Light/Dark 时设 `RequestedTheme`；Acrylic 不是这两个代码，自然不设 → 明暗跟随 Windows。背景材质由 `MainWindow.ApplyBackdropFromConfig` 在窗口构造阶段设 `Window.SystemBackdrop`。
- **用 XAML SystemBackdrop、不用控制器**：依据微软官方《在 Windows 11 的桌面设备中应用云母或亚克力材料》，Windows App SDK 1.3+ 可直接给 `Window.SystemBackdrop` 赋 `MicaBackdrop` / `DesktopAcrylicBackdrop`，框架自动跟随系统明暗，无需 `MicaController` + `SystemBackdropConfiguration` + `DispatcherQueue` + `Activated/Closed/ThemeChanged` 四件套。本项目 SDK 2.5.1 满足。
- **XAML 硬编码移除**：`MainWindow.xaml` 原有的 `<Window.SystemBackdrop><MicaBackdrop/></Window.SystemBackdrop>` 已删除，改由代码按配置设置；默认/System/Light/Dark 仍是 Mica，保持原观感。低版本 Windows 材质不生效但不崩（try-catch 兜底）。
- **映射集中在 `Services.Themes`**（与 `UserLevels` 同模式）：`Options` / `DisplayToCode` / `CodeToDisplay` / `IsAcrylic`，ViewModel 与窗口不再各写一份。Harness `theme` 模式纯逻辑断言覆盖 4 档 + 未知值与旧 Mica 回落。

## 安装包变体（v1.12.0 自动更新兼容）

- **三包混排问题**：v1.12.0 起 Release 同时挂 x64 自包含 / ARM64 / 不自带 .NET 三包。老客户端（≤v1.11.1）的选包逻辑是 `MarukoBoxSetup` 前缀 + 第一个非 arm64；若新包沿用该前缀，x64 用户会被引导到无 .NET 包却拿 x64 哈希校验 → 失败。
- **变体注册表 `Services/InstallerVariants`**：数据驱动的三条记录（Id / 资产名前缀 / 是否 ARM64 / 正文哈希行锚 / 显示名）。无 .NET 版用独立前缀 `MarukoBoxFwSetup`，老客户端的前缀匹配天然看不见它。新增变体只加记录，不改选择代码。
- **安装变体标记**：构建时写 `installer-variant.txt` 到 payload（Inno 递归拷进 `{app}`），`UpdateService.GetLatestAppReleaseAsync` 从 `AppContext.BaseDirectory` 读它决定选包 + 取哈希行；标记缺失按进程架构回落（兼容老安装）。正文哈希行扩为三行，x64 行必须在前（旧客户端无锚定正则取第一处）。
- **【v1.13.0 待移除的旧设计】** 以下均标注 `LEGACY v1.13.0`，下版一次性清理：
  1. `InstallerVariants.LegacySelectAssetIndex`（仅回归用，证明老客户端不受影响）——连同 Harness 对应断言删除。
  2. x64 / arm64 两条变体记录的 `MarukoBoxSetup` 前缀——统一换成不含历史包袱的新前缀。
  3. `DetectCurrent` 的「标记文件缺失 → 按进程架构回落」——改为缺失即报错/显式确认，不再兼容老安装。
  4. `UpdateService.IsArm64AssetName` / `SelectInstallerAssetIndex` / `ExtractInstallerHash(body, arm64)` 三个旧签名——Harness 旧断言同步替换为新变体 API。
- **验证**：Harness `update-asset` 模式新增 16 项断言（GitHub/Gitee 两种资产排序 × 三变体精确选包 + 老客户端兼容 + 三行哈希提取 + 标记读取/回落），全 PASS。
