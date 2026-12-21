param(
    [ValidateSet('Release')][string]$Configuration = 'Release',
    [ValidatePattern('^[0-9]{6}-[0-9]{4}$')][string]$BuildVersion = (Get-Date -Format 'yyMMdd-HHmm'),
    [switch]$FromMSBuild
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$zip = Join-Path $root "Godbert-win-x64-$BuildVersion.zip"
$archive = Join-Path $root 'Godbert-archive'

function Write-PackageMessage([string]$Message) {
    if (!$FromMSBuild) {
        Write-Host $Message
        return
    }
    # MSBuild reads the pipe as UTF-8. Do not change the parent console's code page.
    $bytes = [Text.Encoding]::UTF8.GetBytes($Message + [Environment]::NewLine)
    [Console]::OpenStandardOutput().Write($bytes, 0, $bytes.Length)
}

function Get-ArchiveDestination([string]$Name) {
    $null = New-Item -ItemType Directory -Force -Path $archive
    $destination = Join-Path $archive $Name
    $stem = [IO.Path]::GetFileNameWithoutExtension($Name)
    for ($revision = 2; Test-Path -LiteralPath $destination; $revision++) {
        $destination = Join-Path $archive "$stem-r$revision.zip"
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
    Set-Content -LiteralPath "$stage/project-git.enabled" -Value "Use Git for first-run public data updates." -Encoding ASCII
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stage,$temp)
    # Archive only recognized package names, and only after a complete zip exists.
    if (Test-Path -LiteralPath $zip) {
        $backup = Get-ArchiveDestination ([IO.Path]::GetFileName($zip))
        [IO.File]::Replace($temp, $zip, $backup)
    } else {
        [IO.File]::Move($temp, $zip)
    }
    foreach ($old in Get-ChildItem -LiteralPath $root -File -Filter 'Godbert-win-x64*.zip') {
        if ($old.FullName -eq $zip -or $old.Name -notmatch '^Godbert-win-x64(-([0-9]{6}-[0-9]{4}|[0-9]{8})(-r[0-9]+)?)?\.zip$') { continue }
        try {
            Move-Item -LiteralPath $old.FullName -Destination (Get-ArchiveDestination $old.Name)
        } catch [System.IO.IOException], [System.UnauthorizedAccessException] {
            # An older zip may still be open. The next release will try to archive it again.
            Write-PackageMessage "Archive deferred for $($old.Name): $($_.Exception.Message)"
        }
    }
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
