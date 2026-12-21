param([string]$Python = 'python')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$build = Join-Path $root '.tools/shazam-build'
$venv = Join-Path $build 'venv/Scripts/python.exe'
if (!(Test-Path -LiteralPath $venv)) {
    & $Python -m venv (Join-Path $build 'venv')
    if ($LASTEXITCODE -ne 0) { throw 'Could not create the Shazam build environment.' }
}
& $venv -m pip install 'shazamio==0.9.0' 'pyinstaller==6.20.0'
if ($LASTEXITCODE -ne 0) { throw 'Could not install Shazam build dependencies.' }
& $venv -m PyInstaller --noconfirm --onedir --name recognize-music `
    --collect-all shazamio_core --copy-metadata shazamio `
    --specpath $build --workpath (Join-Path $build 'work') `
    --distpath (Join-Path $root '.tools/shazam') (Join-Path $PSScriptRoot 'recognize-music.py')
if ($LASTEXITCODE -ne 0) { throw 'Could not package the Shazam helper.' }
