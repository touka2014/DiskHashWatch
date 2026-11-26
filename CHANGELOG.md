# Changelog

All notable changes to **DiskHashWatch** are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html). Each release carries an English codename preserved consistently across multilingual release notes.

## [1.0.0] "First Light" - 2026-11-26

### Added
- **Immutable SHA-256 baseline engine**: Background file integrity monitoring and silent bit-rot detection across local **NTFS, ReFS, exFAT, and FAT32** volumes, preserving original trusted digests until explicit user confirmation and verified reread.
- **HDD-friendly disk-idle throttling**: Sequential 1 MiB unbuffered reads (`FILE_FLAG_NO_BUFFERING`) with low I/O priority hints, gated by file settle time (`QuietSeconds`), continuous physical disk idle time (`IdleSeconds`), activity threshold (`BusyLimit`), and I/O queue depth.
- **Filesystem-aware change tracking**: Real-time directory notifications, optional USN change journal replay on NTFS/ReFS, 128-bit file-ID move tracking, atomic save handling, and periodic metadata inventory fallback.
- **Crash-safe SQLite WAL catalog & portable manifests**: Persistent baselines, pending queues, move history, and multi-hour round progress; transactional UTF-8 `.sha256` manifest import/export and `.jsonl` round/issue reports.
- **Native Windows Fluent desktop application**: Lightweight `.NET 10` WPF interface with zero third-party UI dependencies, live **System / Light / Dark** theme switching, zero-privilege **SSD / HDD / USB** media detection, dual-mode local volume overview and single-disk detail views, Fluent system tray flyout menu, one-click SHA-256 copy, and instant **简体中文 / English / 日本語** localization.
- **Verified local updater & regression suite**: Atomic in-place update/rollback script (`tools/Update-Local.ps1`), read-only `CatalogAudit` utility, and 212 automated regression, scale (550k-record), and visual checks.
