param(
    [ValidateSet('Release')][string]$Configuration = 'Release',
    [ValidatePattern('^[0-9]{6}-[0-9]{4}$')][string]$BuildVersion = (Get-Date -Format 'yyMMdd-HHmm'),
    [switch]$FromMSBuild
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$versionDirectory = Join-Path (Join-Path $root 'Godbert-archive') $BuildVersion

function Write-PackageMessage([string]$Message) {
    if (!$FromMSBuild) {
        Write-Host $Message
        return
    }
    # MSBuild reads the pipe as UTF-8. Do not change the parent console's code page.
    $bytes = [Text.Encoding]::UTF8.GetBytes($Message + [Environment]::NewLine)
    [Console]::OpenStandardOutput().Write($bytes, 0, $bytes.Length)
}

function Get-PackageDestination([string]$RuntimeIdentifier) {
    $null = New-Item -ItemType Directory -Force -Path $versionDirectory
    $stem = "Godbert-$RuntimeIdentifier-$BuildVersion"
    $destination = Join-Path $versionDirectory "$stem.zip"
    # Builds in the same minute share a version. Preserve each completed ZIP.
    for ($revision = 2; Test-Path -LiteralPath $destination; $revision++) {
        $destination = Join-Path $versionDirectory "$stem-r$revision.zip"
    }
    return $destination
}
$stage = Join-Path $PSScriptRoot ("obj/portable-" + [guid]::NewGuid().ToString('N'))
$temp = "$stage.zip"
try {
    $options = @()
    if (Test-Path "$root/nuget/microsoft.netcore.app.runtime.win-x64") {
        $options += @('--source', "$root/nuget", "-p:RestorePackagesPath=$root/nuget", "-p:RestoreFallbackFolders=$HOME/.nuget/packages")
    }
    # Use an isolated process and the MSBuild file logger to avoid a second console encoding conversion.
    $options += @("-p:GodbertBuilt=$BuildVersion", "-flp:logfile=$stage.log;encoding=UTF-8;verbosity=minimal")
    $arguments = @('publish', "$PSScriptRoot/Godbert.csproj", '-c', $Configuration, '-r', 'win-x64',
        '--self-contained', 'true', '-p:AutoPackage=false', '--disable-build-servers', '-m:1',
        "-p:PortableLauncher=$stage/Godbert.exe", '-o', "$stage/lib") + $options
    $quoted = $arguments | ForEach-Object { '"' + $_ + '"' }
    $publish = Start-Process -FilePath dotnet.exe -ArgumentList $quoted -WindowStyle Hidden -PassThru -Wait `
        -RedirectStandardOutput "$stage.out" -RedirectStandardError "$stage.err"
    if (Test-Path -LiteralPath "$stage.log") {
        Write-PackageMessage (Get-Content -LiteralPath "$stage.log" -Raw -Encoding UTF8)
    }
    if ($publish.ExitCode -ne 0) {
        Write-PackageMessage (Get-Content -LiteralPath "$stage.err" -Raw -Encoding UTF8)
        Write-PackageMessage (Get-Content -LiteralPath "$stage.out" -Raw -Encoding UTF8)
        throw 'Portable publish failed'
    }
    if (!(Test-Path -LiteralPath "$stage/lib/Assets/FontAwesome-LICENSE.txt")) { throw 'Missing Font Awesome Free license' }
    if (!(Test-Path -LiteralPath "$stage/lib/IconRemarks.json")) { throw 'Missing bundled icon set remarks' }
    & "$PSScriptRoot/Publish-Portable.ps1" -SkipBuild -Output $stage
    if (!(Test-Path "$stage/Godbert.exe") -or (Test-Path "$stage/settings.json")) { throw 'Unexpected package contents' }
    Get-ChildItem -LiteralPath $stage -Recurse -File -Filter '*.pdb' | Remove-Item -Force
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stage,$temp)
    $zip = Get-PackageDestination 'win-x64'
    [IO.File]::Move($temp, $zip)
    Write-PackageMessage "Godbert package: $zip"
} finally {
    foreach ($log in @("$stage.log","$stage.out","$stage.err")) {
        if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log }
    }
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
    if ((Test-Path -LiteralPath $stage) -and (Split-Path (Resolve-Path -LiteralPath $stage).Path -Parent) -eq (Join-Path $PSScriptRoot 'obj')) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
