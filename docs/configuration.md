# Configuration and operations

[English README](../README.md) · [简体中文](./configuration.zh-CN.md)

## Monitoring settings

Choose a local folder or volume in **Settings → Monitoring scope** and apply changes. Each root has its own catalog. Inspect drives under **Tools → Volumes** without changing the active root.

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

## Review modes and notifications

Use **Check** or **Settings → Results & notifications**. New profiles and former Smart profiles use Standard. Explicit Strict and Custom selections are preserved. Older profiles without a mode continue in Strict.

- **Standard** only notifies you of content risks. Deletions, renames, moves and unexplained absences are silent. File activity is hidden. This also means no alert for accidental deletion.
- **Strict** adds **File activity** for paths still absent, including possible moves, Recycle Bin events and unexplained absences. These have separate counts and require no acknowledgement.
- **Custom (advanced)** retains the earlier independent options for missing files, grouping, Recycle Bin labels and move suggestions.

Both Standard and Strict retain the original SHA-256. Known absent paths skip later rounds. A returning file is checked against the original digest. Disappearance cannot clear an unresolved mismatch. Unreadable files do not count as verified.

A new mismatch prompts a confirming read. Even two consistent reads can reflect an intentional edit. A potential corruption label requires additional evidence such as unchanged identity, size and change time. Verify against a trusted copy. The same outstanding mismatch does not lead to repeated notifications. For `.log` and `.jsonl`, an append with a verified original prefix is informational. These checks never automatically update a baseline.

### Inspecting file activity in Strict mode

1. In **File activity**, search by path or filter by event. Grouping combines absences in the same directory within ten minutes. Double-click a group to expand it or choose **Show individually**.
2. Inspect possible moves. Linking a candidate requires a fresh identity and digest check. Other copies with the same hash require judgment.
3. Optionally select several intentional removals and review the paths. Confirmation retains history and digests and leaves files untouched. A returned path, stale record or unverified volume cancels the batch.
4. Filter by **Confirmed removals** to undo confirmation. Returning files are checked even without an undo.

Notifications, USN records and Recycle Bin moves cannot prove intent. Events may be unavailable or expired. The first observation of a missing file may be the only time available. Optional Windows Security log lookup is off by default. On request, it reads existing event 4663 records for the exact path within five minutes either side of that time. Delete access can also accompany moves and renames. The monitor leaves system auditing unchanged, does not store process details and never confirms a removal from such evidence.

### Reviewing content changes

In **Reports**, use search and filters to narrow the results. **Review all** opens every eligible mismatch in those results. Missing files, read errors and pending checks are skipped. To work with a subset, select rows with Ctrl or Shift and choose **Review selected**. Use **Review change** for a single file.

Select a row to inspect its full path and both SHA-256 values. The checkboxes control approval independently. All files in the preview start checked. Uncheck any uncertain files and choose **Approve and recheck**. Closing or cancelling queues nothing. If any checked record is stale, the whole submission is cancelled. After submission each file is read again independently. Its new version replaces the saved digest only if the fresh SHA-256 matches the preview.

- An append requires the original-length prefix to match the saved SHA-256. File growth alone is insufficient.
- JSON comparisons count added and removed top-level keys or distinct string entries in arrays. UTF-8 files up to 8 MiB and 32,768 unique entries are supported. The catalog stores the structure type and item digests. Older baselines need a matching stable read before future edits can be compared.
- When available, USN evidence shows an overwrite or truncation and its timestamp. Consecutive results cover up to 20 completed rounds, starting with the latest and requiring the same path, baseline and observed digest.

These clues cannot establish who made the change or rule out damage. Compare with trusted copies or change records before approving a new version.

### Exclusions

When monitoring an entire volume, DiskHashWatch skips `$RECYCLE.BIN` and `System Volume Information` at its root on all four filesystems. On NTFS it also skips reserved root names such as `$Mft` and the `$Extend` tree, including transaction logs. Once the original volume and root identity are verified, the worker clears obsolete NTFS metadata retries that have no baseline or pending related operation. Existing SHA-256 baselines are preserved.

Files with the same names inside ordinary folders remain covered. ReFS, exFAT and FAT32 treat names such as `$Extend` as ordinary paths. A leading `$`, hidden or system attributes, or an access error alone never excludes a file.

