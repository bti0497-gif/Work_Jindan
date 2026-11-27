param([Parameter(Mandatory=$true)][string]$PackagePath, [ValidatePattern("^[a-zA-Z0-9-]+$")][string]$ArtifactName = "report-studio-package")
$ErrorActionPreference = 'Stop'
$taskRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$packageRoot = (Resolve-Path -LiteralPath $PackagePath).ProviderPath.TrimEnd('\','/')
for ($ancestor = [IO.DirectoryInfo]::new($packageRoot); $null -ne $ancestor; $ancestor = $ancestor.Parent) {
    if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked package paths are not allowed.' }
}
$manifestPath = Join-Path $packageRoot 'studio-package.json'
if (!(Test-Path -LiteralPath $manifestPath) -or (Get-Item -LiteralPath $manifestPath).Length -gt 8MB) { throw 'A bounded studio package manifest is required.' }
$manifest = Get-Content -Raw -Encoding UTF8 -LiteralPath $manifestPath | ConvertFrom-Json
if ($manifest.schema -ne 'report-studio-package/1' -or $manifest.protocol -ne 'report-studio/1' -or $manifest.entry -ne 'app/ReportStudio.App.dll') { throw 'Unsupported studio package.' }
if ($manifest.files.Count -lt 1 -or $manifest.files.Count -gt 30000) { throw 'Invalid package file count.' }
$known = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($entry in $manifest.files) {
    if ($entry.path -isnot [string] -or $entry.path -match '(^/|\\|:|(^|/)\.\.?(/|$)|//)' -or $entry.path -eq 'studio-package.json' -or $entry.sha256 -notmatch '^[a-f0-9]{64}$' -or !$known.Add($entry.path)) { throw 'Unsafe or duplicate studio package entry.' }
    $file = [IO.Path]::GetFullPath((Join-Path $packageRoot $entry.path))
    if (!$file.StartsWith($packageRoot + '\', [StringComparison]::OrdinalIgnoreCase) -or !(Test-Path -LiteralPath $file -PathType Leaf)) { throw 'Studio package entry escapes its directory or is missing.' }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $entry.sha256) { throw ('Studio package hash differs: ' + $entry.path) }
}
foreach ($file in Get-ChildItem -LiteralPath $packageRoot -Recurse -Force) {
    if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked package content is not allowed.' }
    if (!$file.PSIsContainer) {
        $relative = $file.FullName.Substring($packageRoot.Length + 1).Replace('\','/')
        if ($relative -ne 'studio-package.json' -and !$known.Contains($relative)) { throw 'Package contains an unlisted file.' }
    }
}
foreach ($required in @('app/ReportStudio.App.dll','app/ReportStudio.Launch.dll','src/Jindan.Report.Worker/worker.mjs','runtime/node.exe')) {
    if (!$known.Contains($required)) { throw ('Required studio file is missing: ' + $required) }
}
$artifacts = Join-Path $taskRoot 'artifacts'
New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
if ((Get-Item -LiteralPath $artifacts).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked artifact directory is not allowed.' }
$temporary = Join-Path $artifacts ('studio-import-' + [Guid]::NewGuid().ToString('N'))
$destination = Join-Path $artifacts $ArtifactName
$backup = Join-Path $artifacts ('report-studio-package-backup-' + [Guid]::NewGuid().ToString('N'))
foreach ($ownedPath in @($temporary,$destination,$backup)) {
    if (![IO.Path]::GetFullPath($ownedPath).StartsWith($artifacts + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid owned integration target.' }
}
New-Item -ItemType Directory -Path $temporary | Out-Null
foreach ($entry in $manifest.files) {
    $copy = Join-Path $temporary $entry.path
    New-Item -ItemType Directory -Path (Split-Path -Parent $copy) -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $packageRoot $entry.path) -Destination $copy
    if ((Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash -ne $entry.sha256) { throw 'Studio changed during import; existing installation is untouched.' }
}
Copy-Item -LiteralPath $manifestPath -Destination (Join-Path $temporary 'studio-package.json')
if (Test-Path -LiteralPath $destination) {
    if ((Get-Item -LiteralPath $destination).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked existing installation is not allowed.' }
    Move-Item -LiteralPath $destination -Destination $backup
}
try { Move-Item -LiteralPath $temporary -Destination $destination }
catch {
    if ((Test-Path -LiteralPath $backup) -and !(Test-Path -LiteralPath $destination)) { Move-Item -LiteralPath $backup -Destination $destination }
    throw
}
Write-Output ('Imported Report Studio ' + $manifest.version + ' (' + $manifest.files.Count + ' verified files).')
