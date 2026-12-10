# 空间信号可视化

Windows 桌面工具，用来导入和回放单通道或多通道电压记录，并在二维热力图、三维图和波形中查看各测点的变化。当前版本为 **1.21.2**。

## 构建和运行

可从 [GitHub Releases](https://github.com/m1tsake/spatial-signal-visualizer/releases/tag/v1.21.2) 下载 Windows 便携包，解压后双击「空间信号可视化.exe」。

在 Windows 10 或 11 上打开 PowerShell，进入本目录后执行以下命令。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\src\build.ps1
```

脚本调用 Windows .NET Framework 的 C# 编译器，无需下载 NuGet 依赖。构建完成后，双击 `dist\空间信号可视化.exe`。程序启动时会加载 4 × 4、16 通道的模拟样例。

## 导入数据

- 支持 TXT、CSV、TSV。首列为时间（秒），后续列为电压（伏）。
- 自动排布可用 `X1Y1`、`X2Y1` 等列名指定位置。自定义模式可将一个或多个文件中的通道映射到网格，列数和行数各支持 1～64。
- 可先用 `examples` 下的模拟数据试用。[样例说明](examples/dummy数据/样例说明.txt)列出了不同网格、采样率和通道映射的文件。高采样压测样例 31～33 可在 Releases 下载。

[使用说明](docs/使用说明.md)涵盖回放、短脉冲留显、全屏、量程和热键。[版本记录](CHANGELOG.md)列出各版改动。

## 目录

| 路径 | 内容 |
| --- | --- |
| `src/` | C# WinForms 源码、图标和 PowerShell 构建脚本 |
| `examples/` | 内置单通道和 16 通道模拟记录，以及导入和通道映射样例 |
| `docs/` | 使用说明 |
| `dist/` | 本机构建生成的程序和第三方声明，由 Git 忽略 |
| `tests/` | 回放过程中折叠面板的重绘回归测试 |

## 许可证

本项目自有代码采用 [GNU General Public License v3.0 only](LICENSE)（`GPL-3.0-only`）。分发本项目或其衍生版本时，须按 GPLv3 的要求向接收者提供对应源码。

第三方色图沿用各自的许可证，详见[第三方色图许可](第三方色图许可.txt)。
