# 更新日志

本文件记录本项目所有值得关注的改动，格式遵循 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.0.0/)。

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
