$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path -Parent $PSScriptRoot
$testRoot = Join-Path $taskRoot ('artifacts/studio-import-tests/' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
$installedManifest = Join-Path $taskRoot 'artifacts/report-studio-package/studio-package.json'
$before = if (Test-Path -LiteralPath $installedManifest) { (Get-FileHash -LiteralPath $installedManifest).Hash } else { 'absent' }
$passed = 0
foreach ($case in @('traversal','hash','unlisted','protocol')) {
    $folder = Join-Path $testRoot $case
    $entries = @()
    foreach ($relative in @('app/ReportStudio.App.dll','app/ReportStudio.Launch.dll','src/Jindan.Report.Worker/worker.mjs','runtime/node.exe')) {
        $file = Join-Path $folder $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $file) -Force | Out-Null
        [IO.File]::WriteAllText($file, 'synthetic inert package test data')
        $entries += @{path=$relative; sha256=(Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant()}
    }
    $manifest = @{schema='report-studio-package/1'; protocol='report-studio/1'; entry='app/ReportStudio.App.dll'; files=$entries}
    switch ($case) {
        'traversal' { $entries[0].path = '../outside.dll' }
        'hash' { $entries[0].sha256 = ('0' * 64) }
        'unlisted' { [IO.File]::WriteAllText((Join-Path $folder 'extra.txt'), 'unlisted') }
        'protocol' { $manifest.protocol = 'unsupported/2' }
    }
    [IO.File]::WriteAllText((Join-Path $folder 'studio-package.json'), ($manifest | ConvertTo-Json -Depth 5))
    $rejected = $false
    try { & (Join-Path $PSScriptRoot 'import-report-studio.ps1') -PackagePath $folder }
    catch { $rejected = $true }
    if (!$rejected) { throw ('Invalid package accepted: ' + $case) }
    $after = if (Test-Path -LiteralPath $installedManifest) { (Get-FileHash -LiteralPath $installedManifest).Hash } else { 'absent' }
    if ($after -ne $before) { throw 'Rejected package changed the active installation.' }
    Write-Output ('PASS import rejects ' + $case + ' and preserves active installation')
    $passed++
}
Write-Output ('RESULT studio-import ' + $passed + '/4')
