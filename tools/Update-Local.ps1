#requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
if (-not ('DiskHashWatch.ProfilePaths' -as [type])) {
    Add-Type -Path (Join-Path $projectRoot 'Core\ProfilePaths.cs')
}
if (-not ('DiskHashWatchUpdateProcess' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot 'UpdateProcess.cs')
}

function Assert-OrdinaryPath([string]$Path) {
    $part = [IO.Path]::GetFullPath($Path)
    while ($part) {
        if (Test-Path -LiteralPath $part) {
            $physical = [DiskHashWatchUpdateProcess]::PhysicalPath($part)
            if ($physical.TrimEnd('\') -ine $part.TrimEnd('\') -or
                ([IO.File]::GetAttributes($part) -band [IO.FileAttributes]::ReparsePoint)) {
                throw "File-system redirection detected: $part => $physical. Run this update from ordinary Windows PowerShell on the signed-in desktop."
            }
        }
        $parent = [IO.Directory]::GetParent($part)
        if (-not $parent) { break }
        $part = $parent.FullName
    }
}

function Copy-VerifiedFile([string]$Source, [string]$Destination) {
    [IO.File]::Copy($Source, $Destination, $false)
    if ((Get-FileHash -LiteralPath $Source).Hash -ne (Get-FileHash -LiteralPath $Destination).Hash) {
        throw "The saved copy differs from $Source"
    }
}

function Copy-StateTree([string]$Source, [string]$Destination) {
    if (Test-Path -LiteralPath $Destination) { throw "Backup destination already exists: $Destination" }
    [void][IO.Directory]::CreateDirectory($Destination)
    foreach ($item in (Get-ChildItem -LiteralPath $Source -Force)) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Cannot safely copy a link in application state: $($item.FullName)"
        }
        $dest = Join-Path $Destination $item.Name
        if ($item.PSIsContainer) { Copy-StateTree $item.FullName $dest }
        else { Copy-VerifiedFile $item.FullName $dest }
    }
}

function Get-InstalledProcess([string]$Exe, [string]$OwnerSid, [int]$Session) {
    $found = @()
    $name = [IO.Path]::GetFileNameWithoutExtension($Exe)
    foreach ($proc in [Diagnostics.Process]::GetProcessesByName($name)) {
        if ($proc.HasExited) { continue }
        # Pin the process object and check the image, token and desktop session.
        if ($proc.MainModule.FileName -ine $Exe) { continue }
        if ($proc.SessionId -ne $Session -or [DiskHashWatchUpdateProcess]::Owner($proc) -ne $OwnerSid) {
            throw "Another login session or user is running this installation (PID $($proc.Id))."
        }
        $found += $proc
    }
    if ($found.Count -gt 1) { throw "More than one process is running $Exe" }
    if ($found.Count -eq 1) { return $found[0] }
}

function Open-AppEvent([string]$Kind, [string]$OwnerSid, [int]$ProcessId) {
    try { return [Threading.EventWaitHandle]::OpenExisting("Local\DiskHashWatch-Update-$Kind-$OwnerSid-$ProcessId") }
    catch [Threading.WaitHandleCannotBeOpenedException] { return $null }
}

function Stop-InstalledProcess($Process, [string]$OwnerSid) {
    if ($Process.HasExited) { return }
    $signal = Open-AppEvent 'Stop' $OwnerSid $Process.Id
    if ($signal) {
        try { [void]$signal.Set() } finally { $signal.Dispose() }
    }
    if (-not $Process.WaitForExit(15000)) {
        Write-Warning "Choose Exit on the DiskHashWatch tray icon. Waiting two minutes for PID $($Process.Id)."
        if (-not $Process.WaitForExit(120000)) { throw "The application is still running. Its files have been left in place." }
    }
}

function Get-AppGuard([string]$Name) {
    $created = $false
    $guard = [Threading.Mutex]::new($true, $Name, [ref]$created)
    if (-not $created) { $guard.Dispose(); throw 'Another application instance owns the catalog. Close it and retry.' }
    return $guard
}

