# 更新日志

本文件记录本项目所有值得关注的改动，格式遵循 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.0.0/)。

## [3.3.3] - 2026-12-13

### 稳定性、性能与架构全面治理

- **全面消除剩余 Win11 26H2 `gdiplus.dll` 路径裁切崩溃点与资源泄漏**：
  - 清除 `Theme`、`Controls`、`SpatialOverviewView`、`TrayMonitorFlyoutForm`、`HudLiquidGlass` 与 `HudReadout` 中剩余全部 `g.SetClip(GraphicsPath, CombineMode.Intersect)` 调用；
  - 加固自动更新覆盖脚本重试校验、下载真取消、单实例 Mutex 跨权限 DACL、动画调度异常防死锁、HICON/`Region`/传感器句柄释放以及 Win10 字体粗体样式保护。
- **原生 DirectX 11 / DirectComposition 引擎升级（`KoraLiquidGlassNative`）**：
  - 所有悬浮面板隐藏时自动释放 `IDXGIOutputDuplication` 并进入 `INFINITE` 事件休眠（后台 0% GPU/CPU 空转），全屏/UAC 抓屏受阻改为 `350ms` 退避；
  - 新增 `Klg_Shutdown()` 在进程退出时优雅停止并 `join` 渲染线程；完善设备丢失自愈与多显卡（核显 ↔ 独显）跨屏拖动热迁移；全部托管 P/Invoke 显式标注 `CallingConvention.Cdecl`。
- **低功耗与高频采样性能优化**：
  - 主窗口 `MesoSidebar`、`SpatialOverviewView`、`HardwarePowerView` 静置后自动停表（消除 165 Hz 常驻唤醒），`HardwarePowerView` 复用瓦片位图消除每秒 LOH 大对象分配；
  - 49 天专注热力图日缓存扩容至 `64` 并缓存历史区间、仅切页时播放入场动画；USB 字符串描述符加缓存避免每 3 秒唤醒外设；任务栏 K 图标按视觉状态键缓存跳过无效重绘；`CaptureCompatDetector` 改为非阻塞后台扫描；所有 WMI 查询补齐 2 秒超时。
