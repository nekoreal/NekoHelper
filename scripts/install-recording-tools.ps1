$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = '8.0.1'
$build = "ffmpeg-$version-essentials_build"
$artifacts = Join-Path $root 'artifacts'
New-Item -ItemType Directory -Force $artifacts | Out-Null
$zip = Join-Path $artifacts "$build.zip"
if (-not (Test-Path -LiteralPath $zip -PathType Leaf)) {
    & curl.exe -fsSL --retry 3 "https://github.com/GyanD/codexffmpeg/releases/download/$version/$build.zip" -o "$zip.partial"
    if ($LASTEXITCODE) { throw 'FFmpeg download failed.' }
    Move-Item -LiteralPath "$zip.partial" -Destination $zip
}
if ((Get-FileHash -LiteralPath $zip).Hash -ne 'E2AAEAA0FDBC397D4794828086424D4AAA2102CEF1FB6874F6FFD29C0B88B673') {
    throw 'Unexpected FFmpeg archive checksum.'
}
$destination = New-Item -ItemType Directory -Force (Join-Path $root '.tools/recording-release')
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    foreach ($entryName in 'bin/ffmpeg.exe', 'LICENSE', 'README.txt') {
        $entry = $archive.GetEntry("$build/$entryName")
        if (-not $entry) { throw "Missing FFmpeg archive entry: $entryName" }
        $target = Join-Path $destination.FullName $entry.Name
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
    }
}
finally {
    $archive.Dispose()
}