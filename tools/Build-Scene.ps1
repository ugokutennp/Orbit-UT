#requires -Version 7.2
param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
[IO.Directory]::CreateDirectory($target) | Out-Null
$source = Join-Path $PSScriptRoot '..\src\Orbit.Scene'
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
    (Test-Path -LiteralPath "$kit\bin\$($_.Name)\x64\fxc.exe") -and (Test-Path -LiteralPath "$kit\Lib\$($_.Name)\um\x64\d3d11.lib")
} | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1).Name
if (!$version) { throw 'Install the Windows 10 or 11 SDK with fxc.' }
Push-Location $target
try {
    foreach($entry in 'RoomVS','RoomPS','BodyVS','BodyPS'){
        $profile = if($entry.EndsWith('VS')){ 'vs_5_0' } else { 'ps_5_0' }
        & "$kit\bin\$version\x64\fxc.exe" /nologo /O3 /T $profile /E $entry /Fh "$entry.h" /Vn "s$entry" "$source\Scene.hlsl"
        if ($LASTEXITCODE -ne 0) { throw "Shader compilation failed for $entry" }
    }
    $sdk = "$kit\Include\$version"
    $inc = @("/I$target", "/I$vc\include", "/I$sdk\um", "/I$sdk\shared", "/I$sdk\ucrt", "/I$sdk\winrt")
    $libs = @("/LIBPATH:$vc\lib\x64", "/LIBPATH:$kit\Lib\$version\um\x64", "/LIBPATH:$kit\Lib\$version\ucrt\x64")
    & "$vc\bin\Hostx64\x64\cl.exe" /nologo /LD /W4 /std:c++17 /utf-8 /O2 /MT /EHsc /DUNICODE /D_UNICODE /DNOMINMAX @inc "$source\Scene.cpp" /link @libs /OUT:Orbit.Scene.dll /INCREMENTAL:NO /OPT:REF /OPT:ICF d3d11.lib dxgi.lib
    if ($LASTEXITCODE -ne 0) { throw 'Orbit.Scene build failed.' }
} finally { Pop-Location }