- **一致性、遥测与架构精简**：
  - 接入 `AlertEngine` 回差防抖与严重告警 FIFO 并发排队；蓝牙低电告警改为优先取未充电设备并尊重离线标记；网速换算统一 `1024` 进制并优先调用 `GetIPStatistics()` 计入 IPv6 流量；
  - 退役已停用的 `TopNotchHubForm`（抽离 `LiquidMotionPrimitives.cs`），精简「桌面监控配置」弹窗并新增「录屏兼容模式」直接配置项；
  - 统一全部本地持久化目录至 `%LOCALAPPDATA%\Kora\`（首次启动幂等自动迁移旧版 `%LOCALAPPDATA%\PcActivityMonitor\` 数据并保留备份）；
  - 修复深色模式酸橙绿主按钮/徽章白字低对比度，统一时间轴暖色系与液态玻璃微调面板色板，并内嵌多分辨率 `assets/kora.ico` 资源。

## [3.3.2] - 2026-12-12

### 修复与增强

- **修复开启桌面监控后阻止 N 卡录屏（Issue #3）**：
  - 根因：DX11 液态玻璃宿主窗口设置的 `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` 会被 NVIDIA ShadowPlay / NVIDIA App 识别为受保护内容并自动拦截录屏；
  - 修复：新增 `CaptureCompatMode`（`Auto / AlwaysCompatible / ForceDx11Refraction`，默认 `Auto`）与 `CaptureCompatDetector`，实时检测 `NVIDIA Share` / `NVIDIA Overlay` / `nvsphelper64`，自动撤除 `WDA_EXCLUDEFROMCAPTURE` 并无缝回落至无反捕获半透明毛玻璃层，同时在「桌面监控」右键/下拉菜单提供「录屏兼容模式」一键开关。
- **修复「硬件与电源」页面重绘触发 `gdiplus.dll` 内存访问异常 `0xC0000005`（Issue #1）**：
  - 根因：Windows 11 26H2 的 `gdiplus.dll (10.0.26100.*)` 在对 `OnPaint` 的 `Graphics` 连续执行 `g.SetClip(GraphicsPath, CombineMode.Intersect)` + `g.Restore()` 后再调用 `g.Save()`（`GdipGetClip`）可能触发 `AccessViolationException`；
  - 修复：重构 `LatticeChrome.PaintCardSurface`、`DrawSurfaceSpotlightClipped` 与 `DrawBorderSpotlight`，改用 `ColorBlend` + 带 1px 透明边界的 `TextureBrush(WrapMode.Clamp)` 直接填充与绘制，完全消除卡片高光路径上的 `GraphicsPath` 裁剪与 `GdipGetClip` 调用，并增加坐标 `NaN/Infinity` 与空矩形防护。
- **全面增强 CPU 与硬盘温度多协议采集（Issue #2）**：
  - CPU 温度新增纯用户态免管理员 Windows 热区采样（`Win32_PerfFormattedData_Counters_ThermalZoneInformation`）与管理员 `MSAcpi_ThermalZoneTemperature` 回退；
  - 硬盘温度升级为 4 级多协议探测：扫描 `PhysicalDrive0..7` 的 `StorageDeviceTemperatureProperty`（提权优先 `GENERIC_READ`）+ **NVMe Health Info Log (Log Page `0x02`)** + Windows 原生 **`MSFT_StorageReliabilityCounter`** + 传统 SATA **`MSStorageDriver_ATAPISmartData` (SMART `0xC2/0xBE`)**；
  - 新增 **`LibreHardwareMonitor` / `OpenHardwareMonitor` WMI 自动桥接**，并补全 HWiNFO 共享内存的磁盘/NVMe 温度提取；
  - 「桌面监控配置 → 传感器源」页新增权限状态说明与一键「以管理员身份重启（`--elevated-restart` 平滑交接互斥锁）」按钮。

## [3.3.1] - 2026-12-12

### 修复

- **修复 Windows 10 (19045 / .NET Framework 4.8.0) 启动闪退（`System.TypeLoadException: UIAutomationTypes / IRawElementProviderSimple`）**：
  - 根因：Windows 11 (.NET Framework 4.8.1) 将 `IRawElementProviderSimple` 与 `ProviderOptions` 从 `UIAutomationProvider.dll` 迁移至 `UIAutomationTypes.dll`（在旧程序集留 `TypeForwardedTo`），直接针对本机 4.8.1 运行时编译会导致生成的 PE TypeRef 指向 `UIAutomationTypes`，在 Windows 10 默认 .NET 4.8.0 环境下初始化 `MesoSidebar` 时直接抛 `TypeLoadException`；
  - 修复：`build.ps1` 升级为优先采用 `.NET Framework v4.8`（及更低 4.x）标准 Reference Assemblies 配合 `/nostdlib+ /noconfig` 编译，将全部 `System.Windows.Automation.Provider.*` 绑定锁定在 `UIAutomationProvider`，同时兼容 Windows 10（.NET 4.5–4.8.0）与 Windows 11（.NET 4.8.1）；
  - 回归防护：新增 `tests/Test-Win10CompatMetadata.ps1`，直接解析编译产物 `build\Kora.exe` 的 ECMA-335 PE/CLI TypeRef 元数据表并强制校验 `UIAutomationProvider` 归属，杜绝复发。

## [3.3.0] - 2026-12-10

### 新增与视觉升级

- **Kora v2.4 设计系统全端融合（Warm Charcoal / Warm Stone × Acid Lime × Signal Orange）**：
  - 全量升级深浅主题色板（暖曜石 `#0F0E0C / #1B1A17` 与暖石白 `#F6F4EF / #FFFFFF`、酸橙绿 `#CDF23C / #5C7C00`、信号橙 `#FF6A2B / #E8540F`）与 `Bahnschrift` 等宽数字层级；
  - 主界面 Bento 卡片统一升级为 `16 DIP` 圆角并去除冗余角标十字线；侧边栏当前页升级为高对比反色胶囊；首页内存 KPI 新增 `10×4` 40 点矩阵，KPI 达到 Critical 严重阈值自动全卡信号橙高亮，Top 进程 #1 进度条采用酸橙绿高亮；
  - 49 天专注热力图升级为 5 级酸橙绿色阶；右键/下拉菜单升级为暖色圆角悬停胶囊、圆形酸橙绿勾选与信号橙退出高亮；严重预警弹窗重构为 `352×146 DIP` 全出血信号橙卡片（含右上 3 段去抖进度条）；
  - 液态玻璃悬浮岛同步适配暖色玻璃色板、横/竖态酸橙绿实时状态点、鼠标穿透虚线内描边提示及工具页实心酸橙绿激活按钮。