function Get-HomeToken([string]$StateHome) {
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try {
        $path = [IO.Path]::GetFullPath($StateHome).ToUpperInvariant()
        return [BitConverter]::ToString($algorithm.ComputeHash([Text.Encoding]::UTF8.GetBytes($path))).Replace('-', '')
    } finally { $algorithm.Dispose() }
}

function Get-InteractiveShell([string]$OwnerSid, [int]$Session) {
    $explorer = Get-Process explorer -ErrorAction SilentlyContinue | Where-Object {
        $_.SessionId -eq $Session -and [DiskHashWatchUpdateProcess]::Owner($_) -eq $OwnerSid
    } | Select-Object -First 1
    if (-not $explorer) { throw 'Run the update from the signed-in user desktop.' }
    $shell = New-Object -ComObject Shell.Application
    # SWC_DESKTOP obtains the existing desktop Explorer's out-of-process automation
    # object. A direct Start-Process may die with a maintenance host job.
    try {
        $desktop = $shell.Windows().Item(8)
        if ($desktop -and $desktop.Document.Application) { return $desktop.Document.Application }
    } catch [Runtime.InteropServices.COMException] {
        # Some Explorer versions expose only open folder views through this collection.
    }
    $view = $shell.Windows() | Where-Object { $_.FullName -like '*\explorer.exe' -and $_.Document.Application } |
        Select-Object -First 1
    if (-not $view) { throw 'Open a File Explorer window on the signed-in desktop and run the update again.' }
    return $view.Document.Application
}

function Wait-AppStart($Launch, [string]$Exe, [string]$StateHome, [string]$OwnerSid, [int]$Session, [bool]$Updated) {
    $argument = if ($Updated) { '--after-update=' + (Get-HomeToken $StateHome) } else { '' }
    & $Launch $Exe $argument
    $until = [DateTime]::UtcNow.AddSeconds(45)
    do {
        Start-Sleep -Milliseconds 250
        $proc = Get-InstalledProcess $Exe $OwnerSid $Session
        if (-not $proc) { continue }
        if ($Updated) {
            $ready = Open-AppEvent 'Ready' $OwnerSid $proc.Id
            if (-not $ready) { continue }
            try { if (-not $ready.WaitOne(0)) { continue } } finally { $ready.Dispose() }
        }
        $proc.Refresh()
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero -and $proc.Responding) { return $proc }
    } while ([DateTime]::UtcNow -lt $until)
    throw "No responsive interactive application confirmed startup for $Exe"
}

function Read-CatalogAudit([string]$AuditTool, [string]$StateHome) {
    $settings = Join-Path $StateHome 'settings.json'
    if (-not (Test-Path -LiteralPath $settings)) { return $null }
    Assert-OrdinaryPath $settings
    if (-not (Get-Content -Raw -Encoding UTF8 -LiteralPath $settings | ConvertFrom-Json).Enabled) { return $null }
    $json = & dotnet $AuditTool inspect $StateHome
    if ($LASTEXITCODE -ne 0) { throw "Catalog inspection failed in $StateHome" }
    $result = $json -join [Environment]::NewLine | ConvertFrom-Json
    Assert-OrdinaryPath $result.Catalog
    return $result
}

function Compare-Catalog($Before, $After) {
    if (($null -eq $Before) -and ($null -eq $After)) { return }
    if (-not $Before -or -not $After -or $Before.Root -cne $After.Root -or $Before.Volume -ne $After.Volume -or
        $Before.Catalog -ine $After.Catalog -or ($Before.RootFileId -and $Before.RootFileId -ne $After.RootFileId)) {
        throw 'The configured root, volume, or catalog changed.'
    }
    foreach ($field in $Before.State.PSObject.Properties.Name) {
        if ($Before.State.$field -cne $After.State.$field) { throw "Catalog verification failed for $field." }
    }
}

