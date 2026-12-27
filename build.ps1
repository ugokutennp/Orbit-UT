#requires -Version 7.2
[CmdletBinding()]
param([string] $Destination = (Join-Path $PSScriptRoot 'artifacts\Orbit-UT-win-x64'))

$ErrorActionPreference = 'Stop'
function Invoke-OrbitDotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet exited with $LASTEXITCODE" }
}

$destinationPath = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $destinationPath) {
    if (Get-ChildItem -LiteralPath $destinationPath -Force) {
        throw 'Use a new or empty -Destination to avoid mixing files from previous builds.'
    }
}

Push-Location $PSScriptRoot
try {
    $app = 'src\Orbit\Orbit.csproj'
    $tests = 'tests\Orbit.Core.Tests\Orbit.Core.Tests.csproj'
    $common = @('-c', 'Release', '-m:1', '--disable-build-servers', '-p:UseSharedCompilation=false')
    Invoke-OrbitDotnet restore $app --locked-mode --configfile NuGet.Config --disable-parallel '-m:1'
    Invoke-OrbitDotnet build $tests @common
    Invoke-OrbitDotnet run --project $tests -c Release --no-build
    Invoke-OrbitDotnet publish $app @common --no-restore '-p:Platform=x64' '-p:DebugType=None' '-p:DebugSymbols=false' -o $destinationPath

    $assets = Get-Content -LiteralPath src\Orbit\obj\project.assets.json -Raw | ConvertFrom-Json -AsHashtable
    $packages = @($assets.libraries.Keys | Where-Object { $_ -match '^Microsoft\.(WindowsAppSDK\.|Web\.WebView2/)' })
    foreach ($framework in $assets.project.frameworks.Values) {
        foreach ($pack in $framework.downloadDependencies) {
            if ($pack.name -eq 'Microsoft.NETCore.App.Runtime.win-x64') {
                $packages += "$($pack.name)/$($pack.version.TrimStart('[').Split(',')[0])"
            }
        }
    }
    foreach ($name in $packages) {
        $folder = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $name.ToLowerInvariant() } |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (!$folder) { throw "Package directory missing for $name" }
        $noticeDir = Join-Path $destinationPath ('Notices\' + $name.Replace('/','-'))
        New-Item -Path $noticeDir -ItemType Directory -Force | Out-Null
        Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Name -match 'license|notice' } |
            Copy-Item -Destination $noticeDir
    }
    Copy-Item -LiteralPath '.\GETTING-STARTED.txt','.\LICENSE','.\THIRD-PARTY.md' -Destination $destinationPath
    foreach ($required in 'Orbit.exe','OrbitLatest.exe','Orbit.dll','Orbit.Core.dll','Assets\Orbit.ico','Assets\Orbit.png','Orbit.pri','App.xbf','MainWindow.xbf','TrackerRow.xbf','SettingsPage.xbf','PairingTile.xbf','TrackerPicture.xbf','Microsoft.UI.Xaml.dll') {
        if (!(Test-Path -LiteralPath (Join-Path $destinationPath $required))) { throw "Missing $required" }
    }
    if (!(Test-Path -LiteralPath (Join-Path $destinationPath 'MapView.xbf'))) { throw 'Missing MapView.xbf' }
    foreach ($file in 'LiveView.xbf','OscPage.xbf','Orbit.Scene.dll','Orbit.Dashboard.exe','Assets\OrbitDashboard.png','Notices\openvr\LICENSE','GETTING-STARTED.txt','LICENSE','THIRD-PARTY.md') {
        if (!(Test-Path -LiteralPath (Join-Path $destinationPath $file))) { throw "Missing $file" }
    }
    $releaseVersion = ([xml](Get-Content -LiteralPath $app -Raw)).Project.PropertyGroup.Version
    foreach ($file in 'Orbit.exe','Orbit.dll') {
        $product = (Get-Item -LiteralPath (Join-Path $destinationPath $file)).VersionInfo
        if ($product.ProductName -ne 'Orbit UT' -or $product.ProductVersion -ne $releaseVersion) {
            throw "$file cannot be selected by OrbitLatest. Expected Orbit UT $releaseVersion."
        }
    }
    Write-Host "Ready: $destinationPath"
}
finally { Pop-Location }