- **1:1 重制托盘实时监测面板（`TrayMonitorFlyoutForm`）+ 任务栏 `^` 左侧常显快捷图标（`TaskbarMonitorBar`）**：
  - 将原任务栏多指标文字条重构为紧贴 Windows 10/11 任务栏 `^` 左侧常显的紧凑 Kora 图标按钮（不被 Win11 折叠进溢出托盘，支持深浅任务栏悬停高亮、严重预警右上角信号橙提示点、暂停降饱和态、`Shift + 拖动` 微调位置及全屏自动隐藏）；
  - 左键点击任务栏快捷图标即在其正上方弹出 1:1 复刻版托盘实时监测面板（`30 DIP` 圆角玻璃高光描边、2×2 Bento 监测卡含 Critical 全卡信号橙与暖金折线、Top 3 进程占用与 4 枚等宽圆角底部操作卡：`暂停 / 唤醒 / Ctrl+Alt+L / 主窗口`）；
  - 任务栏快捷图标与悬浮岛鼠标穿透（`WS_EX_TRANSPARENT`）解耦，即使悬浮岛开启穿透模式，任务栏图标仍可随时点击唤出面板。
- **重构高精度莫比乌斯品牌图标（`assets/kora.ico`、`BrandAsset.cs`）**：
  - 基于 1024px 数学解析 SDF 超采样重构连续曲率暖曜石底座、上下穿插立体陶瓷象牙莫比乌斯无限带与嵌入式酸橙绿棱面核心，并针对 `16px / 24px` 小尺寸单独进行光学加粗与核心增强；
  - 打包为 7 档无损 PNG-in-ICO 多分辨率图标（`16 / 24 / 32 / 48 / 64 / 128 / 256px`），`BrandAsset.CreateAppIcon()` 优先提取原生多分辨率内嵌图标，全端统一于主窗口、任务栏、托盘、侧边栏、任务栏快捷图标与托盘监测面板。

## [3.2.0] - 2026-12-09

### 新增

- **液态玻璃悬浮岛三页合体 + 四边液化融框引擎（`MiniHudForm` × `KoraLiquidGlassNative`）**：
  - 统一保留原生 DirectX 11 + DirectComposition 真折射液态玻璃悬浮岛（自动迁移旧版独立顶边刘海配置），默认无感贴合屏幕边缘、双侧凹耳液桥自然融框；
  - **四边物理自适应变形与方向锁定展开**：拖入顶边 / 底边呈横向胶囊（`174×46 DIP`）并向下/向上展开；拖入左边 / 右边实时 160Hz 变形为竖向侧栏胶囊（`58×126 DIP`）并向右/向左居中展开，内置单向拉离棘轮彻底消除贴边抖动，并记忆贴边位置跨重启恢复；
  - **悬停弹簧展开 3 页一体化控制中心（滚轮 / 点击切页）**：
    - `遥测`：主指标 + `4×4` 点阵悬停回溯（虚线游标 + 历史时间与数值）+ 副指标 + 4 槽自定义短标签与字号缩放；
    - `电量`：蓝牙外设胶囊电量条与充电状态，点击直达主窗设备详情抽屉；
    - `工具`：暂停/继续监控、保持唤醒、贴边自动收纳切换、实时折痕进度条与 6 条翻页纯内存剪贴板一键复制；
  - 新增 **Argus 风格托盘实时监测面板（`TrayMonitorFlyoutForm`）**：左键单击系统托盘图标即可弹出 2×2 实时折线网格、Top 3 进程占用与快捷操作。
- **精细化外观、交互与数据自定义**：
  - 新增鼠标穿透（`WS_EX_TRANSPARENT`，全局快捷键 **`Ctrl+Alt+L`** 随时一键切换）、锁定位置防误拖、多显示器指定挂载、紧致/标准/宽松密度、玻璃透明度（60–100% 透传原生 `Klg_SetMaxOpacity`）、字号缩放（85–125%）、网速单位切换（自动 / MB/s / Mbps）、指标上下排序与自定义短标签；
  - 新增 `今日流量（NetDailyTotal）` 与 `磁盘读写速率（DiskTotalRate）` 指标；
  - 引入 Argus 风格 3 样本温度滑动平均滤波与可调退出回差（`TempHysteresisC` 默认 `3°C`、`PercentHysteresis` 默认 `4%`）。
