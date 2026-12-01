# 贡献指南

感谢你对 Kora (pc-activity-monitor) 的关注！本项目是一个 C# / .NET Framework 4.x 编写的 Windows 桌面应用，以下是参与贡献的基本流程。

## 环境要求

- Windows 10 / 11
- .NET Framework 4.x（项目使用系统内置的 `csc.exe` 编译，无需额外安装 SDK）
- PowerShell（用于运行构建脚本）

## 构建与运行

首次运行可直接双击 `Start.cmd` 自动编译并启动；修改源码后，使用以下命令重新构建：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

构建产物位于 `build\Kora.exe`，可直接运行，也可带命令行参数运行，例如：

```powershell
.\build\Kora.exe --tab 0 --theme light
```

## 提交前自查清单

- [ ] 代码可以通过 `build.ps1` 正常编译，无编译错误/警告（新增警告请评估是否必要）；
- [ ] 本机手动运行 `build\Kora.exe`，验证改动相关的页面/功能表现正常（项目目前没有自动化测试框架，{如新增单元测试框架请在 PR 中说明}）；
- [ ] 涉及本机文件读写（如 `%LOCALAPPDATA%\PcActivityMonitor\` 下的文件）的改动，确认不会破坏旧版本数据格式，或在 PR 中说明兼容性处理方式；
- [ ] UI 改动遵循现有的纯平面（Pure-Flat）极简设计风格，浅色/深色主题均需检查；
- [ ] 更新了相关的 README 说明（功能表、快捷键表或命令行参数表）。

## 代码规范

项目目前没有单独的代码规范文档，建议：

- 遵循现有代码的命名、缩进与组织风格；
- 新增模块尽量保持与现有"首页 / 硬件电源 / USB 拓扑 / 后台进程 / 剪贴板 / 活动记录"的分页结构一致；
- 涉及系统 API（如 USB 枚举、`WM_CLIPBOARDUPDATE`、`WM_DPICHANGED`）调用的代码，请添加注释说明用途与异常处理方式。

## 如何提 Issue / PR

1. 提 Issue 前请先搜索是否已有相同反馈；Bug 报告请使用仓库提供的 Issue 模板，并尽量附上 Windows 版本、操作步骤与导出的 JSON 诊断报告（`--export-json`）；
2. 提 PR 前请先 fork 仓库并基于 `main` 分支创建功能分支；
3. PR 描述请清楚说明改动内容、动机以及你本机的测试方式，并关联相关 Issue。
