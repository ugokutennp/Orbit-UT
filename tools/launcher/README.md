# Orbit Latest

Orbit Latest opens a local Windows x64 release of Orbit UT. It works offline and exits after launching the app. Each Orbit UT build includes a copy of `OrbitLatest.exe`.

## Set up the launcher

1. Copy `OrbitLatest.exe` to a folder you control.
2. Extract each release ZIP into that folder. Keep the versioned folder name so the launcher can find the executable, for example `Orbit-UT-0.5.4-win-x64\Orbit.exe`.
3. Run `OrbitLatest.exe`. If Orbit UT is already running, the launcher brings its window to the front. After an update, the new version opens the next time you start Orbit UT.

To include another release folder, create `Releases.txt` next to `OrbitLatest.exe`. Put the absolute path to the folder containing the versioned releases on a single line. Use a trusted folder on a fixed local drive.

The launcher compares version numbers and selects the highest complete release. If both folders have the same version, the copy next to the launcher takes precedence. Older `OrbitTracker-*` releases are also supported.

The launcher checks the application version and required files, including `GETTING-STARTED.txt` for Orbit UT. If the matching ZIP is present, it also checks the extracted file names and sizes against the archive. These checks detect incomplete extractions. The launcher does not extract ZIPs or verify the publisher or signature.

## Use a portable folder

For a custom folder name, put the absolute path to `Orbit.exe` on a single line in `Releases.txt`, for example `C:\Apps\Orbit UT\Orbit.exe`. Use a fixed local drive and omit quotes. This selects only that installation. The launcher checks that `Orbit.exe` and `Orbit.dll` are regular files with matching Orbit UT product versions. If either one is missing or invalid, the launcher stops without scanning other folders.

SteamVR registration uses a separate launcher and `Releases.txt` in `%LOCALAPPDATA%\OrbitTracker\SteamVR`. An existing Windows startup shortcut can keep its own launcher settings.

## Command-line options

- `--startup` leaves an existing window alone and suppresses launcher error dialogs. The launcher forwards this flag to Orbit UT so that simultaneous startup attempts also leave the window alone.
- `--resolve` prints the selected executable path and exits without opening Orbit UT. In PowerShell, run `& .\OrbitLatest.exe --resolve | Out-String`.

## Build

The launcher uses the .NET Framework 4.8 C# compiler on Windows. Run this command in PowerShell from `tools\launcher`.

```powershell
.\Build.ps1 -Icon ..\..\src\Orbit\Assets\Orbit.ico
```

## Disable startup

If you added a startup shortcut, go to **Settings → Apps → Startup** and turn off **Orbit UT**. To remove the shortcut, press **Windows + R**, enter `shell:startup`, and delete the Orbit UT shortcut.
