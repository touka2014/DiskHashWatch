# Security Policy

## Scope & Trust Model

DiskHashWatch is a local-only Windows desktop utility that operates strictly on local volumes selected by the user. It does **not** make outbound network connections, collect telemetry, or phone home.

- **Binary verification**: Official GitHub Releases include a `SHA256SUMS.txt` file. Always verify downloaded binaries with `Get-FileHash .\DiskHashWatch.exe -Algorithm SHA256` before running them.
- **Data safety**: DiskHashWatch detects silent corruption, unexpected changes, and missing files, but it never repairs corrupted bytes automatically and never overwrites a recorded baseline without explicit user confirmation.
- **Local diagnostics**: Optional diagnostic logs stay on your machine under `%LOCALAPPDATA%\DiskHashWatch\`. Never attach personal file lists, private catalogs, or unredacted logs to public issues.

## Reporting a Vulnerability

If you discover a security issue (such as a path-traversal flaw during manifest import, privilege-escalation bug, or unsafe file handling in the updater):

1. **Do not open a public GitHub issue.**
2. Report it privately using **GitHub Security Advisories** (`Security` → `Report a vulnerability` in this repository).
3. Include the affected version, Windows version, and minimal reproduction steps using disposable sample files.

We will acknowledge reports promptly and coordinate a fix before public disclosure.
