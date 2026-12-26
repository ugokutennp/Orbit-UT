#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Icon,
    [string] $Destination = (Join-Path $PSScriptRoot 'OrbitLatest.exe')
)

$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$iconFile = (Resolve-Path -LiteralPath $Icon).Path
$code = Join-Path $PSScriptRoot 'OrbitLatest.cs'
& $csc /nologo /target:winexe /platform:x64 /optimize+ /warnaserror "/win32icon:$iconFile" "/out:$Destination" /reference:System.IO.Compression.dll /reference:System.Windows.Forms.dll $code
if ($LASTEXITCODE) { throw "Build failed ($LASTEXITCODE)" }
