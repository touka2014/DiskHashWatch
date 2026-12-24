# Changelog

All notable changes to **DiskHashWatch** are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html). Each release carries an English codename preserved consistently across multilingual release notes.

## [2.0.0] "Silent Sentinel" - 2026-12-24

Release notes and upgrade instructions are available in [English](./docs/v2.0.0.md) and [Simplified Chinese](./docs/v2.0.0.zh-CN.md).

### Added
- Review one or more mismatches in a themed window, adjust the checked files and approve one batch for independent rereads.
- Change evidence includes verified appends, JSON key or list differences, USN writes and repeated full-check results.
- Overview shows verification coverage, recent results and the schedule. Six menus, categorized settings, adaptive details and a tray command support common tasks.
- Standard and Strict keep content risks separate from path changes. Strict adds a File activity view for missing paths including unexplained absences.
- Confirm new differences with a second read and keep unresolved mismatches visible across read failures. Verified log appends remain available for review.
- Grouped missing-file review, filters, full batch previews, reversible confirmations and per-file verification controls.
- New-file exclusion rules, local removal evidence, optional on-demand Security log lookup and verified move suggestions.
- Separate indicators for remaining idle time, file bytes and outstanding verification jobs.

### Changed
- New and former Smart profiles use Standard. Existing Strict and Custom selections are retained. Profiles without a mode, including v1.0.0, open in Strict. Both Standard and Strict skip known missing paths in later checks and preserve returning files' original digests.
- Standard round exports omit path-only absences. Report readers should handle `unresolved` for a previous mismatch awaiting verification.
- Target Windows 10 and 11 x64. Retire Windows 7, 8 and 8.1 support.

### Fixed
- Open long local catalog paths consistently in the app and read-only update audit.
- Refuse to replace a missing or incomplete saved catalog and preserve orphaned SQLite journals. Recovery hints distinguish storage, permissions, file access and offline monitoring.
- Screen readers follow the active Reports or File activity view, identify copy targets and announce table rows without internal record data.
- Keep recent-check and history cells associated with their rows across refreshes so Narrator announces values and one-based positions.
- Reject malformed SHA-256 entries during update checks, including those kept for confirmed removals.
- Omit debug symbols and local PDB paths from single-file distributions.
- Enter opens a selected folder group or volume. Esc returns to the volume list. Copy buttons and custom review controls follow live theme changes.
- Avoid repeated notifications for the same outstanding mismatch across restarts.
- NTFS volume monitoring skips reserved metadata such as `$Extend` and clears obsolete retries for unregistered metadata. Ordinary files with matching names in user folders remain covered on all four filesystems.
- Update checks now compare active metrics separately while fingerprinting every retained baseline.
- Inventory waits for disk idle from the first batch and yields during directory-heavy walks.
- Stale read results and outdated mismatch approvals cannot replace a newer baseline.

## [1.0.0] "First Light" - 2026-11-26

### Added
- **Immutable SHA-256 baseline engine**: Background file integrity monitoring and silent bit-rot detection across local **NTFS, ReFS, exFAT, and FAT32** volumes, preserving original trusted digests until explicit user confirmation and verified reread.
- **HDD-friendly disk-idle throttling**: Sequential 1 MiB unbuffered reads (`FILE_FLAG_NO_BUFFERING`) with low I/O priority hints, gated by file settle time (`QuietSeconds`), continuous physical disk idle time (`IdleSeconds`), activity threshold (`BusyLimit`), and I/O queue depth.
- **Filesystem-aware change tracking**: Real-time directory notifications, optional USN change journal replay on NTFS/ReFS, 128-bit file-ID move tracking, atomic save handling, and periodic metadata inventory fallback.
- **Crash-safe SQLite WAL catalog & portable manifests**: Persistent baselines, pending queues, move history, and multi-hour round progress; transactional UTF-8 `.sha256` manifest import/export and `.jsonl` round/issue reports.
- **Native Windows Fluent desktop application**: Lightweight `.NET 10` WPF interface with zero third-party UI dependencies, live **System / Light / Dark** theme switching, zero-privilege **SSD / HDD / USB** media detection, dual-mode local volume overview and single-disk detail views, Fluent system tray flyout menu, one-click SHA-256 copy, and instant **简体中文 / English / 日本語** localization.
- **Verified local updater & regression suite**: Atomic in-place update/rollback script (`tools/Update-Local.ps1`), read-only `CatalogAudit` utility, and 212 automated regression, scale (550k-record), and visual checks.
