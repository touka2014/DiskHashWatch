<div align="center">

# DiskHashWatch

**Background SHA-256 file integrity & bit-rot monitor for Windows archives.**

Detect silent data corruption, bad-sector bit flips, unexpected edits, and missing files on local NTFS, ReFS, exFAT, and FAT32 drives — without fighting your foreground disk workload.

[![Windows x64](https://img.shields.io/badge/Windows-x64-0078D4?style=flat-square)](#get-started)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square)](#development)
[![Release](https://img.shields.io/badge/release-v1.0.0-16A34A?style=flat-square)](../../releases)
[![UI](https://img.shields.io/badge/UI-Fluent%20Light%2FDark%20%7C%20中文%20%2F%20EN%20%2F%20日本語-2B6CB0?style=flat-square)](#get-started)
[![License: MIT](https://img.shields.io/badge/license-MIT-28734B?style=flat-square)](./LICENSE)

[简体中文](./README.zh-CN.md) · [Why DiskHashWatch](#why-diskhashwatch) · [How It Works](#how-it-works) · [Get Started](#get-started) · [Configuration](./docs/configuration.md) · [Limitations](#limitations--scope) · [Development](#development)

</div>

---

![DiskHashWatch desktop window showing a hash mismatch with baseline and measured SHA-256 digests alongside a missing file](./docs/images/issues-en.png)

*Sanitized preview of DiskHashWatch monitoring an NTFS archive volume: one file's content changed in place (baseline and measured SHA-256 shown side by side) and another file is missing.*

---

## Why DiskHashWatch?

Ordinary Windows volumes (NTFS, exFAT, FAT32) do not scrub file data for silent corruption. When an aging HDD develops weak sectors or a large copy silently drops bytes, file sizes and timestamps can remain unchanged — and you may not notice until your backups have already rotated over the good copy.

**DiskHashWatch** brings continuous, low-impact integrity scrubbing to a lightweight native Windows desktop app:

- **Immutable trusted baselines.** Every file's initial SHA-256 is preserved. When a mismatch occurs, both the baseline and observed hashes remain side by side with one-click copy. Updating a baseline requires explicit confirmation *and* a fresh reread that still matches the selected version.
- **Catches silent corruption, not just metadata changes.** Scheduled weekly or manual full rounds reread every indexed file end-to-end — even when file size and last-write timestamp are untouched.
- **Built for large HDDs.** Reads sequentially, one file at a time, in 1 MiB aligned unbuffered blocks (`FILE_FLAG_NO_BUFFERING`) with low I/O priority hints, while sampling real physical disk activity and queue depth so foreground tasks always come first.
- **Survives restarts, pauses, and unplugged drives.** Baselines, pending queues, move history, and multi-hour round progress live in a crash-safe SQLite WAL catalog. Local drives bind by volume GUID and wait cleanly when offline.
- **Tracks renames, moves, and atomic saves.** Follows live renames, atomic editor replacements, and NTFS/ReFS file-ID moves without losing original baselines.
- **Cross-drive manifest verification.** Export standard UTF-8 `sha256sum` manifests from a known-good drive and import them transactionally onto a backup drive (any conflict or invalid path rolls back the entire import).
- **Native Windows Fluent experience.** Built directly on `.NET 10` WPF Fluent theming with zero third-party UI runtime overhead, live **System / Light / Dark** switching, a flat local-disk overview (filesystem format, capacity %, active monitoring indicator), and instant **简体中文 / English / 日本語** switching.

---

## How It Works

### Verification Pipeline

```mermaid
flowchart TD
    A["File Event / Inventory / Weekly Schedule"] --> B["Quiet Window<br/>No writes for ≥ T_quiet (default 300 s)"]
    B --> C["Physical Disk Idle Gate<br/>Busy ≤ B_max (20%) for ≥ T_idle (120 s) &amp; Queue ≤ 1"]
    C --> D["Sequential 1 MiB Unbuffered SHA-256 Read<br/>FILE_FLAG_NO_BUFFERING + Low I/O Priority"]
    D --> E{"Baseline H₀<br/>Exists in SQLite WAL?"}

    E -- "No (First Seen)" --> F["Store Immutable Baseline H₀"]
    E -- "Yes" --> G{"Compare H_obs vs H₀"}

    G -- "H_obs == H₀" --> H["Verified<br/>Update Last Checked"]
    G -- "H_obs != H₀" --> I["Hash Mismatch<br/>Keep H₀ &amp; H_obs · Manual Confirm + Reread Required"]
    A -. "Path Absent" .-> J["File Missing<br/>Track USN/File-ID Move or Suggest Hash Match"]

    style F stroke:#2da44e,stroke-width:2px
    style H stroke:#2da44e,stroke-width:2px
    style I stroke:#cf222e,stroke-width:2px
    style J stroke:#bf8700,stroke-width:2px
```

### Formal Gate & Integrity Invariant

A queued file $F$ is only scheduled for hashing when both its **settle window** and the host physical disk's **continuous idle condition** hold:

$$t_{\text{now}} - t_{\text{write}}(F) \ge T_{\text{quiet}} \;\;\land\;\; \forall \tau \in [t_{\text{now}} - T_{\text{idle}},\, t_{\text{now}}]: \quad \text{DiskBusy}(\tau) \le B_{\max} \;\land\; \text{QueueDepth}(\tau) \le 1$$

Once admitted, DiskHashWatch computes the unbuffered digest $H_{\text{obs}} = \text{SHA-256}_{\text{unbuffered}}(F)$ and evaluates it against the stored immutable baseline $H_0$:

$$\text{State}(F) = \begin{cases} \text{Indexed}(H_0 \leftarrow H_{\text{obs}}), & \text{if } F \text{ has no baseline} \\ \text{Verified}, & \text{if } H_{\text{obs}} = H_0 \\ \text{Mismatch}\,(H_0,\, H_{\text{obs}}), & \text{if } H_{\text{obs}} \ne H_0 \end{cases}$$

### Filesystem Support

| Local Filesystem | Change Tracking | Notes |
| --- | --- | --- |
| **NTFS / ReFS** | Live directory notifications + existing readable **USN change journal**; file IDs track moves and directory replacements. | Reading the USN journal on Windows normally requires **Administrator** privileges. When running as a standard user (or if the journal is unavailable/truncated), DiskHashWatch automatically falls back to directory notifications + folder inventory. ReFS uses extended directory enumeration for 128-bit file IDs. |
| **exFAT / FAT32** | Live directory notifications + periodic metadata inventory (relative path, size, last-write time). | Offline edits that preserve size and timestamp are caught on the next full verification round. |

---

## Get Started

### Option 1: Download Prebuilt Binary (Recommended)

1. Download `DiskHashWatch.exe` (Windows x64, self-contained — no separate .NET install required) and `SHA256SUMS.txt` from [**GitHub Releases**](../../releases).
2. Verify the download hash in PowerShell:
   ```powershell
   Get-FileHash .\DiskHashWatch.exe -Algorithm SHA256
   ```
3. Place `DiskHashWatch.exe` in a dedicated folder (for example `%LOCALAPPDATA%\Programs\DiskHashWatch\`) and launch it.

> [!NOTE]
> Community releases are not commercially code-signed, so Windows Defender SmartScreen may show an unrecognized-app prompt on first launch. You can verify the release SHA-256 checksum or build directly from source below.

### Option 2: Try It in 2 Minutes on a Disposable Folder

New profiles start in **Simplified Chinese** and support instant switching to **English** or **日本語** under **Settings → Display language** (no restart needed).

```powershell
# Create a temporary test folder and compute an independent SHA-256
$sample = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ("DiskHashWatch-demo-" + [guid]::NewGuid().ToString("N")))
$file = Join-Path $sample.FullName "example.txt"
[IO.File]::WriteAllText($file, "original contents")
Get-FileHash -LiteralPath $file -Algorithm SHA256
$sample.FullName
```

1. Launch `DiskHashWatch.exe` and open **监控设置 (Settings)** → switch **界面语言 (Display language)** to **English** (and optionally choose **Theme**: System / Light / Dark).
2. Paste the printed folder path into **Data folder**. For a quick test, set **File settle time** and **Disk idle time** to `1` second, then click **Save and enable**.
3. Open **Files** and select `example.txt` — its baseline SHA-256 matches PowerShell's output.
4. Overwrite the file in the same terminal:
   ```powershell
   [IO.File]::WriteAllText($file, "updated contents")
   ```
5. Open **Issues** and select `example.txt` — you will see both the preserved **Baseline SHA-256** and the new **Measured SHA-256**.

*Already monitoring a real drive?* Run the [isolated visual demo](./docs/configuration.md#isolated-visual-demo) to test with a temporary catalog without touching your active profile.

---

## Default Policy & Configuration

| Setting | Default | Description |
| --- | --- | --- |
| **Data folder (`Root`)** | *(empty)* | Local folder or volume root to monitor. Each monitored root keeps its own SQLite catalog. |
| **File settle time (`QuietSeconds`)** | `300` s | Wait after the last change before hashing (`1–86400`). Files still open for writing are retried later. |
| **Disk idle time (`IdleSeconds`)** | `120` s | Continuous low-load window required before reading (`1–3600`). |
| **Activity limit (`BusyLimit`)** | `20` % | Physical disk activity above this threshold (or queue depth > 1) resets the idle timer (`1–95`). |
| **Weekly verification (`Weekly`)** | `true` | Full content reread of all indexed files every **Sunday at 02:00** local time. Missed slots catch up automatically. |

See [**Configuration, Reports, Backup & Local Updates**](./docs/configuration.md) for all options, manifest import/export formats (`.sha256` / `.jsonl`), profile locations (`%LOCALAPPDATA%\DiskHashWatch`), diagnostics logging, and safe in-place updates.

---

## Limitations & Scope

> [!WARNING]
> **Detection, not repair.** DiskHashWatch verifies integrity and pinpoints damaged or missing files, but it cannot recover corrupted bytes on its own. Always keep independent backups (or parity archives such as PAR2) on separate media.
>
> **Trust on first read.** A file that was already corrupted before first indexing will be hashed as-is. To verify an initial copy, export a manifest from the trusted source and import it before scanning the destination.

- **Scope**: Covers the primary data stream of ordinary files on local NTFS, ReFS, exFAT, and FAT32 volumes. Network shares (SMB/UNC), WSL paths, alternate data streams (ADS), symlinks/junctions/reparse points, `$RECYCLE.BIN`, `System Volume Information`, and NTFS ACLs/metadata are intentionally excluded.
- **Hardware cache caveat**: Unbuffered reads ask Windows to bypass the OS file cache, though disk drive firmware may still serve from internal cache.
- **Manual verification & progress**: Manual rounds follow the same disk-idle gate as scheduled rounds; round progress increments as each complete file finishes.

---

## Development

Requires **Windows x64** and the **.NET 10 SDK**.

```powershell
git clone https://github.com/touka2014/DiskHashWatch.git
Set-Location DiskHashWatch

# Restore, build (warnings as errors), and check analyzer formatting
dotnet restore DiskHashWatch.sln
dotnet build DiskHashWatch.sln -c Release --no-restore -warnaserror
dotnet format analyzers DiskHashWatch.sln --no-restore --verify-no-changes --severity warn

# Publish a self-contained single-file executable
dotnet publish App/DiskHashWatch.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o ./artifacts/publish
```

### Verification Suite

```powershell
# Full regression suite (disposable temp folders, 3 UI languages, 550,381-record scale fixture)
dotnet run --project Checks/DiskHashWatch.Checks.csproj -c Release -- "$env:TEMP\DiskHashWatch-preview.png" --scale

# Local updater replacement & rollback rehearsal
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\tools\Test-LocalUpdate.ps1
```

### Project Layout

```text
DiskHashWatch/
├── Core/     # Monitoring engine, USN journal replay, unbuffered SHA-256 reader, disk idle gate, SQLite catalog
├── App/      # Native .NET 10 WPF Fluent UI (Light/Dark), tray host, volume inspector, trilingual localization
├── Checks/   # 212 automated regression, filesystem, scale (550k rows), and offscreen UI visual checks
├── tools/    # Verified in-place local updater (Update-Local.ps1) and read-only CatalogAudit tool
└── docs/     # Detailed configuration guide and sanitized UI screenshots
```

### Contributing

Bug reports and PRs are welcome. When reporting an issue, please include:
1. Windows version and filesystem type (`NTFS` / `ReFS` / `exFAT` / `FAT32`)
2. Minimal reproduction steps with disposable sample files (do not upload personal file paths or private logs)
3. Which checks from the suite above you ran (for PRs)

---

## License

DiskHashWatch source code is licensed under the [**MIT License**](./LICENSE). Bundled .NET desktop runtime components and third-party packages (`Microsoft.Data.Sqlite`, `SQLitePCLRaw`) retain their respective licenses.
