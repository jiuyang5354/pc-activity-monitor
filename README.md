# Kora

一个面向 Windows 10 / 11 的轻量级桌面设备拓扑与实时监控工作台（原名 PcActivityMonitor）。主工作台采用 **Meso 空间硬件总览** 与 **纯平面现代极简设计系统**，桌面常驻层搭载 **原生 DirectX 11 + DirectComposition 液态玻璃引擎（Liquid Glass Mini HUD & Dock）**。零外部 NuGet 依赖，全部采样均在本机用户态完成，无需后台服务、账户登录或额外驱动。

## 下载与构建

### 方式一：免编译即开（推荐）

前往 [GitHub Releases](https://github.com/jiuyang5354/pc-activity-monitor/releases) 下载最新 `Kora-v3.3.3-win-x64.zip`，解压后双击 `Kora.exe` 即可运行：

- 保持 `Kora.exe`、`KoraLiquidGlassNative.dll` 与 `Shaders.hlsl` 位于同一目录，即可启用原生 GPU 实时桌面折射与液态融合动效；
- 若仅单独拷贝 `Kora.exe` 运行，程序会自动无缝回退至内置 CPU 渲染层，所有监控功能均可正常使用。

### 方式二：从源码一键构建

双击 `Start.cmd` 即可自动编译并启动，或通过 PowerShell 手动构建：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

- **主程序（必选，系统自带）**：直接调用 Windows 10 / 11 内置的 `.NET Framework 4.x` 编译器（`csc.exe`）生成 `build/Kora.exe`；
- **原生液态玻璃引擎（可选增强）**：若本机已安装 Visual Studio Build Tools（勾选「使用 C++ 的桌面开发」工作负载），`build.ps1` 会自动调用 `native/KoraLiquidGlass/build_native.ps1` 编译 `KoraLiquidGlassNative.dll` 并同步 `Shaders.hlsl`；未安装 C++ 工具链时自动跳过原生编译且不阻塞主程序生成。

运行自动化测试：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-NativeTextBitmap.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-SpatialOverviewLayout.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-SensorsAndAlerts.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-TaskbarBarLayout.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-AutoUpdater.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-BluetoothAndHomeUpgrade.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-TopNotchAndCustomization.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-ActivityHeatmapAndHysteresis.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-Win10CompatMetadata.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-Issues123Fixes.ps1
```

## 核心功能

| 模块 | 说明 |
| --- | --- |
| 桌面监控：3 页液态玻璃悬浮岛、任务栏常显快捷图标 & 托盘监测面板（v3.3） | 原生 DX11 160Hz **液态玻璃悬浮岛**默认贴边液化融框，支持上/下/左/右四边吸附（左右边自动变形为竖向侧栏胶囊并向内展开），悬停弹簧展开 **遥测（点阵回溯）/ 电量 / 工具（剪贴板+唤醒+收纳）** 3 页控制中心；同时在 Windows 任务栏 `^` 左侧常显 **Kora 快捷图标**（不被系统折叠、独立于穿透模式随时可点），左键正上方弹出 **暖曜石 × 酸橙绿 Bento 托盘实时监测面板**（2×2 指标与折线、Top 3 进程与 4 枚一键大按钮），支持全局 **`Ctrl+Alt+L`** 鼠标穿透、锁定位置、多显示器挂载、透明度/字号/网速单位调节与全屏自动隐藏。 |
| 首页（核心硬件 × 外设拓扑双核心） | 顶部 4 格硬件 KPI 实时监测 **CPU（频率/温度）**、**GPU（负载/温度/功耗/显存）**、**内存** 与 **网络吞吐**，超阈值自动变色；下方空间拓扑以本机工作站为中心同时汇聚 **USB 有线外设**（`Hub #N / 端口 M`、协商速率与 Type-C）与 **蓝牙无线外设**（零驱动读取原生电量胶囊与充电状态），并集成 CPU/磁盘曲线、环形仪表、活跃进程与最近活动，支持右侧详情抽屉。 |
| 零驱动硬件传感器与阈值预警 | 纯用户态读取 CPU 实时频率、NVIDIA GPU 温度/功耗/频率/显存/风扇（动态 `nvml.dll`）、磁盘温度与蓝牙外设电量，并支持自动零驱动桥接 `HWiNFO` 共享内存；自定义各指标预警/严重阈值，超预警自动变色（信号橙预警 / 严重卡片满铺），连续 3 次超严重阈值弹出可关闭/静音的预警卡片，并提供回差防抖避免阈值边缘抖动。 |
| 自动更新与更新公告 | 启动后台静默检查 GitHub Releases 新版本，支持查看完整更新公告、SHA-256 校验安全下载并自动解压替换重启；点击侧栏版本号徽章可随时回看更新公告或手动检查更新。 |
| 硬件与电源（This PC 视图） | 集中呈现电池健康度、充放电实时功率与自然语言电源状态解读、CPU/GPU/磁盘/风扇实时传感器徽章、全部分区与可移动存储卷容量（支持一键在资源管理器中打开）、已连接显示器分辨率与刷新率，以及物理网卡实时吞吐与运行时间。 |
| USB 拓扑与取证诊断 | 枚举 USB 集线器与端口状态，识别 USB 协议版本（`bcdUSB`）、制造商与真实产品名称（消歧通用 `USB Composite Device`），支持 Type-C 接口与伴生端口识别；自动检测 **USB 3.x 降速至 480M/12M** 与 **2.4GHz 无线接收器与 SuperSpeed (5G/10G+) 共用集线器干扰** 并给出中文排障建议；内置本地外设连接记忆（`%LOCALAPPDATA%\Kora\device_profiles.tsv`），在详情面板展示历史连接次数、累计在线时长与历史最高速率。 |
| 后台进程与实时遥测 | 实时采集整机 CPU、内存、物理磁盘读写吞吐、用户态 GPU 占用（可用时）与电池电量/充电状态；列出进程 CPU、工作集内存、I/O 读写速率、程序映像路径及 TCP / UDP 活跃端点，支持实时搜索、表头排序及详情面板一键「打开所在目录」。 |
| 剪贴板历史（纯内存隐私模式） | 通过原生 `WM_CLIPBOARDUPDATE` 监听文本复制事件，自动分类为链接 / 路径 / 代码 / 文本，支持按分类筛选、关键词搜索、暂停记录、重新复制、置顶与删除。所有内容仅驻留本地内存，不落盘，退出应用自动清空。 |
| 全局剪贴板与顺序粘贴 | 在目标应用中用全局快捷键打开面板，搜索并粘贴文本，也可把多条记录加入队列、调整顺序，然后在目标输入框中逐项粘贴。剪贴板内容及队列只保存在内存中。 |
| 活动记录与持久化 | 记录 USB 插入/拔出与进程启动/退出事件，通过分段筛选器按全部 / USB / 进程过滤，并自动持久化最近 500 条记录到 `%LOCALAPPDATA%\Kora\events.log`，重启应用后自动恢复。 |
| 时间分布、专注热力图与周报 | 选定日期回看前台应用、窗口标题与每小时活跃时长，支持项目归类评分、近七天汇总与 CSV 导出；新增 **近 49 天专注活动热力图（Activity Grid）**，支持悬停行列与 5 档图例联动高亮、方向键巡航、点击日期直达明细及连续专注天数统计。 |
| 定时保持唤醒 | 右键托盘图标，在「保持唤醒」中选择 30 分钟、1 小时或直到手动结束。期间保持系统与显示器唤醒，迷你悬浮岛可查看剩余时间。退出程序时结束。 |
| 纯平面主工作台设计系统 | 主窗口遵循零冗余装饰的纯平面现代极简风格：顶栏采用 `主机名 / 当前页面` 面包屑导航、`浅色 / 深色` 分段滑块切换器、带 `KBD` 键帽提示的操作按钮及窄屏自适应防重叠布局。 |
| 系统托盘与一键诊断导出 | 默认启用系统托盘图标（右键支持显示主窗口、显示/隐藏迷你悬浮岛、光学预设与微调、导出诊断报告、暂停/继续监控及退出）；支持顶部 `导出`、`Ctrl+E`、托盘菜单及无窗口命令行导出完整 UTF-8 JSON 诊断报告。 |
| 动态 DPI 与无障碍支持 | 原生响应 Per-Monitor V2 `WM_DPICHANGED`，跨不同缩放比例显示器拖动窗口时自动重算字体、控件与画布布局；内置 Windows UIA3 辅助功能树与完整键盘导航。 |

## 快捷键

| 快捷键 | 功能 |
| --- | --- |
| `Ctrl+1` / `Ctrl+2` / `Ctrl+3` / `Ctrl+4` / `Ctrl+5` / `Ctrl+6` | 切换至首页 / 硬件与电源 / USB 拓扑 / 后台进程 / 剪贴板 / 活动记录 |
| `Ctrl+7` | 打开时间分布、历史记录与近七天项目汇总 |
| `Ctrl+Alt+V` / `Ctrl+Alt+N` | 默认全局快捷键，分别打开剪贴板面板和粘贴下一条队列内容 |
| `Ctrl+,` | 在剪贴板页面修改全局快捷键，也可通过托盘的「剪贴板快捷键设置」打开 |
| `Ctrl+H` | 显示或隐藏迷你悬浮岛（Mini HUD） |
| `Ctrl+Alt+L` | 全局快捷键：一键切换悬浮岛鼠标穿透（`WS_EX_TRANSPARENT`） |
| `Ctrl+F` | 在剪贴板页聚焦剪贴板搜索框；在其他页面跳转到后台进程页并聚焦进程搜索框 |
| `Ctrl+E` | 导出 JSON 诊断报告 |
| `Ctrl+P` | 暂停或继续实时监控 |
| `F5` | 立即强制刷新系统、硬件与 USB 拓扑（采样中触发会自动排队执行） |
| `Esc` | 关闭首页右侧外设详情抽屉 |

## 命令行参数

```powershell
.\build\Kora.exe [选项]
```

| 参数 | 说明 |
| --- | --- |
| `--tab <0\|1\|2\|3\|4\|5\|6>` | 启动后直接打开指定页面（`0` 首页 / `1` 硬件与电源 / `2` USB 拓扑 / `3` 后台进程 / `4` 剪贴板 / `5` 活动记录 / `6` 时间分布） |
| `--size <宽x高>` | 指定初始窗口逻辑尺寸，例如 `--size 1320x820` |
| `--theme <light\|dark>` | 指定初始界面主题（默认 `light`） |
| `--select-device` | 首页加载完成后自动选中首个已连接外设并展开详情抽屉 |
| `--background` / `--hud-only` | 无主窗口静默启动，直接驻留后台并开启液态玻璃迷你悬浮岛 |
| `--no-tray` | 禁用系统托盘图标与告警气泡（适合自动化检查或静默运行） |
| `--export-json <路径>` | 不弹出窗口，快速采样两次（间隔约 350ms 以计算 CPU 增量）并将完整 UTF-8 JSON 诊断报告写入指定路径后退出 |
| `--version` / `-v` | 输出程序版本号并退出 |
| `--help` / `-h` | 显示命令行帮助并退出 |

## 仓库目录结构

- `src/` — Kora C# 主程序源码（WinForms + Native Win32 / UIA3 / P/Invoke 桥接层）
- `native/KoraLiquidGlass/` — 原生 C++17 / DirectX 11 / DirectComposition 液态玻璃与 `smin` 融合引擎（`KoraLiquidGlassNative.cpp`、`Shaders.hlsl`）
- `assets/` — 应用多尺寸图标与 Windows 清单资源（`kora.ico`、`Kora.manifest`）
- `tests/` — 自动化测试脚本（共 10 组，覆盖文本位图、首页布局、传感器与预警、任务栏锚定、自动更新、蓝牙与双核心、自定义配置与液态组件、专注热力图与回差防抖、Windows 10 元数据兼容性及专项回归）

## 采样与局限说明

- 时间分布从 Kora 运行时开始采样。连续 5 分钟没有输入后停止累计，暂停监控或跨过较长采样间隔也会切断时间段。小时图按活跃分钟统计；首次输入指本次记录覆盖时段内首次观测到的输入。
- 应用名称、窗口标题与起止时间按日期保存在本机 `%LOCALAPPDATA%\Kora\activity-days\yyyy-MM-dd.tsv`，持续保留。老版本 `%LOCALAPPDATA%\PcActivityMonitor\` 下的数据会在首次启动时自动幂等迁移至 `%LOCALAPPDATA%\Kora\`（原目录保留备份）。项目规则与可选的 0–100 分项目评分位于 `%LOCALAPPDATA%\Kora\project_rules.tsv`，专注评分按已评分项目的活跃时长加权。
- 进程、硬件电源与整机遥测约每 1.5 秒采样一次；USB 在收到系统 `WM_DEVICECHANGE` 硬件变动通知后经 250ms 防抖立即重扫，并定期轮询兜底。
- 两次采样间隔内瞬间完成又退出的短生命周期进程可能无法捕获。
- 进程 I/O 来自 Windows 进程 I/O 计数器，可能包含磁盘以外的设备与网络 I/O；物理磁盘吞吐、电池详细功耗与 GPU 占用在后台异步采样，若权限受限或系统计数器不可用，界面与导出报告均如实显示 `—` 或 `null`，不伪造 `0` 值。
- 剪贴板历史仅在应用运行期间保存在本机内存中，不写入磁盘；外设连接统计、活动记录及全部桌面监控/预警/自动更新/液态玻璃配置统一保存在 `%LOCALAPPDATA%\Kora\`。
- USB 端口号来自 Windows 集线器拓扑结构，机身物理接口顺序随主板与固件设计而异。
