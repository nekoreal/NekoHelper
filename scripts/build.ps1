[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$Publish,
    [switch]$BundleVosk,
    [switch]$BundleWhisper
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

    & dotnet restore NekoHelper.slnx -p:Configuration=$Configuration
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
            -p:DebugType=None -p:DebugSymbols=false `
            --output $publishDirectory
        if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

        if ($BundleVosk) {
            $modelName = 'vosk-model-small-ru-0.22'
            $modelArchive = Join-Path $projectRoot "models/$modelName.zip"
            if (-not (Test-Path -LiteralPath $modelArchive -PathType Leaf)) {
                $modelArchive = Join-Path $projectRoot "artifacts/$modelName.zip"
                Invoke-WebRequest -UseBasicParsing -Uri "https://alphacephei.com/vosk/models/$modelName.zip" -OutFile $modelArchive
            }
            if ((Get-FileHash -LiteralPath $modelArchive -Algorithm SHA256).Hash -ne '961D5FF98A17F4AA6DE69864D0AA71FA5BAC682301D2B5D17A3F24C5C99A46D4') {
                throw 'Unexpected Vosk model checksum.'
            }
            $modelsDirectory = Join-Path $publishDirectory 'models'
            Expand-Archive -LiteralPath $modelArchive -DestinationPath $modelsDirectory
            Invoke-WebRequest -UseBasicParsing -Uri 'https://www.apache.org/licenses/LICENSE-2.0.txt' `
                -OutFile (Join-Path $modelsDirectory "$modelName/LICENSE.txt")
        }

        if ($BundleWhisper) {
            & "$PSScriptRoot/package-whisper.ps1" -PublishDirectory $publishDirectory
        }

        $archive = Join-Path $projectRoot 'artifacts/NekoHelper-win-x64.zip'
        Compress-Archive -Path (Join-Path $publishDirectory '*') -DestinationPath $archive -Force
        Write-Host "Package: $archive"
    }
}
finally {
    Pop-Location
}
