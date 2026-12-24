#requires -Version 5.1
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Update-Local.ps1')

function Assert-Fixture([bool]$Test, [string]$Message) {
    if (-not $Test) { throw $Message }
}

function Get-FixtureAudit([string]$StatePath) {
    $catalog = Join-Path $StatePath 'collections\fixture.sqlite3'
    if (Test-Path -LiteralPath ($catalog + '.other')) { $catalog += '.other' }
    [pscustomobject]@{
        Root = 'test-root'
        Volume = 'test-volume'
        RootFileId = 'test-root-id'
        Catalog = $catalog
        State = [pscustomobject]@{
            BaselineFingerprint = (Get-FileHash -LiteralPath $catalog).Hash
            WalFingerprint = (Get-FileHash -LiteralPath ($catalog + '-wal')).Hash
            SettingsFingerprint = (Get-FileHash -LiteralPath (Join-Path $StatePath 'settings.json')).Hash
        }
    }
}

function Test-UpdateCase([string]$Area, [ValidateSet('success', 'wal', 'baseline', 'catalog')][string]$CaseName) {
    $reject = $CaseName -ne 'success'
    $scenario = Join-Path $Area $CaseName
    $install = Join-Path $scenario 'install'
    $statePath = Join-Path $scenario 'state'
    $collections = Join-Path $statePath 'collections'
    $runDir = Join-Path $scenario 'update-backup'
    foreach ($dir in @($install, $collections, $runDir)) { [void][IO.Directory]::CreateDirectory($dir) }
    $id = [guid]::NewGuid().ToString('N')
    $image = Join-Path $install ("dhw-fixture-" + $id.Substring(0,12) + ".exe")
    $candidate = Join-Path $Area 'candidate.exe'
    [IO.File]::WriteAllText((Join-Path $install 'fixture.id'), $id)
    [IO.File]::WriteAllText((Join-Path $statePath 'settings.json'), '{"Enabled":true,"test":true}')
    [IO.File]::WriteAllText((Join-Path $collections 'fixture.sqlite3'), 'synthetic original reference bytes')
    [IO.File]::WriteAllText((Join-Path $collections 'fixture.sqlite3-wal'), 'synthetic committed WAL bytes')
    if ($reject) { [IO.File]::WriteAllText((Join-Path $scenario "inject-$CaseName"), '') }
    [IO.File]::Copy((Join-Path $Area 'previous.exe'), $image)
    $oldHash = (Get-FileHash -LiteralPath $image).Hash
    $newHash = (Get-FileHash -LiteralPath $candidate).Hash
    Assert-Fixture ($oldHash -ne $newHash) 'Fixture editions must have different hashes.'
    $owner = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $session = [Diagnostics.Process]::GetCurrentProcess().SessionId
    $audit = { param($dir) Get-FixtureAudit $dir }
    $launch = {
        param($file, $argument)
        if ($file -ine $image) { throw 'Only the exact temporary fixture executable may be started.' }
        $info = [Diagnostics.ProcessStartInfo]::new($file, [string]$argument)
        $info.WorkingDirectory = [IO.Path]::GetDirectoryName($file)
        $info.UseShellExecute = $false
        $info.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
        [Diagnostics.Process]::Start($info).Dispose()
    }
    $original = Get-FixtureAudit $statePath
    try {
        $oldProcess = Wait-AppStart $launch $image $statePath $owner $session $false
        $oldPid = $oldProcess.Id
        $expectedFailure = $null
        try {
            $result = Invoke-LocalReplacement $image $candidate $statePath $runDir $owner $session ("Local\DHW-Update-Test-" + $id) $launch $audit
        } catch { $expectedFailure = $_.Exception.Message }
        $current = Get-InstalledProcess $image $owner $session
        Assert-Fixture ($null -ne $current -and $current.Id -ne $oldPid) 'The replacement or restored process was not restarted.'
        $events = Get-Content -LiteralPath (Join-Path $scenario 'events.txt')
        Assert-Fixture ($events -contains "$oldPid old stopped") 'The original did not acknowledge a cooperative stop.'
        Assert-Fixture ((Get-FileHash -LiteralPath (Join-Path $runDir 'previous.exe')).Hash -eq $oldHash) 'Previous executable backup is incorrect.'
        $backup = Get-FixtureAudit (Join-Path $runDir 'state-before')
        $currentState = Get-FixtureAudit $statePath
        foreach ($key in $original.State.PSObject.Properties.Name) {
            Assert-Fixture ($backup.State.$key -ceq $original.State.$key -and $currentState.State.$key -ceq $original.State.$key) "Snapshot or live fixture differs in $key."
        }
        if ($reject) {
            $reason = switch ($CaseName) {
                'wal' { 'Catalog verification failed for WalFingerprint' }
                'baseline' { 'Catalog verification failed for BaselineFingerprint' }
                'catalog' { 'The configured root, volume, or catalog changed.' }
            }
            Assert-Fixture ($expectedFailure -like "*$reason*Previous installation retained or restored*") "Expected rejection for $CaseName. $expectedFailure"
            Assert-Fixture ((Get-FileHash -LiteralPath $image).Hash -eq $oldHash -and
                (Get-FileHash -LiteralPath (Join-Path $runDir 'rejected.exe')).Hash -eq $newHash) 'Rollback executable hashes disagree.'
            $failed = Get-FixtureAudit (Join-Path $runDir 'state-after-failure')
            $preserved = switch ($CaseName) {
                'wal' { $failed.State.WalFingerprint -cne $original.State.WalFingerprint }
                'baseline' { $failed.State.BaselineFingerprint -cne $original.State.BaselineFingerprint }
                'catalog' { $failed.Catalog.EndsWith('.other') -and $failed.State.BaselineFingerprint -ceq $original.State.BaselineFingerprint }
            }
            Assert-Fixture ($preserved -and $currentState.Catalog -ceq $original.Catalog) 'Failed state or restored catalog selection is incorrect.'
            Assert-Fixture (($events -contains "$($current.Id) old started") -and ($events -match ' new held$') -and
                ($events -match ' new stopped$') -and -not ($events -match ' new continued$')) 'Rejected process was released or recovery did not restart the original.'
            Write-Output "PASS updater rejected $CaseName mismatch, restored the original executable/settings/catalog/WAL and restarted the original fixture."
        } else {
            Assert-Fixture (-not $expectedFailure -and $result.PID -eq $current.Id -and (Get-FileHash -LiteralPath $image).Hash -eq $newHash) "Update did not install the candidate: $expectedFailure"
            Assert-Fixture (($events -contains "$($current.Id) new held") -and ($events -contains "$($current.Id) new continued")) 'Ready/Continue/Running handshake was not completed.'
            Write-Output 'PASS actual updater backed up the original executable/settings/catalog/WAL, installed the candidate, and released its verified process.'
        }
    } finally {
        $remaining = Get-InstalledProcess $image $owner $session
        if ($remaining) { Stop-InstalledProcess $remaining $owner }
    }
}