Enter one new-file exclusion per line. Use `*.tmp` for a case-insensitive extension at any depth, `cache\` for a subtree or `notes.txt` for one file at the root. Relative paths are case-sensitive. Removing a rule and applying settings schedules another inventory. Existing baselines and trusted imports remain protected.

To pause an existing file, select a verified file with no pending changes in **Files** and confirm the exclusion. Changes and absence go unreported until you resume. The indexed total and manifest still include this file. Filter by **Excluded files** and resume to verify against its original digest.

## Reading progress and reports

**Files** shows trusted and measured digests. **Reports** lists differences and files that could not be read reliably. Press Ctrl+F to search the list, select a row to see details and press Esc to collapse them. Details appear beside the list in wide windows and below it in smaller ones.

Press Enter on a selected folder group to show its files. In the volume list, Enter opens the selected volume and Esc returns to the list.

**Overview** shows recent checks, the schedule and monitor details. **History** separates verified files from scheduled totals. The number of retained baselines can be larger. Verified counts may stay at zero during the idle wait or first large file. Each inventory batch waits for idle time. Monitoring resumes with the latest missed weekly check.

Export a UTF-8 SHA-256 manifest to compare a source and destination with matching relative paths. Import checks the whole manifest before committing changes. A JSON Lines round report starts with its summary followed by individual exceptions. Export reports outside the monitored folder and outside the profile directory.

## Profiles, diagnostics and backup

DiskHashWatch stores its settings, SQLite collections and diagnostics under the current user’s `%LOCALAPPDATA%\DiskHashWatch`.

For a full offline backup, choose **Exit** from the tray and copy the entire active profile, including any SQLite WAL files. Keep a trusted manifest or backup on another disk. **Tools → Open diagnostic log folder** locates the log actually used by the running desktop process. The bounded JSON Lines log records a health sample every five minutes. Optional ten-minute file tracing includes relative paths.

### If the catalog cannot be opened

Monitoring will not start if the saved catalog is missing, empty or lacks its baseline table. Check the catalog location in Settings. Keep the original files and SQLite journals together. Before restoring a backup, exit the app, save the current state directory and verify that the backup contains matching settings, database and journal files. Avoid creating blank files or replacing the main database alone.

For a read-only or out-of-space warning, check folder permissions and free space on the **drive containing the catalog**. Long paths also require support from the system SQLite library. Apply settings again after correcting the problem. If a location switch fails, the previous monitor and settings remain in place.

## Single-file deployment and updates

The self-contained x64 EXE can run directly. The desktop runtime extracts its native components to a per-user temporary cache. To use the local source updater, place the initial published EXE at `%LOCALAPPDATA%\Programs\DiskHashWatch\DiskHashWatch.exe`. The catalog is stored separately.

After source changes pass the regression suite, run the updater from the repository root in ordinary Windows PowerShell on the signed-in desktop. Building the update requires the .NET 10 SDK.

```powershell
.\tools\Update-Local.ps1
```

The updater builds a candidate, requests a clean exit, saves the previous EXE and profile, then replaces the executable. The new process opens its catalog with background work held. The updater compares the original baseline, pending work, rounds and pause state before releasing the worker. It attempts rollback on failure. Backups and audit results are under `%LOCALAPPDATA%\DiskHashWatch-Updates`.

## Isolated visual demo

From the repository root with the .NET 10 SDK, run the following to generate and open the English **Reports** view. The checks build a disposable sample archive, record its hashes, change one file and simulate missing files with and without recorded events. Only the `-demo-` images are intended for public sharing. The other QA views can include the machine's real volume labels or temporary directory.

```powershell
$preview = Join-Path $env:TEMP "DiskHashWatch-preview.png"
dotnet run --project Checks/DiskHashWatch.Checks.csproj -c Release -- $preview --visual-only
Invoke-Item (Join-Path $env:TEMP "DiskHashWatch-preview-demo-en.png")
```

## Current limits

- FAT32 and exFAT metadata scans can miss a same-size edit with a restored timestamp until the next content verification. A reconnect may conservatively queue additional reads.
- An open writer, an inaccessible directory or an offline volume can leave work unfinished. Check the round report for deferred files and inventory warnings.
- The monitor reads ordinary files' primary data streams. It skips reparse points and the volume-root system paths listed above. Disk firmware can still cache reads.