- **全站视觉统一与 OpenMotion 微交互升级**：
  - 全量重做所有右键/下拉菜单（`KoraContextMenuStrip`）、更新公告弹窗（`UpdateDialogs`）与桌面监控配置弹窗（`DesktopMonitorConfigDialog`），采用深浅双主题原生 DWM 标题栏、统一现代扁平语言；
  - 首页 CPU 趋势卡升级为 `4×4` 点阵垂向衰减与虚线游标回溯；时间分布页新增「热力图」（`ActivityHeatmapControl`）49 天 7 周专注热力图与键盘巡航；首页外设连线升级为链路流速 + 热插拔高光。
- **自动化回归测试扩展至 8 组**：新增 `Test-TopNotchAndCustomization.ps1` 与 `Test-ActivityHeatmapAndHysteresis.ps1`。

### 修复

- 修复 Windows 11 开启任务栏自动隐藏后，打开悬浮岛无法唤起桌面任务栏的问题（改用紧凑动态 DComp 舞台 `ComputeCompactStageBounds`）；
- 修复开启自动隐藏任务栏时，最小化或关闭主窗口触发最大化普通窗口误判为全屏游戏导致悬浮岛消失的问题（`IsFullscreenActive` 增加 `WS_CAPTION` 判定 + 最小化重新置顶）。

## [3.1.0] - 2026-12-08

### 新增

- **蓝牙无线外设电量与充电状态监控（`BluetoothBatterySampler`）**：
  - 零驱动调用 Windows 原生 `SetupDi` 枚举 `BTHENUM / BTHLE / BTHLEDEVICE` 节点并按 `DEVPKEY_Device_ContainerId` 合并多服务子节点，读取 `DEVPKEY_Bluetooth_Battery` 与充电状态；
  - 首页空间拓扑外设卡片新增蓝牙电量百分比 + 迷你电池胶囊进度条（充电中/正常/≤20% 预警/≤10% 危急变色），同步展示于左侧边栏、右侧外设详情抽屉、任务栏监控条悬浮提示，并支持在悬浮岛/任务栏配置 `BT 蓝牙外设电量` 指标及低电量严重预警弹窗。
- **首页「核心硬件 × 外设拓扑」双核心升级**：
  - 顶部 4 格 KPI 升级为 `CPU 负载（频率/温度）`、`GPU 状态（负载/温度/功耗/显存）`、`内存占用`、`网络吞吐`，支持按阈值自动变色高亮；
  - 中央工作站摘要实时呈现 CPU 频率、GPU 温度与功耗、硬盘温度及本机电量；硬件与电源页同步新增 CPU 频率/温度/功耗、GPU 负载/温度/功耗/频率/显存/风扇、磁盘温度与主板风扇实时徽章。
- **零驱动硬件传感器引擎与阈值预警系统（`HardwareSensorSampler` / `MonitorMetricCatalog` / `AlertEngine`）**：
  - 纯用户态读取 CPU 实时频率（`CallNtPowerInformation` + PDH）、NVIDIA GPU 全量指标（动态加载 `nvml.dll`）、磁盘温度（`IOCTL_STORAGE_QUERY_PROPERTY`），并支持零驱动自动桥接 `HWiNFO` 共享内存（`Global\HWiNFO_SENS_SM2`）；
  - 统一指标预警策略（`%LOCALAPPDATA%\PcActivityMonitor\alerts.ini`），连续 3 次超严重阈值自动弹出可关闭/本次静音/永久关闭的严重预警卡片（内置 60s 冷却与充电免打扰）。
- **低侵入任务栏监控条与桌面监控指标自定义（`TaskbarMonitorBar` / `HudDisplayConfig` / `DesktopMonitorConfigDialog`）**：
  - 新增 Win10/Win11 任务栏托盘左侧紧凑监控条，自动跟随任务栏深浅主题，支持单/双行切换、`Shift + 拖动` 微调位置及全屏游戏/观影自动隐藏；
  - 顶栏新增「桌面监控」快捷按钮（左键切换、右键配置），支持自由定制悬浮岛与任务栏监控条展示的指标槽位与预警阈值。
- **内置自动更新与更新公告（`AutoUpdater` / `UpdateDialogs`）**：
  - 启动 4 秒后后台静默检查 GitHub Releases 最新版本，支持查看当前/新版更新公告、SHA-256 校验安全下载 ZIP 并自动替换重启；点击侧栏左下角版本号徽章可随时手动检查更新或回看更新公告。