function Resume-VerifiedApp($Process, [string]$OwnerSid) {
    $resume = Open-AppEvent 'Continue' $OwnerSid $Process.Id
    $running = Open-AppEvent 'Running' $OwnerSid $Process.Id
    try {
        if (-not $resume -or -not $running) { throw 'The candidate does not provide the verified update protocol.' }
        [void]$resume.Set()
        if (-not $running.WaitOne(15000)) { throw 'The candidate did not acknowledge release of the audit hold.' }
    } finally {
        if ($resume) { $resume.Dispose() }
        if ($running) { $running.Dispose() }
    }
}

function Invoke-LocalReplacement(
    [string]$Exe, [string]$Candidate, [string]$StateHome, [string]$RunDir,
    [string]$OwnerSid, [int]$Session, [string]$AppMutex, $Launch, $Audit
) {
    $oldCopy = Join-Path $RunDir 'previous.exe'
    $snapshot = Join-Path $RunDir 'state-before'
    $installDir = [IO.Path]::GetDirectoryName($Exe)
    $sibling = Join-Path $installDir ('.update-' + [guid]::NewGuid().ToString('N') + '.exe')
    foreach ($path in @($Exe, $StateHome, $RunDir, $Candidate)) { Assert-OrdinaryPath $path }
    if (-not [IO.File]::Exists($Exe)) { throw "Missing installed app: $Exe" }
    $originalHash = (Get-FileHash -LiteralPath $Exe).Hash
    $candidateHash = (Get-FileHash -LiteralPath $Candidate).Hash
    Copy-VerifiedFile $Candidate $sibling
    $guard = $null
    $oldStopped = $false
    $swapped = $false
    $hadState = $false
    try {
        $old = Get-InstalledProcess $Exe $OwnerSid $Session
        if ($old) {
            Stop-InstalledProcess $old $OwnerSid
            $oldStopped = $true
        }
        $guard = Get-AppGuard $AppMutex
        if ((Get-FileHash -LiteralPath $Exe).Hash -ne $originalHash) { throw 'The installed executable changed during preparation.' }
        $hadState = [IO.Directory]::Exists($StateHome)
        if ($hadState) { Copy-StateTree $StateHome $snapshot }
        $before = & $Audit $StateHome
        $before | ConvertTo-Json -Depth 8 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $RunDir 'before.json')
        [IO.File]::Replace($sibling, $Exe, $oldCopy)
        $swapped = $true
        if ((Get-FileHash -LiteralPath $Exe).Hash -ne $candidateHash -or
            (Get-FileHash -LiteralPath $oldCopy).Hash -ne $originalHash) { throw 'Atomic replacement did not preserve both executable hashes.' }
        $guard.Dispose(); $guard = $null
        $new = Wait-AppStart $Launch $Exe $StateHome $OwnerSid $Session $true
        $after = & $Audit $StateHome
        $after | ConvertTo-Json -Depth 8 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $RunDir 'after.json')
        Compare-Catalog $before $after
        Resume-VerifiedApp $new $OwnerSid
        $new.Refresh()
        if ($new.HasExited) { throw 'The updated process exited during catalog verification.' }
        [pscustomobject]@{ Executable = $Exe; SHA256 = $candidateHash; PID = $new.Id; Backup = $RunDir }
    } catch {
        $failure = $_.Exception.Message
        try {
            if ($swapped) {
                if (-not $guard) {
                    $failed = Get-InstalledProcess $Exe $OwnerSid $Session
                    if ($failed) { Stop-InstalledProcess $failed $OwnerSid }
                    $guard = Get-AppGuard $AppMutex
                }
                $restore = Join-Path $RunDir 'state-restore'
                if ($hadState) { Copy-StateTree $snapshot $restore }
                if ((Get-FileHash -LiteralPath $oldCopy).Hash -ne $originalHash) { throw 'The saved binary failed verification.' }
                Copy-VerifiedFile $oldCopy $sibling
                [IO.File]::Replace($sibling, $Exe, (Join-Path $RunDir 'rejected.exe'))
                if ([IO.Directory]::Exists($StateHome)) {
                    [IO.Directory]::Move($StateHome, (Join-Path $RunDir 'state-after-failure'))
                }
                if ($hadState) { [IO.Directory]::Move($restore, $StateHome) }
            }
            if ($guard) { $guard.Dispose(); $guard = $null }
            if ($oldStopped) { [void](Wait-AppStart $Launch $Exe $StateHome $OwnerSid $Session $false) }
        } catch {
            throw "Update failed: $failure. Recovery requires attention: $($_.Exception.Message). Backup: $RunDir"
        }
        throw "Update failed: $failure. Previous installation retained or restored. Backup: $RunDir"
    } finally {
        if ($guard) { $guard.Dispose() }
        if ([IO.File]::Exists($sibling)) { [IO.File]::Delete($sibling) }
    }
}

