# Configuration and operations

[English README](../README.md) · [简体中文](./configuration.zh-CN.md)

## Monitoring settings

Choose one local folder or volume per profile. Apply changes in **Settings**. Different roots keep separate catalogs. Selecting a drive in the sidebar opens its hardware and monitoring detail view without changing the active monitored folder.

| Field | Type | Default | Meaning |
| --- | --- | --- | --- |
| `Root` | Local path | Empty | Start with an explicitly selected folder on a supported local volume. |
| `Enabled` | Boolean | `false` | **Save and enable** starts monitoring. Pause suspends content reads and keeps the saved work. |
| `QuietSeconds` | Integer | 300 | Seconds since the last file change, from 1 to 86,400. An open writer can postpone verification. |
| `IdleSeconds` | Integer | 120 | Continuous seconds of low physical-disk activity before reading, from 1 to 3,600. |
| `BusyLimit` | Integer | 20 | Maximum disk activity in percent, from 1 to 95. A queue depth above 1 also resets the idle interval. |
| `Weekly` | Boolean | `true` | Enable scheduled full verification. |
| `Weekday` | Day of week | Sunday (0) | Day of the weekly run, in local time. |
| `MinuteOfDay` | Integer | 120 | Minutes after local midnight, from 0 to 1,439. The default is 02:00. |
| Start at sign-in | Checkbox | Selected in initial setup | Saving registers the current user's tray startup preference in Windows. |
| Display language | Choice | Simplified Chinese | English and Japanese are also available. Language selection is saved immediately. |
| Appearance | Choice | Use system setting | Switch live between System, Light, and Dark Fluent themes (saved in `theme.json`). |

NTFS and ReFS bind catalogs to the volume and the chosen directory's identity. Re-selecting the same directory after its drive letter changes can reopen its original catalog. When a directory replaces the monitored root at the same path, the monitor reattaches and reconciles against its trusted records.

## Reading progress and reports

**Files** shows each record's trusted digest, observed digest and verification result. **Issues** shows mismatches, missing files and read errors. For an expected edit, inspect the difference before accepting the observed version. For a moved file, select a candidate location and let the program reread its contents. Confirming an intentional removal keeps the old digest in history.

**History** shows completed files versus the total scheduled for each round. An active round can show zero completed while waiting for disk idle or reading its first large file. The status-bar queue counts pending file changes. Each manual or weekly round tracks its own remaining jobs. The most recent missed weekly slot is picked up when monitoring resumes.

Export a UTF-8 SHA-256 manifest to compare a source and destination with matching relative paths. Import checks the whole manifest before committing changes. A JSON Lines round report starts with its summary followed by individual exceptions. Export reports outside the monitored folder and outside the profile directory.

## Profiles, diagnostics and backup

DiskHashWatch stores its settings, SQLite collections and diagnostics under the current user’s `%LOCALAPPDATA%\DiskHashWatch`.

For a full offline backup, choose **Exit** from the tray and copy the entire active profile, including any SQLite WAL files. Keep a trusted manifest or backup on another disk. **Help → Open diagnostics folder** locates the log actually used by the running desktop process. The bounded JSON Lines log records a health sample every five minutes. Optional ten-minute file tracing includes relative paths.

## Single-file deployment and updates

The self-contained x64 EXE can run directly. The desktop runtime extracts its native components to a per-user temporary cache. To use the local source updater, place the initial published EXE at `%LOCALAPPDATA%\Programs\DiskHashWatch\DiskHashWatch.exe`. The catalog is stored separately.

After source changes pass the regression suite, run the updater from the repository root in ordinary Windows PowerShell on the signed-in desktop. Building the update requires the .NET 10 SDK.

```powershell
.\tools\Update-Local.ps1
```

The updater builds a candidate, requests a clean exit, saves the previous EXE and profile, then replaces the executable. The new process opens its catalog with background work held. The updater compares the original baseline, pending work, rounds and pause state before releasing the worker. It attempts rollback on failure. Backups and audit results are under `%LOCALAPPDATA%\DiskHashWatch-Updates`.

## Isolated visual demo

From the repository root with the .NET 10 SDK, run the following to generate and open the English **Issues** view. The checks build a disposable sample archive, record its hashes, change one file and remove another. Only the `-demo-` images are intended for public sharing. The other QA views can include the machine's real volume labels or temporary directory.

```powershell
$preview = Join-Path $env:TEMP "DiskHashWatch-preview.png"
dotnet run --project Checks/DiskHashWatch.Checks.csproj -c Release -- $preview --visual-only
Invoke-Item (Join-Path $env:TEMP "DiskHashWatch-preview-demo-en.png")
```

## Current limits

- FAT32 and exFAT metadata scans can miss a same-size edit with a restored timestamp until the next content verification. A reconnect may conservatively queue additional reads.
- A first NTFS/ReFS inventory batch can enumerate up to 256 file entries before checking disk idle. Content hashing still obeys the idle gate.
- An open writer, an inaccessible directory or an offline volume can leave work unfinished. Check the round report for deferred files and inventory warnings.
- The monitor reads ordinary files' primary data streams. It skips reparse points, the recycle bin and system volume information. Disk firmware can still cache reads.
