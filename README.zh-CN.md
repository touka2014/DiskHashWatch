<div align="center">

# DiskHashWatch

**面向 Windows 本地归档的后台 SHA-256 文件完整性与静默损坏监控工具。**

DiskHashWatch 定期重读本地 NTFS、ReFS、exFAT 和 FAT32 归档盘上的文件，逐一比对已保存的 SHA-256。磁盘繁忙时，程序会暂停读取。

[![Windows x64](https://img.shields.io/badge/Windows-x64-0078D4?style=flat-square)](#快速开始)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square)](#从源码构建与验证)
[![源码版本](https://img.shields.io/badge/source-v2.0.0-16A34A?style=flat-square)](./docs/v2.0.0.zh-CN.md)
[![Windows CI](https://github.com/touka2014/DiskHashWatch/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/touka2014/DiskHashWatch/actions/workflows/ci.yml)
[![界面与主题](https://img.shields.io/badge/UI-Fluent%20浅%2F深色%20%7C%20中文%20%2F%20EN%20%2F%20日本語-2B6CB0?style=flat-square)](#快速开始)
[![MIT 协议](https://img.shields.io/badge/license-MIT-28734B?style=flat-square)](./LICENSE)

[English](./README.md) · [为什么做这个工具](#为什么做这个工具) · [工作原理](#工作原理) · [快速开始](#快速开始) · [详细配置](./docs/configuration.zh-CN.md) · [已知局限](#适用范围与已知局限) · [开发与构建](#从源码构建与验证)

</div>

---

**[下载最新正式版](https://github.com/touka2014/DiskHashWatch/releases/latest)** · [v2.0.0 — Silent Sentinel 更新内容](./docs/v2.0.0.zh-CN.md) · [从 v1.0.0 升级](./docs/v2.0.0.zh-CN.md#升级步骤)

![校验报告中的示例 PDF 大小未变，基准与实测 SHA-256 却不同](./docs/images/issues-zh-CN.png)

新配置默认使用**标准模式**，移动和删除文件不会触发提醒，误删也不例外。从 v1.0.0 升级的旧配置沿用**严格模式**，可在「文件变动」中查看缺失路径。两种模式可在「校验」菜单中切换。

---

## 为什么做这个工具？

普通 Windows 文件系统（NTFS、exFAT、FAT32）默认不提供类似 ZFS / Btrfs 的定期数据巡检（Scrubbing）。当机械硬盘老化出现弱扇区，或者大文件拷贝发生静默错位时，文件大小和修改时间可能完全不变——等你察觉时，历史备份往往早已被损坏版本覆盖。

**DiskHashWatch** 把低干扰的后台完整性校验做成了一个轻量原生 Windows 桌面程序：

- **可信基准绝不静默覆盖**：文件首次稳定后记录的 SHA-256 会被严格保护。发生内容不符时，原始值与实测值并列展示并支持一键复制；只有经你明确确认，且程序再次重读文件确认内容一致后，才会更新基准。
- **批量审阅内容变化**。比对摘要，查看日志是否只在末尾追加了内容，勾选认可的文件并一次确认。程序会逐个重读，只有与所选版本一致时才会更新基准。
- **保留缺失文件的原始摘要**。文件返回原路径后，标准和严格模式都会按原 SHA-256 复核。
- **检测静默损坏**。每周定期复核与手动复核都会完整重算所有启用核对的文件的 SHA-256，即使文件大小和修改时间未变，也能发现内容变化。
- **专为大容量机械硬盘优化**：同一时刻只顺序读取一个文件，按 1 MiB 对齐发起无缓存读取（`FILE_FLAG_NO_BUFFERING`）并请求低 I/O 优先级；实时采样物理盘活动率与队列深度，盘忙立即让行。
- **不怕重启、暂停或拔盘**：基准、待办队列、路径变更历史和长达数小时的复核进度均保存在事务安全的 SQLite WAL 数据库中；本机卷按卷 GUID 绑定，原盘离线后自动等待重连。
- **精准跟踪改名、移动与原子保存**：结合目录通知、文件 ID 与改名溯源机制，处理编辑器临时文件替换、在线改名及目录迁移，不丢失原始基准。
- **支持可信源清单跨盘核对**：可从可信源盘导出标准 UTF-8 `sha256sum` 清单，在目标备份盘以事务方式导入（遇到任何摘要冲突或越界路径整次自动回滚），验证首次回拷是否正确。
- **Windows 原生界面**。在「校验概览」查看最近结果、已核对数和下次计划。提供六组菜单、紧凑列表和随窗口宽度调整的详情区。WPF Fluent 支持跟随系统、浅色和深色，界面语言可即时切换为简体中文、英语或日语。

---

## 工作原理

### 校验流水线

```mermaid
flowchart TD
    A["文件变动事件 / 目录盘点 / 每周复核计划"] --> B["文件稳定窗口<br/>最后写入静默 ≥ T_quiet（默认 300 秒）"]
    B --> C["物理盘空闲门控<br/>活动率 ≤ B_max（20%）持续 ≥ T_idle（120 秒）且队列 ≤ 1"]
    C --> D["顺序 1 MiB 无缓存 SHA-256 读取<br/>FILE_FLAG_NO_BUFFERING + 低 I/O 优先级"]
    D --> E{"SQLite WAL 中<br/>是否已存在基准 H₀？"}

    E -- "否（首次发现）" --> F["写入不可自动覆盖的基准 H₀"]
    E -- "是" --> G{"比对实测值 H_obs 与 H₀"}

    G -- "H_obs == H₀" --> H["校验通过<br/>更新最近检查时间"]
    G -- "H_obs != H₀" --> I["内容不符<br/>保留 H₀ 与 H_obs · 须人工确认并重读后才更新"]
    A -. "目标路径缺失" .-> J["保留原基准<br/>标准模式静默 · 严格模式列入文件变动"]

    style F stroke:#2da44e,stroke-width:2px
    style H stroke:#2da44e,stroke-width:2px
    style I stroke:#cf222e,stroke-width:2px
    style J stroke:#bf8700,stroke-width:2px
```

### 调度门控与完整性判定规则

待校验文件 $F$ 仅在同时满足**文件稳定窗口**与所在物理盘的**连续空闲条件**时才会进入读取阶段：

$$t_{\text{now}} - t_{\text{write}}(F) \ge T_{\text{quiet}} \;\;\land\;\; \forall \tau \in [t_{\text{now}} - T_{\text{idle}},\, t_{\text{now}}]: \quad \text{DiskBusy}(\tau) \le B_{\max} \;\land\; \text{QueueDepth}(\tau) \le 1$$

进入读取后，程序绕过系统缓存计算 $H_{\text{obs}} = \text{SHA-256}_{\text{unbuffered}}(F)$，并按如下规则与已存不可变基准 $H_0$ 判定状态：

$$\text{State}(F) = \begin{cases} \text{建档}\,(H_0 \leftarrow H_{\text{obs}}), & F \text{ 尚无基准记录} \\ \text{校验通过}, & H_{\text{obs}} = H_0 \\ \text{内容不符}\,(H_0,\, H_{\text{obs}}), & H_{\text{obs}} \ne H_0 \end{cases}$$

### 各文件系统支持方式

| 本机文件系统 | 变动跟踪机制 | 说明 |
| --- | --- | --- |
| **NTFS / ReFS** | 在线目录通知 + 已有且可读的 **USN 变更日志**；结合文件 ID 跟踪移动与目录替换。 | 在 Windows 上读取卷的 USN 日志通常需要**管理员权限**；普通权限运行（或日志不可用/断档）时，程序会自动平滑回退到目录通知 + 目录盘点。ReFS 使用扩展目录枚举批量获取 128 位文件 ID。 |
| **exFAT / FAT32** | 在线目录通知 + 定期目录盘点（比对相对路径、大小和最后写入时间）。 | 离线发生的“同大小且保持修改时间”的内容变更，会在下次完整复核重读时被检出。 |

---

## 快速开始

2.0 面向 **Windows 10 和 Windows 11 x64**，以 Windows 11 为主要验证平台。已停止支持 Windows 7、8 和 8.1。使用以下说明前请核对下载页的版本号。

### 下载预编译版本

1. 前往 [**GitHub Releases**](../../releases) 下载 `DiskHashWatch.exe`（Windows x64 独立单文件版，内置 .NET 运行时，免安装）及对应的 `SHA256SUMS.txt`。
2. 建议在 PowerShell 中先核对下载文件的哈希：
   ```powershell
   Get-FileHash .\DiskHashWatch.exe -Algorithm SHA256
   ```
3. 将 `DiskHashWatch.exe` 放到固定目录（例如 `%LOCALAPPDATA%\Programs\DiskHashWatch\`），双击即可运行。支持简体中文、English、日本語以及浅色/深色主题实时切换，关闭主窗口后自动驻留系统托盘。

> [!NOTE]
> 社区开源版本发布的独立 EXE 未购买商业代码签名，首次运行时 Windows Defender SmartScreen 可能会弹出未知发布者提示。你可以对照 Release 附带的 SHA-256 摘要校验，或直接按下方步骤从源码自行编译。

### 用临时目录体验校验

首次使用时，可在 PowerShell 中创建一个示例文件。如果已有正在监控的目录，请用[独立界面演示](./docs/configuration.zh-CN.md#独立界面演示)，保留当前配置。

```powershell
# 创建一个临时测试目录，并用 PowerShell 独立计算参考 SHA-256
$sample = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ("DiskHashWatch-demo-" + [guid]::NewGuid().ToString("N")))
$file = Join-Path $sample.FullName "example.txt"
[IO.File]::WriteAllText($file, "original contents")
Get-FileHash -LiteralPath $file -Algorithm SHA256
$sample.FullName
```

1. 启动 `DiskHashWatch.exe`。新配置默认使用简体中文，语言可在「视图 → 外观与语言」中切换。
2. 在「设置 → 监控范围」中，将输出的临时目录粘贴到「数据目录」。切到「读取与负载」，把「文件稳定时间」和「磁盘空闲时间」都临时设为 `1` 秒，点击「保存并启用」。
3. 等待「文件记录」中的 `example.txt` 完成建档，核对基准 SHA-256 与 PowerShell 输出是否一致。
4. 在同一个 PowerShell 窗口写入一段长度相同的新内容。
   ```powershell
   [IO.File]::WriteAllText($file, "modified contents")
   ```
5. 等待磁盘空闲并完成重读后，打开「校验报告」并选中 `example.txt`，对比基准和实测 SHA-256。原基准会一直保留，直到你确认更改且再次重读结果一致。

---

## 默认策略与配置

| 配置项 | 默认值 | 说明 |
| --- | --- | --- |
| **数据目录（`Root`）** | *（空）* | 选择需要监控的本机目录或卷根，不同监控目录各自独立保存 SQLite 校验库。 |
| **文件稳定时间（`QuietSeconds`）** | `300` 秒 | 文件最后变动后的等待时间（`1–86400`），写入句柄未释放时会自动稍后重试。 |
| **磁盘空闲时间（`IdleSeconds`）** | `120` 秒 | 物理盘需连续保持低负载的时长（`1–3600`）。 |
| **活动率上限（`BusyLimit`）** | `20` % | 物理盘活动率超过该阈值（或 I/O 队列深度 > 1）时重新累计空闲时间（`1–95`）。 |
| **每周复核（`Weekly`）** | `true` | 默认每周日当地时间 `02:00` 重读所有启用核对的文件，错过计划会在恢复运行时自动补跑最近一轮。 |

更多设置细节、`.sha256` 清单导入导出、`.jsonl` 报告格式、状态目录（`%LOCALAPPDATA%\DiskHashWatch`）、诊断日志及离线备份说明，请参阅 [**配置与运行说明**](./docs/configuration.zh-CN.md)。

---

## 适用范围与已知局限

> [!WARNING]
> **内容不符需要人工判断。** 正常编辑和损坏都可能导致差异。软件不能恢复损坏的字节，请另存独立备份或 PAR2 等冗余修复数据。需要查看缺失文件时请切换到严格模式。
>
> **首次读取信任边界。** 如果文件在首次建档前就已经损坏，首次记录的将是损坏后的摘要。若需验证初次拷贝是否无误，请先在可信源盘导出 SHA-256 清单，再导入到目标盘校验。

- **校验范围**涵盖本机 NTFS、ReFS、exFAT、FAT32 卷上普通文件的主数据流。网络共享（SMB/UNC）、WSL 路径、备用数据流（ADS）、重解析点和 ACL 等不在范围内。卷根的 `$RECYCLE.BIN` 和 `System Volume Information` 会被跳过。仅 NTFS 额外跳过卷根的 `$Extend` 等保留名称。普通子目录中的同名文件仍受保护。
- **硬件缓存说明**：后台读取向 Windows 请求绕过系统文件缓存，但硬盘固件内部缓存仍由硬件自行管理。
- **手动复核行为**：手动发起的复核同样遵守磁盘空闲门控；每完成一个完整文件的读取才会推进已核对计数。

---

## 从源码构建与验证

需要 **Windows 10 / 11 x64** 与 **.NET 10 SDK**。

```powershell
git clone https://github.com/touka2014/DiskHashWatch.git
Set-Location DiskHashWatch

# 还原依赖、严格构建（警告视为错误）并检查代码分析器格式
dotnet restore DiskHashWatch.sln
dotnet build DiskHashWatch.sln -c Release --no-restore -warnaserror
dotnet format analyzers DiskHashWatch.sln --no-restore --verify-no-changes --severity warn

# 发布独立单文件可执行程序
dotnet publish App/DiskHashWatch.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o ./artifacts/publish
```

### 运行回归与更新演练

向 `main` 推送或提交以它为目标的拉取请求时，[CI](https://github.com/touka2014/DiskHashWatch/actions/workflows/ci.yml) 会运行 Windows 构建、代码分析、回归测试和更新演练。独立的 [Release 工作流](https://github.com/touka2014/DiskHashWatch/actions/workflows/release.yml) 负责生成 x64 独立程序和校验清单。手动运行默认勾选 `verify_only`，只保存构建产物。推送匹配的版本标签，或对已有标签取消勾选 `verify_only`，会准备发布草稿供审核。

```powershell
# 完整回归套件（临时目录样本、三语离屏界面检查、550,381 条记录规模测试）
dotnet run --project Checks/DiskHashWatch.Checks.csproj -c Release -- "$env:TEMP\DiskHashWatch-preview.png" --scale

# 本机更新替换与故障回滚演练
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\tools\Test-LocalUpdate.ps1
```

### 目录结构

```text
DiskHashWatch/
├── Core/     # 监控引擎、USN 日志回放、无缓存 SHA-256 读取、磁盘空闲门控、SQLite 校验库
├── App/      # 原生 .NET 10 WPF Fluent 桌面界面（浅/深色）、托盘驻留、卷属性浏览、三语本地化
├── Checks/   # 自动化回归测试、文件系统场景测试、55 万级规模测试与离屏界面检查
├── tools/    # 带前后审计与回滚的本机更新脚本（Update-Local.ps1）及只读审计工具 CatalogAudit
└── docs/     # 详细配置文档与脱敏界面截图
```

### 参与贡献

欢迎提交 Issue 或 Pull Request。反馈问题时，请尽量附上：
1. Windows 版本及目标卷文件系统类型（`NTFS` / `ReFS` / `exFAT` / `FAT32`）；
2. 使用临时样本文件复现问题的最简步骤（请勿上传包含个人路径或隐私数据的日志）；
3. 若提交 PR，请说明实际运行过的测试命令。

---

## 许可协议

DiskHashWatch 源码采用 [**MIT 协议**](./LICENSE) 开源。内置的 .NET 桌面运行时及第三方组件（`Microsoft.Data.Sqlite`、`SQLitePCLRaw`）沿用其各自许可协议。
