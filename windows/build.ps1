param([string]$Out = "$PSScriptRoot\..\build\Lumiglide")
$ErrorActionPreference='Stop'
$f="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
if(!(Test-Path "$PSScriptRoot\app.ico")){ & "$PSScriptRoot\icon.ps1" "$PSScriptRoot\app.ico" }
& "$f\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ "/out:$Out\Lumiglide.exe" "/win32icon:$PSScriptRoot\app.ico" "/win32manifest:$PSScriptRoot\app.manifest" "/resource:$PSScriptRoot\ui.xaml,ui.xaml" "/r:$f\WPF\PresentationFramework.dll" "/r:$f\WPF\PresentationCore.dll" "/r:$f\WPF\WindowsBase.dll" /r:System.Xaml.dll /r:System.Web.Extensions.dll "$PSScriptRoot\App.cs" "$PSScriptRoot\Mpv.cs" "$PSScriptRoot\Motion.cs" "$PSScriptRoot\Export.cs"
if($LASTEXITCODE){ exit 1 }; "Built $Out\Lumiglide.exe"