function Invoke-SourceUpdate {
    if ([DiskHashWatchUpdateProcess]::IsPackagedHost()) {
        throw 'Packaged hosts can redirect application state. Run the update in ordinary Windows PowerShell from the signed-in desktop.'
    }
    $local = [Environment]::GetFolderPath('LocalApplicationData')
    $exe = Join-Path $local 'Programs\DiskHashWatch\DiskHashWatch.exe'
    $stateHome = [DiskHashWatch.ProfilePaths]::StateHome($local)
    $ownerSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $session = [Diagnostics.Process]::GetCurrentProcess().SessionId
    $lock = Get-AppGuard ("Global\DiskHashWatch-SourceUpdate-" + $ownerSid)
    try {
        $desktop = Get-InteractiveShell $ownerSid $session
        $runDir = Join-Path $local ('DiskHashWatch-Updates\' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N'))
        foreach ($path in @($exe, $stateHome, $runDir)) { Assert-OrdinaryPath $path }
        if (-not [IO.File]::Exists($exe)) { throw "Expected installation not found: $exe" }
        [void][IO.Directory]::CreateDirectory($runDir)
        # Reading an existing file and creating a new file can be redirected
        # differently by a packaged maintenance host. Probe its write view too.
        $probe = Join-Path $runDir 'physical-path-check.tmp'
        [IO.File]::WriteAllText($probe, '')
        try { Assert-OrdinaryPath $probe } finally { [IO.File]::Delete($probe) }
        $publish = Join-Path $runDir 'publish'
        $auditOut = Join-Path $runDir 'audit-tool'
        & dotnet publish (Join-Path $projectRoot 'App\DiskHashWatch.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $publish
        if ($LASTEXITCODE -ne 0) { throw 'Release publish failed.' }
        & dotnet build (Join-Path $projectRoot 'tools\CatalogAudit\CatalogAudit.csproj') -c Release -o $auditOut
        if ($LASTEXITCODE -ne 0) { throw 'Catalog audit tool build failed.' }
        $candidate = Join-Path $publish 'DiskHashWatch.exe'
        if (Get-ChildItem -LiteralPath $publish -Recurse -File | Where-Object {
            $_.Extension -eq '.dll' -or $_.Name -like '*.deps.json' -or $_.Name -like '*.runtimeconfig.json'
        } | Select-Object -First 1) { throw 'Publish emitted runtime sidecars; a standalone executable is required.' }
        foreach ($binary in @($candidate, $exe)) {
            if ([Diagnostics.FileVersionInfo]::GetVersionInfo($binary).ProductName -ne 'DiskHashWatch') {
                throw "Unexpected product identity: $binary"
            }
        }
        $launch = { param($image, $argument) $desktop.ShellExecute($image, $argument, [IO.Path]::GetDirectoryName($image), 'open', 1) }
        $audit = { param($homePath) Read-CatalogAudit (Join-Path $auditOut 'CatalogAudit.dll') $homePath }
        $live = & $audit $stateHome
        $live | ConvertTo-Json -Depth 8 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $runDir 'live-before.json')
        Invoke-LocalReplacement $exe $candidate $stateHome $runDir $ownerSid $session ([DiskHashWatch.ProfilePaths]::InstancePrefix + $ownerSid) $launch $audit
    } finally { $lock.Dispose() }
}

if ($MyInvocation.InvocationName -ne '.') { Invoke-SourceUpdate }
