param([switch]$PrepareOnly)

$ErrorActionPreference = 'Stop'
$package = Get-ChildItem -LiteralPath (Split-Path $PSScriptRoot -Parent) -File -Filter 'Godbert-win-x64-??????-????.zip' |
    Where-Object { $_.Name -match '^Godbert-win-x64-[0-9]{6}-[0-9]{4}\.zip$' } |
    Sort-Object Name -Descending |
    Select-Object -First 1
if (!$package) { throw 'Build the portable Godbert package first.' }

# Each run gets its own executable, database, Git checkout and profile.
$folder = Join-Path ([IO.Path]::GetTempPath()) ('GB-' + [guid]::NewGuid().ToString('N').Substring(0, 10))
$null = New-Item -ItemType Directory -Path $folder
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($package.FullName, $folder)
$program = Join-Path $folder 'Godbert.exe'
foreach ($file in @('Godbert.exe', 'project-git.enabled', 'hashlist.db')) {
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
Write-Host "Testing $($package.Name)"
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
