param(
    [Parameter(Mandatory)]
    [string]$PublishDirectory
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'

function Get-VerifiedFile($Path, $Url, $Sha256) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        & curl.exe -fsSL --retry 3 $Url -o "$Path.partial"
        if ($LASTEXITCODE -ne 0) { throw "Download failed: $Url" }
        if ((Get-FileHash -LiteralPath "$Path.partial").Hash -ne $Sha256) {
            throw "Unexpected checksum: $Url"
        }
        Move-Item -LiteralPath "$Path.partial" -Destination $Path
    } elseif ((Get-FileHash -LiteralPath $Path).Hash -ne $Sha256) {
        throw "Unexpected checksum: $Path"
    }
}

$engineVersion = '1.8.3'
$engineZip = Join-Path $artifacts "whisper-bin-x64-$engineVersion.zip"
Get-VerifiedFile $engineZip "https://github.com/ggml-org/whisper.cpp/releases/download/v$engineVersion/whisper-bin-x64.zip" `
    'D824B1E37599F882B396E73F1EE0BFD5D0529F700314C48311DCBD00B803321D'
$expanded = Join-Path $artifacts "whisper-bin-x64-$engineVersion"
Expand-Archive -LiteralPath $engineZip -DestinationPath $expanded -Force
$engineDirectory = New-Item -ItemType Directory -Path (Join-Path $PublishDirectory 'whisper')
foreach ($file in 'whisper-cli.exe', 'whisper.dll', 'ggml.dll', 'ggml-base.dll', 'ggml-cpu.dll') {
    Copy-Item -LiteralPath (Join-Path $expanded "Release/$file") -Destination $engineDirectory.FullName
}

# GitHub's Visual Studio image has the redistributable DLLs for app-local deployment.
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vsPath = if (Test-Path -LiteralPath $vswhere) {
    & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
}
if ($vsPath) {
    $redist = Join-Path $vsPath 'VC/Redist/MSVC'
    $redistVersion = Get-ChildItem -LiteralPath $redist -Directory |
        Where-Object { $_.Name -as [version] } |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    $x64 = Join-Path $redistVersion.FullName 'x64'
    foreach ($file in 'msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll', 'vcomp140.dll') {
        $dll = Get-ChildItem -LiteralPath $x64 -Recurse -File -Filter $file | Select-Object -First 1
        if (-not $dll) { throw "Missing Visual C++ redistributable: $file" }
        Copy-Item -LiteralPath $dll.FullName -Destination $engineDirectory.FullName
    }
} elseif ($env:GITHUB_ACTIONS -eq 'true') {
    throw 'Visual Studio redistributable DLLs are required for the GitHub release.'
} else {
    Write-Warning 'Visual Studio not found. This local build uses the installed Visual C++ runtime.'
}

$modelName = 'ggml-large-v3-turbo-q5_0.bin'
$modelPath = Join-Path $root "models/$modelName"
if (-not (Test-Path -LiteralPath $modelPath -PathType Leaf)) {
    $modelPath = Join-Path $artifacts $modelName
}
$revision = '5359861c739e955e79d9a303bcbc70fb988958b1'
Get-VerifiedFile $modelPath "https://huggingface.co/ggerganov/whisper.cpp/resolve/$revision/$modelName" `
    '394221709CD5AD1F40C46E6031CA61BCE88931E6E088C188294C6D5A55FFA7E2'
$models = New-Item -ItemType Directory -Force -Path (Join-Path $PublishDirectory 'models')
Copy-Item -LiteralPath $modelPath -Destination $models.FullName
Invoke-WebRequest -UseBasicParsing -Uri "https://raw.githubusercontent.com/ggml-org/whisper.cpp/v$engineVersion/LICENSE" `
    -OutFile (Join-Path $engineDirectory.FullName 'LICENSE-whisper.cpp.txt')
Invoke-WebRequest -UseBasicParsing -Uri 'https://raw.githubusercontent.com/openai/whisper/v20240930/LICENSE' `
    -OutFile (Join-Path $engineDirectory.FullName 'LICENSE-Whisper-model.txt')