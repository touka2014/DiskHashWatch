# DiskHashWatch

DiskHashWatch 是一款 Windows 桌面文件完整性工具。它为本地归档文件保存 SHA-256 基准，在复核时指出哪些文件发生了变化、已经缺失或无法读取。

[![Windows x64](https://img.shields.io/badge/Windows-x64-0078D4)](#快速开始) [![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](#开发与贡献) [![MIT 协议](https://img.shields.io/badge/license-MIT-28734B)](./LICENSE)

[English](./README.md) · [核心功能](#核心功能) · [快速开始](#快速开始) · [配置](#配置) · [已知局限](#已知局限) · [开发与贡献](#开发与贡献)

![异常文件页显示一项缺失和一项内容不符，选中记录可对照原始 SHA-256 和实测值。](./docs/images/issues-zh-CN.png)

*截图来自回归套件创建的临时归档。测试修改了一个文件，并移除了另一个文件。*

## 核心功能

- **保留首次基准。** 内容不符时同时显示原始和实测 SHA-256。只有用户确认接受新版本，并且程序重读文件核对成功，才会更新基准。
- **补查离线变动。** 支持的卷可以从上次保存的变更日志位置继续读取。日志断档后，程序盘点目录并安排复核。
- **完整重读文件。** 手动或每周复核都会读取已建档文件的内容，即使大小和修改时间相同。队列和轮次进度保存在 SQLite 中，重启后可以续跑。
- **按磁盘负载让行。** 每次读取一个文件，定期采样物理盘活动率，盘忙时让出读取时间。轮次报告分别列出已核对、异常和本轮未验证的文件。
- **从可信源核对副本。** 可以从源目录导出 SHA-256 清单，在目标目录导入。遇到摘要冲突时整次导入回滚。轮次和异常报告支持导出为 JSON Lines。

| 本地文件系统 | 怎样发现变化 |
| --- | --- |
| NTFS / ReFS | 目录通知配合已有且可读的 USN 日志，利用文件 ID 跟踪移动。日志不可用或已断档时盘点目录。 |
| exFAT / FAT32 | 目录通知配合定期盘点，比较文件名、大小和最后写入时间。即使这些信息未变，完整复核仍能发现内容差异。 |

## 快速开始

准备一台 **64 位 Windows 桌面电脑**，选择本机 NTFS、ReFS、exFAT 或 FAT32 卷上的目录。发布的单文件 EXE 自带 .NET 桌面运行时。从源码构建时需要 **.NET 10 SDK**。在项目根目录的 PowerShell 中运行以下命令。

```powershell
dotnet publish App/DiskHashWatch.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o ./artifacts/publish
```

首次体验可以创建一个临时样本，让 PowerShell 独立计算参考摘要，再启动程序。若已有发布好的 EXE，直接从其所在目录启动即可。

```powershell
$sample = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ("DiskHashWatch-demo-" + [guid]::NewGuid().ToString("N")))
$file = Join-Path $sample.FullName "example.txt"
[IO.File]::WriteAllText($file, "original contents")
Get-FileHash -LiteralPath $file -Algorithm SHA256
$sample.FullName
.\artifacts\publish\DiskHashWatch.exe
```

1. 打开**监控设置**，在**数据目录**中粘贴刚才输出的临时目录。首次启动时这里为空。
2. 为快速体验，把**文件稳定时间**和**磁盘空闲时间**都设为 **1 秒**，点**保存并启用**。磁盘空闲时，打开**文件记录**并选中 `example.txt`，即可与 PowerShell 的摘要对照。
3. 在同一个 PowerShell 窗口运行 `[IO.File]::WriteAllText($file, "updated contents")`。打开**异常文件**并选中该文件，可以看到原始摘要仍与第一次计算的结果一致，同时列出本次实测摘要。

已有监控任务时，可以运行[独立界面演示](./docs/configuration.zh-CN.md#独立界面演示)，用测试库体验上述结果。

## 配置

下表是新配置的默认值，可在「监控设置」中调整。

| 字段名 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `Root` | 本地路径 | 空 | 选择需要监控的目录或卷。 |
| `QuietSeconds` | 整数，秒 | 300 | 文件最后一次变动后等待多久才计算摘要。 |
| `IdleSeconds` | 整数，秒 | 120 | 物理盘连续低负载多久才开始读取。 |
| `BusyLimit` | 整数，百分比 | 20 | 活动率超过此值会重新累计空闲时间。 |
| `Weekly` | 布尔值 | `true` | 默认每周日当地时间 02:00 完整复核。 |

[详细配置、报告、备份与本机更新](./docs/configuration.zh-CN.md)

## 已知局限

> [!WARNING]
> 首次建档记录的是文件当时可读的内容。如果文件先前已经损坏，需要用可信源导出的清单核对。恢复损坏的文件需要另一份完好的副本。

> [!NOTE]
> 校验范围是支持的本地卷上普通文件的主数据流。网络共享、WSL 路径、备用数据流、重解析点和文件系统元数据不在范围内。手动复核同样遵守空闲条件，每完成一个文件才增加本轮已核对数量。

## 开发与贡献

从仓库的 **Code → HTTPS** 复制克隆地址，也可以直接进入解压后的源码目录。

```powershell
git clone (Read-Host "仓库克隆地址") DiskHashWatch
Set-Location DiskHashWatch
dotnet restore DiskHashWatch.sln
dotnet build DiskHashWatch.sln -c Release --no-restore -warnaserror
dotnet format analyzers DiskHashWatch.sln --no-restore --verify-no-changes --severity warn
dotnet run --project Checks/DiskHashWatch.Checks.csproj -c Release -- "$env:TEMP\DiskHashWatch-preview.png" --scale
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\tools\Test-LocalUpdate.ps1
```

Windows 回归套件使用临时目录和 SQLite 测试库，覆盖中断续跑、基准保护、大小写敏感目录、三语界面以及 550,381 条记录的规模测试。更新演练覆盖正常替换和故障回滚。提交改进时，请附上用样本文件复现问题的步骤、文件系统类型及实际运行过的检查。

## 许可协议

DiskHashWatch 源码采用 [MIT 协议](./LICENSE)。.NET 桌面运行时和第三方依赖沿用各自的许可协议。
