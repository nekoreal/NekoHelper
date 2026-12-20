[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$target = Join-Path (Split-Path -Parent $PSScriptRoot) '.tools/music-tools'
$release = Invoke-RestMethod 'https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest' -Headers @{'User-Agent' = 'NekoHelper'}
$assetName = if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') { 'yt-dlp_arm64.exe' } else { 'yt-dlp.exe' }
$asset = $release.assets | Where-Object name -eq $assetName | Select-Object -First 1
if (-not $asset -or $asset.digest -notmatch '^sha256:[a-f0-9]{64}$') {
    throw 'The official yt-dlp asset or its SHA-256 digest is missing.'
}
if ($asset.browser_download_url -notlike "https://github.com/yt-dlp/yt-dlp/releases/download/*/$assetName") {
    throw 'Unexpected yt-dlp download URL.'
}

New-Item -ItemType Directory -Path $target -Force | Out-Null
$temporary = Join-Path $target ("yt-dlp-{0}.tmp" -f [Guid]::NewGuid())
try {
    Invoke-WebRequest -UseBasicParsing $asset.browser_download_url -OutFile $temporary
    if ((Get-FileHash -LiteralPath $temporary -Algorithm SHA256).Hash -ne $asset.digest.Substring(7)) {
        throw 'yt-dlp checksum mismatch.'
    }
    Move-Item -LiteralPath $temporary -Destination (Join-Path $target 'yt-dlp.exe') -Force
    Write-Output "Installed yt-dlp $($release.tag_name). Build NekoHelper to copy it into the app directory."
}
finally {
    if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
}