- **自动化回归测试扩展**：新增 `Test-SensorsAndAlerts.ps1`、`Test-TaskbarBarLayout.ps1`、`Test-AutoUpdater.ps1` 与 `Test-BluetoothAndHomeUpgrade.ps1`，全套共 6 组自动化测试。

## [3.0.1] - 2026-12-08

### 修复

- **修复首页空间拓扑布局索引越界崩溃（`ArgumentOutOfRangeException`）**：修正 `SpatialOverviewView.ComputeLayoutPass` 在主板 USB 总端口数超过 8 个且已插入外设少于 7 个时，`maxDeviceCards` 未按 `_connectedPorts.Count` 截断导致首页首次刷新报错的问题，并补齐空集合与设备卡片槽位边界保护。
- **修复 Windows 10 静默启动失败并完善崩溃可观测性**：
  - 嵌入 Win32 应用清单（`assets/Kora.manifest`，声明 Windows 10/11 兼容性、`Common-Controls v6`、`asInvoker` 与 `PerMonitorV2`）以及 `[assembly: TargetFramework(".NETFramework,Version=v4.5")]`，避免 Windows 10 落入旧版兼容垫片及 `.NET 4.0` 异常退出模式；
  - 新增全局启动与运行时异常捕获，写入完整诊断日志（`%LOCALAPPDATA%\PcActivityMonitor\crash.log`，回退至 `%TEMP%\Kora_crash.log`）并弹出明确中文报错提示，彻底消除无声闪退；
  - 全面加固 Win10 启动链路：缺失/单字重字体安全回退（`Theme`）、应用图标回退（`BrandAsset`）、低版本 Win10 高精度计时器自动降级（`AnimationFrameClock`）、系统托盘受限自动降级（`MonitorWindow`）、`LocalApplicationData` 路径兜底、单实例 `Mutex` 权限兜底、`DateTimePicker` 日期回拨顺序修正、UIA `WM_GETOBJECT` 与原生液态玻璃 DLL 异常隔离。
- **新增回归测试**：新增 `tests/Test-SpatialOverviewLayout.ps1`，覆盖 72 组多端口数 × 多已连设备数 × 多窗口宽度布局实绘组合，以及清单、目标框架与字体安全校验。

## [3.0.0] - 2026-12-07

### 新增

- **原生 DirectX 11 + DirectComposition 液态玻璃引擎（`native/KoraLiquidGlass/`）**：
  - 基于 DXGI Output5 桌面复制、D3D11 着色器与 `DCompositionWaitForCompositorClock` 硬件合成器锁相（支持 160Hz+ 高刷与 HDR 桌面自适应）；
  - 实现 Snell 边缘折射、RGB 三通道色散、17-tap 高斯磨砂、2-slot 异步 GPU 亮度探针自动反色，以及静止且无脏矩形时的零 GPU 重绘优化；
  - 动态分合三视觉树架构（Split / Merged 3-Visual DComp）：日常独立紧凑交换链渲染，当迷你悬浮岛靠近伴生桌面 Dock 时原子切换至 `smin` 有机液态融合通道，共享屏幕空间水波纹与阻尼水滴弹簧；
  - 软降级构建与运行机制：无 MSVC 工具链或不支持硬件合成的环境自动回退至内置 CPU 玻璃渲染器。
- **高 DPI 原生预乘文本位图渲染（`NativeTextBitmap`）**：解决透明图层下 ClearType / 灰阶字形边缘灰晕问题，新增 `tests/Test-NativeTextBitmap.ps1` 覆盖 100% / 150% / 200% DPI 回归校验。
- **静默悬浮岛启动参数**：新增 `--background` / `--hud-only` 命令行选项，支持开机或快捷方式直接驻留后台并开启液态玻璃迷你悬浮岛。

### 修复

- 修复 `build_native.ps1` 在包含中文等非 ASCII 字符的工作目录路径下调用 `cl.exe` 编译失败及参数尾部反斜杠转义的问题。

## [2.0.0] - 2026-12-01

### 新增

- 品牌升级为 **Kora**，重构为 Meso 空间硬件总览与纯平面现代极简主工作台（支持浅色 / 深色双极性主题）；
- 新增 USB 拓扑取证诊断（USB 3.x 降速告警、2.4GHz 无线接收器同集线器干扰检测与历史连接记忆）；
- 新增时间分布与周报、项目归类评分、全局剪贴板顺序粘贴队列、定时保持唤醒与原生 Windows UIA3 无障碍支持。
