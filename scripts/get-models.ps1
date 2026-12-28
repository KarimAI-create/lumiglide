param([Parameter(Mandatory)]$To)
$ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'
foreach ($l in Get-Content "$PSScriptRoot\models.sha256") {
  $h, $n = $l -split '  '; $f = Join-Path $To $n; $null = New-Item -ItemType Directory -Force (Split-Path $f)
  Invoke-WebRequest "https://raw.githubusercontent.com/styler00dollar/VapourSynth-RIFE-ncnn-Vulkan/master/models/$n" -OutFile $f -UseBasicParsing
  if ((Get-FileHash $f -Algorithm SHA256).Hash.ToLower() -ne $h) { throw "Hash mismatch for model $n" }
}
