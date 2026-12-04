[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [switch]$NoZip
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\Feather.App\Feather.App.csproj'
$out = Join-Path $root 'dist\Feather'

Push-Location $root
try {
    dotnet publish $project -c $Configuration -r win-x64 --self-contained false `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $out

    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed with exit code ' + $LASTEXITCODE }

    foreach ($file in @('README.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md')) {
        $source = Join-Path $root $file
        if (Test-Path $source) { Copy-Item -LiteralPath $source -Destination $out -Force }
    }

    $uninstaller = Join-Path $root 'scripts\uninstall.ps1'
    if (Test-Path $uninstaller) { Copy-Item -LiteralPath $uninstaller -Destination $out -Force }

    if (-not $NoZip) {
        $zip = Join-Path $root 'dist\FeatherAPK-win-x64.zip'
        if (Test-Path $zip) { Remove-Item -LiteralPath $zip -Force }
        Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
        Write-Host "Package: $zip"
    }

    Write-Host "Published: $out"
}
finally {
    Pop-Location
}
