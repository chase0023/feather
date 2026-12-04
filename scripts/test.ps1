[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'tests\Feather.Core.Tests\Feather.Core.Tests.csproj'

dotnet run --project $project -c Release
exit $LASTEXITCODE
