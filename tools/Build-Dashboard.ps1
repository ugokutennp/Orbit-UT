#requires -Version 7.2
param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
[IO.Directory]::CreateDirectory($target) | Out-Null
$source = Join-Path $PSScriptRoot '..\src\Orbit.Dashboard'
$x86 = [Environment]::GetFolderPath('ProgramFilesX86')
$vswhere = Join-Path $x86 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Install Visual Studio C++ build tools for x64.' }
$tools = Get-ChildItem -LiteralPath "$vs\VC\Tools\MSVC" -Directory |
    Where-Object { Test-Path -LiteralPath "$($_.FullName)\bin\Hostx64\x64\cl.exe" } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$vc = $tools.FullName
$kit = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots').KitsRoot10
$version = (Get-ChildItem -LiteralPath "$kit\Include" -Directory | Where-Object {
    (Test-Path -LiteralPath "$kit\Include\$($_.Name)\cppwinrt\winrt\base.h") -and (Test-Path -LiteralPath "$kit\Lib\$($_.Name)\um\x64\d3d11.lib")
} | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1).Name
if (!$version) { throw 'Install the Windows 11 SDK including C++/WinRT headers.' }
Push-Location $target
try {
    $sdk = "$kit\Include\$version"
    $inc = @("/I$target", "/I$vc\include", "/I$sdk\um", "/I$sdk\shared", "/I$sdk\ucrt", "/I$sdk\winrt", "/I$sdk\cppwinrt")
    $libs = @("/LIBPATH:$vc\lib\x64", "/LIBPATH:$kit\Lib\$version\um\x64", "/LIBPATH:$kit\Lib\$version\ucrt\x64")
    $sources = @("$source\Dashboard.cpp", "$source\Panel.cpp", "$source\Preview.cpp", "$source\LiveScene.cpp")
    & "$vc\bin\Hostx64\x64\cl.exe" /nologo /W4 /std:c++20 /utf-8 /O2 /MT /EHsc /permissive- /DNOMINMAX @inc "$PSScriptRoot\..\tests\DashboardTests.cpp" /link @libs /OUT:DashboardTests.exe
    if ($LASTEXITCODE -ne 0) { throw 'Dashboard tests could not be built.' }
    & '.\DashboardTests.exe'
    if ($LASTEXITCODE -ne 0) { throw 'Dashboard model tests failed.' }
    & "$vc\bin\Hostx64\x64\cl.exe" /nologo /W4 /std:c++20 /utf-8 /O2 /MT /EHsc /permissive- /DUNICODE /D_UNICODE /DNOMINMAX @inc @sources /link @libs /SUBSYSTEM:WINDOWS /OUT:Orbit.Dashboard.exe /INCREMENTAL:NO /OPT:REF /OPT:ICF d3d11.lib dxgi.lib d2d1.lib dwrite.lib windowscodecs.lib ole32.lib dwmapi.lib user32.lib windowsapp.lib shell32.lib gdi32.lib
    if ($LASTEXITCODE -ne 0) { throw 'Orbit.Dashboard build failed.' }
} finally { Pop-Location }
