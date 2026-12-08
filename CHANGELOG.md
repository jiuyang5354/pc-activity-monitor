# 更新日志

本文件记录本项目所有值得关注的改动，格式遵循 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.0.0/)。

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
