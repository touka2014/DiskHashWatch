# DiskHashWatch

DiskHashWatch is a Windows desktop tool that keeps a SHA-256 baseline for each file in a local archive and tells you which files changed, disappeared or could not be read.

[![Windows x64](https://img.shields.io/badge/Windows-x64-0078D4)](#quick-start) [![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](#development) [![License MIT](https://img.shields.io/badge/license-MIT-28734B)](./LICENSE)

[简体中文](./README.zh-CN.md) · [Features](#features) · [Quick start](#quick-start) · [Configuration](#configuration) · [Limitations](#limitations) · [Development](#development)

![The Issues tab shows a missing file and a changed file, with the original and observed SHA-256 for the selected record.](./docs/images/issues-en.png)

*The regression suite generated this view from a disposable archive. One file was edited and another was removed.*

## Features

- **Keep the first hash.** A mismatch keeps both the trusted and observed SHA-256. Accepting a change requires confirmation and another read of the file.
- **Find offline changes.** The monitor resumes a saved change-journal position where the volume supports it. After a gap it inventories the folder and queues files for verification.
- **Reread the actual contents.** A manual or weekly round reads indexed files even when size and timestamps match. The SQLite catalog keeps the queue and round progress across restarts.
- **Work around other disk activity.** The reader processes one file at a time, samples the physical disk and yields under load. Each round reports completed checks, issues and files still awaiting verification.
- **Verify a copy against its source.** Export a SHA-256 manifest from a trusted source and import it at the destination. Conflicting imports roll back as a unit. Round and issue reports can be exported as JSON Lines.

| Local filesystem | How changes are found |
| --- | --- |
| NTFS / ReFS | Directory notifications plus an existing, readable USN journal. File IDs help follow moves. An unavailable or discontinuous journal triggers a folder inventory. |
| exFAT / FAT32 | Directory notifications plus a periodic comparison of names, sizes and last-write times. Full verification also catches edits that preserve this metadata. |

## Quick start

Use a **64-bit Windows desktop** with a local NTFS, ReFS, exFAT or FAT32 folder. The published single-file EXE bundles its .NET desktop runtime. To build from a source checkout, install the **.NET 10 SDK** and run the following in PowerShell from the repository root.

```powershell
dotnet publish App/DiskHashWatch.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o ./artifacts/publish
```

For a first run, create a disposable sample, calculate an independent reference and launch the published EXE. If you already have the EXE, run it from its own folder instead of the build output.

```powershell
$sample = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ("DiskHashWatch-demo-" + [guid]::NewGuid().ToString("N")))
$file = Join-Path $sample.FullName "example.txt"
[IO.File]::WriteAllText($file, "original contents")
Get-FileHash -LiteralPath $file -Algorithm SHA256
$sample.FullName
.\artifacts\publish\DiskHashWatch.exe
```

1. Open **监控设置 (Settings)**. A new profile starts in Simplified Chinese. Choose **English** under **界面语言**, then paste the printed folder path under **Data folder**.
2. For this short demo, set **File settle time** and **Disk idle time** to **1 second**, then choose **Save and enable**. On an idle disk, open **Files** and select `example.txt`. Its SHA-256 should match PowerShell's output.
3. In the same PowerShell session, run `[IO.File]::WriteAllText($file, "updated contents")`. Open **Issues** and select the changed file. The expected hash still matches the original, alongside the newly observed hash.

For an existing monitor that you want to keep running, the [isolated visual demo](./docs/configuration.md#isolated-visual-demo) provides the same comparison using a temporary catalog.

## Configuration

Settings apply to the selected monitoring root. These defaults are for a new profile.

| Field | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Root` | Local path | Empty | Pick the folder or volume to monitor. |
| `QuietSeconds` | Integer, seconds | 300 | Wait after the last file change before hashing. |
| `IdleSeconds` | Integer, seconds | 120 | Require continuous low disk activity before reading. |
| `BusyLimit` | Integer, percent | 20 | Activity above this threshold restarts the idle timer. |
| `Weekly` | Boolean | `true` | Run a full verification on Sunday at 02:00 local time by default. |

[Configuration, reports, backup and local updates](./docs/configuration.md)

## Limitations

> [!WARNING]
> A file first seen after corruption will be indexed as it reads at that moment. Import a trusted manifest to verify an initial copy. Restoring damaged bytes requires a separate good copy.

> [!NOTE]
> The catalog covers the main data stream of regular files on supported local volumes. Network shares, WSL paths, alternate data streams, reparse points and filesystem metadata are outside its scope. Manual verification also honors the idle timer. The round count advances after each whole file has been checked.

## Development

Clone using the repository's **Code → HTTPS** URL, or open an extracted source tree.

```powershell
git clone (Read-Host "Repository clone URL") DiskHashWatch
Set-Location DiskHashWatch
dotnet restore DiskHashWatch.sln
dotnet build DiskHashWatch.sln -c Release --no-restore -warnaserror
dotnet format analyzers DiskHashWatch.sln --no-restore --verify-no-changes --severity warn
dotnet run --project Checks/DiskHashWatch.Checks.csproj -c Release -- "$env:TEMP\DiskHashWatch-preview.png" --scale
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\tools\Test-LocalUpdate.ps1
```

The Windows suite uses temporary folders and SQLite catalogs. It exercises interrupted rounds, baseline protection, case-sensitive roots, three UI languages and a 550,381-record fixture. The update rehearsal tests both a successful replacement and rollback. For a contribution, include a reproduction using sample files, the filesystem type and the checks you ran.

## License

The DiskHashWatch source is distributed under the [MIT License](./LICENSE). The .NET desktop runtime and third-party dependencies retain their respective licenses.