$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$fixtureName = 'DHW-Update-Rehearsal-' + [guid]::NewGuid().ToString('N')
$area = Join-Path $tempRoot $fixtureName
if (Test-Path -LiteralPath $area) { throw 'A fresh fixture directory is required.' }
[void][IO.Directory]::CreateDirectory($area)
try {
    $compiler = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
    $source = Join-Path $PSScriptRoot 'UpdateTestApp.cs'
    foreach ($edition in @('previous', 'candidate')) {
        $output = Join-Path $area ($edition + '.exe')
        & $compiler /nologo /target:winexe /reference:System.Windows.Forms.dll ("/define:" + $edition.ToUpperInvariant()) ("/out:" + $output) $source
        if ($LASTEXITCODE -ne 0) { throw 'Cannot compile the isolated fixture.' }
    }
    foreach ($scenarioName in @('success', 'wal', 'baseline', 'catalog')) {
        Test-UpdateCase $area $scenarioName
    }
} finally {
    $full = (Resolve-Path -LiteralPath $area).Path
    if ([IO.Path]::GetDirectoryName($full) -ine $tempRoot -or [IO.Path]::GetFileName($full) -cne $fixtureName) {
        throw 'Unexpected temporary fixture path.'
    }
    Assert-OrdinaryPath $full
    foreach ($part in (Get-ChildItem -LiteralPath $full -Recurse -Force)) {
        if ($part.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link in the temporary installation.' }
    }
    Remove-Item -LiteralPath $full -Recurse -Force
}
