param([string]$Output = "$PSScriptRoot/../Godbert-portable", [string]$CatalogRoot, [switch]$SkipBuild)
$ErrorActionPreference='Stop'
$Output = [IO.Path]::GetFullPath($Output)
$library = Join-Path $Output 'lib'
if (!$SkipBuild) {
    dotnet publish "$PSScriptRoot/Godbert.csproj" -p:AutoPackage=false -c Release -r win-x64 --self-contained true `
        "-p:PortableLauncher=$Output/Godbert.exe" -o $library
    if ($LASTEXITCODE) { throw 'Publish failed' }
}
foreach ($dir in @($Output, $library)) {
    foreach ($name in @('Godbert.local.json', 'settings.json', 'test-profile.enabled')) {
        if (Test-Path -LiteralPath (Join-Path $dir $name)) { throw 'Remove development settings from staging' }
    }
}
foreach ($name in @('Godbert.dll', 'Godbert.runtimeconfig.json', 'hostfxr.dll', 'coreclr.dll', 'IconRemarks.json')) {
    if (!(Test-Path -LiteralPath (Join-Path $library $name))) { throw "Missing portable dependency: $name" }
}
if (!(Test-Path -LiteralPath "$Output/Godbert.exe")) { throw 'Missing portable launcher' }
Remove-Item -LiteralPath "$library/Godbert.exe"
Move-Item -LiteralPath "$library/IconRemarks.json" -Destination "$Output/IconRemarks.json" -Force
if (Test-Path -LiteralPath "$library/hashlist.db") {
    if (Test-Path -LiteralPath "$Output/hashlist.db") {
        # Preserve a database already enriched by local scans.
        Remove-Item -LiteralPath "$library/hashlist.db"
    } else {
        Move-Item -LiteralPath "$library/hashlist.db" -Destination "$Output/hashlist.db"
    }
}
if (Test-Path -LiteralPath "$Output/hashlist.db") {
    if ((Get-Item -LiteralPath "$Output/hashlist.db").Length -eq 0) { throw 'Empty hashlist.db' }
} else {
    Write-Host 'No bundled hashlist.db. Godbert will build it from Paths on first sync.'
}
if (!$CatalogRoot) {
    Set-Content -LiteralPath "$Output/project-git.enabled" -Value "Use Git for first-run public data updates." -Encoding ASCII
}
if ($CatalogRoot) {
    $dest=Join-Path $Output 'catalog'
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    $manifest=Get-Content "$CatalogRoot/feed/manifest.json" -Raw | ConvertFrom-Json
    $release=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($manifest.Data)) | ConvertFrom-Json
    foreach ($part in $release.Shards) {
        if ($part.Pack -notmatch '^[a-f0-9]{6}$' -or $part.Sha256 -notmatch '^[a-f0-9]{64}$') {throw 'Invalid shard'}
        $file="$CatalogRoot/feed/$($part.Pack)-$($part.Sha256).gz"
        $sha = [System.Security.Cryptography.SHA256]::Create()
        $inputStream = [System.IO.File]::OpenRead($file)
        try { $hash = [BitConverter]::ToString($sha.ComputeHash($inputStream)).Replace('-','') }
        finally { $inputStream.Dispose(); $sha.Dispose() }
        if ($hash -ne $part.Sha256) { throw "Invalid hash $file" }
        Copy-Item -LiteralPath $file -Destination $dest
    }
    Copy-Item -LiteralPath "$CatalogRoot/public.pem","$CatalogRoot/feed/manifest.json" -Destination $dest
}
