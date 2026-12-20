[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$Publish
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Push-Location $projectRoot
try {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw 'Install .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0'
    }
    & dotnet --version
    if ($LASTEXITCODE -ne 0) { throw '.NET 10 SDK is required (see global.json).' }

    & dotnet restore NekoHelper.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }

    & dotnet build NekoHelper.slnx --configuration $Configuration --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

    if ($Publish) {
        $publishDirectory = Join-Path $projectRoot 'artifacts/publish/win-x64'
        # A fresh output directory prevents obsolete files entering the archive.
        if (Test-Path -LiteralPath $publishDirectory) {
            throw 'artifacts/publish/win-x64 already exists. Move or remove it before publishing again.'
        }
        & dotnet publish src/NekoHelper.App/NekoHelper.App.csproj `
            --configuration $Configuration --runtime win-x64 --self-contained true `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false `
            --output $publishDirectory
        if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

        $archive = Join-Path $projectRoot 'artifacts/NekoHelper-win-x64.zip'
        Compress-Archive -Path (Join-Path $publishDirectory '*') -DestinationPath $archive -Force
        Write-Host "Package: $archive"
    }
}
finally {
    Pop-Location
}
