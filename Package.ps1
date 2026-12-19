param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$zip = Join-Path $root 'Godbert-win-x64.zip'
$stage = Join-Path $PSScriptRoot ("obj/portable-" + [guid]::NewGuid().ToString('N'))
$temp = "$stage.zip"
try {
    $options = @()
    if (Test-Path "$root/nuget/microsoft.netcore.app.runtime.win-x64") {
        $options += @('--source', "$root/nuget", "-p:RestorePackagesPath=$root/nuget", "-p:RestoreFallbackFolders=$HOME/.nuget/packages")
    }
    dotnet publish "$PSScriptRoot/Godbert.csproj" -c $Configuration -r win-x64 --self-contained true -p:AutoPackage=false --disable-build-servers -m:1 -o $stage @options
    if ($LASTEXITCODE) { throw 'Portable publish failed' }
    if (!(Test-Path -LiteralPath "$stage/Assets/FontAwesome-LICENSE.txt")) { throw 'Missing Font Awesome Free license' }
    if (!(Test-Path -LiteralPath "$stage/IconRemarks.json")) { throw 'Missing bundled icon set remarks' }
    $catalog = Join-Path $root 'PathsLocal'
    if (!(Test-Path "$catalog/feed/manifest.json")) {
        Write-Warning 'No local path catalog. Packaging with bundled definitions only.'
        $catalog = ''
    }
    & "$PSScriptRoot/Publish-Portable.ps1" -SkipBuild -Output $stage -CatalogRoot $catalog
    if (!(Test-Path "$stage/Godbert.exe") -or (Test-Path "$stage/settings.json")) { throw 'Unexpected package contents' }
    Get-ChildItem -LiteralPath $stage -Recurse -File -Filter '*.pdb' | Remove-Item -Force
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stage,$temp)
    if (Test-Path -LiteralPath $zip) { [System.IO.File]::Replace($temp,$zip,"$stage/previous.zip") }
    else { [System.IO.File]::Move($temp,$zip) }
    Write-Host "Godbert package: $zip"
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
    if ((Test-Path -LiteralPath $stage) -and (Split-Path (Resolve-Path -LiteralPath $stage).Path -Parent) -eq (Join-Path $PSScriptRoot 'obj')) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
