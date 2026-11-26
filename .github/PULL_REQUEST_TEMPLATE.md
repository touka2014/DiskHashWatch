## Summary

<!-- Describe what this PR changes and why. -->

## Type of Change

- [ ] Bug fix
- [ ] New feature
- [ ] UI / localization improvement
- [ ] Documentation / tooling

## Verification Checklist

- [ ] `dotnet build DiskHashWatch.sln -c Release -warnaserror` (0 warnings, 0 errors)
- [ ] `dotnet format analyzers DiskHashWatch.sln --no-restore --verify-no-changes --severity warn`
- [ ] `dotnet run --project Checks/DiskHashWatch.Checks.csproj -c Release -- "$env:TEMP\dhw-pr.png"`
- [ ] `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Test-LocalUpdate.ps1` (if updater/packaging affected)
- [ ] Verified both Light and Dark themes and `zh-Hans` / `en` / `ja` strings (if UI changed)
