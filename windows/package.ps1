# Builds the portable ZIP and the installer from pinned, hash-checked components.
$ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'
$root = Split-Path $PSScriptRoot; $b = "$root\build"; $dl = "$b\dl"; $x = "$b\x"; $app = "$b\Lumiglide"; $dist = "$root\dist"
$null = New-Item -ItemType Directory -Force $dl, $x, $app, $dist
$tar = "$env:WINDIR\System32\tar.exe"
function Get-Part($url, $sha, $name) {
  $f = "$dl\$name"
  if (!(Test-Path $f)) { Invoke-WebRequest $url -OutFile $f -UseBasicParsing }
  $h = (Get-FileHash $f -Algorithm SHA256).Hash.ToLower()
  if ($h -ne $sha) { throw "Hash mismatch for ${name}: $h" }
  "ok $name" | Out-Host; $f
}
# Older Windows versions cannot unpack 7z files with tar, so prefer 7-Zip when it is there.
$7z = "$env:ProgramFiles\7-Zip\7z.exe"
function Expand-Part($f, $to) { $null = New-Item -ItemType Directory -Force $to; if ((Test-Path $7z) -and $f -like '*.7z') { & $7z x $f "-o$to" -y | Out-Null } else { & $tar -xf $f -C $to }; if ($LASTEXITCODE) { throw "Could not unpack $f" } }
function Get-Wheel($pkg, $ver, $match) {
  $u = (Invoke-RestMethod "https://pypi.org/pypi/$pkg/$ver/json").urls | Where-Object { $_.filename -match $match } | Select-Object -First 1
  Get-Part $u.url $u.digests.sha256 $u.filename
}
$gh = 'https://github.com'
$rife = "$gh/styler00dollar/VapourSynth-RIFE-ncnn-Vulkan"
Expand-Part (Get-Part "$gh/shinchiro/mpv-winbuild-cmake/releases/download/20261210/mpv-x86_64-20261210-git-afd386480c.7z" 'f91b579ecbbf620c7dcd4de100e5a79589fb5ea224e9d2e95c78c792d5eea63a' 'mpv.7z') "$x\mpv"
$e = "$app\engine"; $py = "$e\python"; $site = "$py\Lib\site-packages"; $vs = "$site\vapoursynth"
Expand-Part (Get-Part 'https://www.python.org/ftp/python/3.13.11/python-3.13.11-embed-amd64.zip' '1ec066fb61ba5e8c73e29e048cd07c26850f74585e3a116005135b31b8004890' 'python.zip') $py
Expand-Part (Get-Wheel 'vapoursynth' '83' 'cp312-abi3-win_amd64') $site
Expand-Part (Get-Wheel 'vapoursynth-mvtools' '29' 'win_amd64') $site
Remove-Item "$vs\*.pdb"
Copy-Item "$x\mpv\mpv.exe", "$x\mpv\mpv.com", "$x\mpv\d3dcompiler_43.dll" $e
Set-Content "$py\python313._pth" "python313.zip`n.`nLib\site-packages`nimport site" -Encoding ascii
$null = New-Item -ItemType Directory -Force "$vs\plugins\rife\models"
Copy-Item (Get-Part "$rife/releases/download/r9_mod_v33/librife_windows_x86-64.dll" '36a25b471be88e6f915320c818022dc8657dd9beac22a8c3158bd7f4260cc410' 'librife.dll') "$vs\plugins\rife\librife.dll"
& "$root\scripts\get-models.ps1" "$vs\plugins\rife\models"
Copy-Item (Get-Part "$gh/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp.exe" '4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6' 'yt-dlp.exe') $e
# Microsoft's redistributable runtime, so nothing has to be installed first.
foreach ($d in 'msvcp140', 'msvcp140_atomic_wait', 'vcruntime140', 'vcruntime140_1', 'vcomp140') { Copy-Item "$env:WINDIR\System32\$d.dll" $e }
foreach ($d in 'msvcp140', 'msvcp140_atomic_wait', 'vcomp140') { Copy-Item "$env:WINDIR\System32\$d.dll" $py }
Copy-Item "$root\engine\*" $e; Copy-Item "$PSScriptRoot\README.txt" $app
Copy-Item "$root\licenses" $app -Recurse -Force
& "$PSScriptRoot\build.ps1" -Out $app
$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 7\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
& $tar -a -cf "$dist\Lumiglide-Windows-Portable.zip" --exclude=__pycache__ -C $b Lumiglide; if ($LASTEXITCODE) { throw 'zip failed' }
if ($iscc) { & $iscc /Q "/O$dist" "$PSScriptRoot\setup.iss"; if ($LASTEXITCODE) { throw 'installer failed' } } else { throw 'Inno Setup was not found' }
Get-ChildItem $dist
