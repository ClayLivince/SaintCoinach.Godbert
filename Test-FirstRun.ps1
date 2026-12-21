param([switch]$PrepareOnly)

$ErrorActionPreference = 'Stop'
$archive = Join-Path (Split-Path $PSScriptRoot -Parent) 'Godbert-archive'
function Get-LatestWindowsPackage {
    if (!(Test-Path -LiteralPath $archive -PathType Container)) { return }
    $versions = Get-ChildItem -LiteralPath $archive -Directory |
        Where-Object { $_.Name -match '^[0-9]{6}-[0-9]{4}$' } |
        Sort-Object Name -Descending
    foreach ($version in $versions) {
        $stem = "Godbert-win-x64-$($version.Name)"
        $package = Get-ChildItem -LiteralPath $version.FullName -File -Filter "$stem*.zip" |
            Where-Object { $_.BaseName -match "^$stem(-r[0-9]+)?$" } |
            Sort-Object -Property {
                if ($_.BaseName -match '-r([0-9]+)$') { [int]$Matches[1] } else { 1 }
            } -Descending |
            Select-Object -First 1
        if ($package) { return $package }
    }
}
$package = Get-LatestWindowsPackage
if (!$package) { throw "No Windows x64 package in $archive. Build Godbert in Release first." }

# Each run gets its own executable, database, Git checkout and profile.
$folder = Join-Path ([IO.Path]::GetTempPath()) ('GB-' + [guid]::NewGuid().ToString('N').Substring(0, 10))
$null = New-Item -ItemType Directory -Path $folder
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($package.FullName, $folder)
$program = Join-Path $folder 'Godbert.exe'
foreach ($file in @('Godbert.exe', 'project-git.enabled')) {
    if (!(Test-Path -LiteralPath (Join-Path $folder $file))) { throw "Incomplete package. Missing $file" }
}
# Older builds ignore the marker and would open the normal user profile.
$assemblyPath = Join-Path $folder 'lib/Godbert.dll'
if (!(Test-Path -LiteralPath $assemblyPath)) { $assemblyPath = Join-Path $folder 'Godbert.dll' }
$assembly = [IO.File]::ReadAllBytes($assemblyPath)
$marker = [Text.Encoding]::ASCII.GetString([Text.Encoding]::Unicode.GetBytes('test-profile.enabled'))
if (![Text.Encoding]::ASCII.GetString($assembly).Contains($marker)) {
    throw 'This package predates isolated profiles. Rebuild Godbert first.'
}
$null = New-Item -ItemType File -Path (Join-Path $folder 'test-profile.enabled')
Write-Host "Testing $($package.FullName)"
Write-Host "Test directory: $folder"
if ($PrepareOnly) { return $program }

$process = Start-Process -FilePath $program -WorkingDirectory $folder -PassThru
$log = Join-Path $folder 'TestProfile\godbert.log'
Write-Host 'Waiting for Git. Reopen Godbert.exe here to test the second launch.'
while (!$process.HasExited) {
    if (Test-Path -LiteralPath $log) {
        $result = Get-Content -LiteralPath $log -Encoding UTF8 | Select-String 'Definitions (OK|failed)' | Select-Object -Last 1
        if ($result) {
            Write-Host $result.Line
            break
        }
    }
    Start-Sleep -Milliseconds 500
}
Write-Host "After closing the test app, you may delete $folder."
