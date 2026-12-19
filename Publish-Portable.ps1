param([string]$Output = "$PSScriptRoot/../Godbert-portable", [string]$CatalogRoot, [switch]$SkipBuild)
$ErrorActionPreference='Stop'
if (!$SkipBuild) {
    dotnet publish "$PSScriptRoot/Godbert.csproj" -p:AutoPackage=false -c Release -r win-x64 --self-contained true -o $Output
    if ($LASTEXITCODE) { throw 'Publish failed' }
}
if (Test-Path "$Output/Godbert.local.json") { throw 'Remove development settings from staging' }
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
