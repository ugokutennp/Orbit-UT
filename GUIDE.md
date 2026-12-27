# Orbit UT user guide

[Download and setup](README.md) · [Quick start](GETTING-STARTED.txt) · [Build from source](#build-from-source)

This guide covers the public [Orbit UT 0.5.6 download for Windows 11 x64](https://github.com/ugokutennp/Orbit-UT/releases/tag/v0.5.6) and the current 0.5.7 source build.

> [!WARNING]
> **By default, exiting Orbit UT sends a power-off command to every connected tracker without asking first.** In 0.5.7, you can [turn this off](#exit-behavior). If Orbit UT cannot confirm shutdown, it asks whether to exit anyway.

The window’s close button exits by default. To keep tracking during play, minimize the window or enable **Settings → Orbit UT → Minimize to the system tray on close** and select **Save**. Click the tray icon to restore the window or right-click it to open or exit. [OSC](#osc) continues while minimized or in the tray.

## SteamVR dashboard

Start `Orbit.exe` and SteamVR in either order. Orbit UT adds its icon to the SteamVR dashboard bar automatically. Select it to open the panel. [Startup registration](#steamvr-startup) is optional.

**Trackers** shows up to five devices, including battery levels, tracking and map status, and the current master. Select **Find** to flash a tracker’s LED. Select **Power off** or **Power off all** and confirm in VR. If the target devices change, Orbit UT cancels the confirmation. Use **Start server** if the tracker server is stopped.

**Live** shows the same tracker models and floor height as the desktop app. Point at the scene and drag with the trigger to rotate, or scroll to zoom. **Top** and **Fit all** change only the VR camera. [Set floor](#set-the-floor) updates both views and OSC. Only trackers with valid poses appear. If a model is missing, the tracker number marks its position.

**[OSC](#osc-in-vr)** shows the destination, tracker routes and sending status. You can start or stop sending from the headset on the first run. Use the PC to change the destination.

| Trackers | OSC |
| --- | --- |
| ![Battery levels, map status and power controls for simulated trackers](docs/steamvr-trackers.png) | ![Simulated OSC routes for two tracking devices](docs/steamvr-osc.png) |


The dashboard renders directly from tracker data and follows the desktop setting for serial suffixes. It works when Orbit UT is minimized or in the tray. Leaving **Live** or hiding the dashboard stops updates to the VR scene. Desktop Live and OSC can continue independently.

### Try the dashboard without trackers

Double-click `Orbit.Dashboard.exe` for a desktop demo without SteamVR. For a headset demo, run `Orbit.exe --demo` with SteamVR. Both demos simulate device controls and OSC without sending hardware commands or OSC packets. **Reset demo** brings the simulated trackers back after a power-off.

SteamVR can show only one Orbit UT panel at a time. Close the headset demo before switching to real devices. If an earlier version of Orbit UT is already running, opening a new version restores the existing window. **Exiting 0.5.6 powers off connected trackers.**

## Trackers

Turn on a paired tracker and select its row to see details. Use **Find** to flash its LED, **Power off** to turn it off, or **Power off all** to turn off every connected tracker. Orbit UT disables these controls when VIVE Hub is running or it cannot identify the targets reliably.

The individual and group power buttons still need hardware testing. Check the LEDs to confirm shutdown. The status display relies on logs and can lag behind the devices.

| Status | Meaning |
| --- | --- |
| Paired | The tracker is registered. |
| Searching | The dongle is waiting for a connection. |
| Linked · Waiting for data | The wireless link is up. Orbit UT is waiting for the tracker server. |
| Connected · No pose | The tracker is communicating, but the server has no valid position and orientation yet. |
| Tracking | The HTC server reports tracking. Check SteamVR separately if you use it. |
| — in the battery field | No battery reading is available yet. |

If a tracker stays on **Searching**, keep Orbit UT open, hold its power button for five seconds to turn it off, then press for one second to turn it back on. See [HTC's restart instructions](https://www.vive.com/us/support/ultimate-tracker/faq/restart-tracker.html).

## Live

Live shows the position and orientation of up to five trackers. It works without SteamVR or a USB map scan. Drag to rotate, right-drag to pan and scroll to zoom. **Top** looks straight down. **Fit all** brings every tracked device into view. The models stay at 1× physical scale in the scene as the camera moves.

### Set the floor

1. Place one tracked device on the floor. Make sure the other tracked devices are higher.
2. Select **Live → Set floor** in VR or on the PC. The desktop view shows the source tracker and grid spacing in the lower-left corner.
3. Pick up the tracker. The grid stays in place. To reset the height, repeat the first two steps.

Orbit UT uses the lowest tracked position at the instant you select **Set floor**. Both Live views share that height, and [OSC](#osc) uses it as zero immediately, even while sending. Orbit UT does not compensate for tracker thickness. HTC settings and SteamVR calibration stay unchanged.

The height survives camera changes, **Fit all**, tab changes and minimization. Restarting Orbit UT or the tracker server, or opening HTC map setup, clears it. Before you set a height, **Reference grid** helps show depth. When the camera resets, Orbit UT places this grid 11.5–26 cm below the lowest tracker.

### Tracking and rendering

Desktop Live, VR Live and OSC share a connection to HTC's local `TrackerNamedPipe` and discard samples older than 750 ms. Leaving desktop Live or minimizing Orbit UT stops desktop rendering and releases its graphics resources. The connection stays open while VR Live or OSC needs it. HTC updates may change this undocumented interface.

The Direct3D 11 renderer uses a WinUI 3 `SwapChainPanel` and targets 60 fps. The counter measures frames successfully presented per second. The tracker server can send position updates at a different rate. Orbit UT loads the models and textures from the installed HTC driver. If they are unavailable, numbered labels still show the positions.

Try `Orbit.exe --demo --live` to view simulated poses.

## OSC

Orbit UT can send positions and rotations directly to VRChat or another Open Sound Control (OSC) receiver without SteamVR. Sending is off at every launch. Opening the OSC page sends no packets. The dashboard demo simulates sending.

1. Enable OSC in VRChat's Action Menu. See [VRChat's OSC tracker guide](https://docs.vrchat.com/docs/osc-trackers).
2. Optionally use **Live → Set floor** to choose zero height before calibration.
3. Open **OSC**. For VRChat on this PC, keep the default IPv4 address `127.0.0.1` (localhost) and UDP port `9000`. For another device, enter its private LAN IPv4 address and listening port (1–65535). **UDP traffic is unencrypted.** Use a trusted network and check the destination before sending.
4. Select **Start sending**. Check the active tracker numbers and routes, then calibrate full-body tracking in VRChat. Orbit UT does not automatically align your trackers with your headset.

Sending continues across tabs and while minimized, including in the tray. It pauses during HTC map setup and map transfers. Select **Stop sending** to end the stream or change the destination. Exiting Orbit UT always stops sending, regardless of the [power-off setting](#exit-behavior).

### OSC in VR

Open **OSC** next to **Trackers** and **Live**. On first launch, the destination defaults to `127.0.0.1:9000`. Check the destination, select **Start sending** and review the routes and status in VR. The headset and desktop control the same stream. **Stop sending** remains available during tracker operations.

To change the address or port, stop sending and edit the destination on the PC. Starting from VR is disabled until you select **Start sending** on the PC to use the new destination or undo the edits. Orbit UT saves the destination locally when sending starts. On the next launch the address and port are ready, but sending stays off.

| VR status | Meaning |
| --- | --- |
| Off | The sender is stopped. This is the default at every launch. |
| Waiting for tracking | The sender is running but has no fresh, confirmed poses. |
| Sending N trackers | Orbit UT sent packets for this many trackers. UDP does not confirm delivery. |
| Check PC | Review the destination on the PC. Start sending there to accept edits, or undo them. |
| Send failed | Check the error on the PC’s OSC page. |

These statuses describe the local sender. Check the receiving app to confirm packets arrived.

### Check reception without VRChat

The optional [OSC monitor](tools/orbit_osc_watch.py) uses the Python 3.8+ standard library. Save the script and run `python orbit_osc_watch.py` from its folder. In Orbit UT, set **OSC** to `127.0.0.1` on port `9001` and select **Start sending** with at least one tracker tracking.

The terminal shows the latest position in meters and rotation in degrees twice a second. The monitor listens only on this PC. It neither forwards poses nor controls hardware. Press **Ctrl+C** to close the monitor and **Stop sending** in Orbit UT to stop transmission. Restore port `9000` if you switch back to VRChat's default receiver.

### Tracker messages

Each tracker uses its displayed number `N` (1–5). Orbit UT sends two messages per tracked device, each with three floating-point values in Unity coordinates.

| OSC address | Values |
| --- | --- |
| `/tracking/trackers/N/position` | `(X, Y − floor height, −Z)` in meters. The height offset is zero until you use **Set floor**. The automatic reference grid adds no offset. |
| `/tracking/trackers/N/rotation` | Euler angles `(X, Y, Z)` in degrees, applied in Unity's Z–X–Y order. |

OSC output runs independently of the Live frame rate. You can try the controls with `Orbit.exe --demo --osc` without sending data.

## Pairing

Each registered slot shows a tracker name and, when available, a product photo from the local VIVE Hub installation (`Icon_OET.png`). The tracker number appears in place of a missing photo. **Connected** marks an active link, **Offline** means the registration remains, and **Available** identifies a confirmed free slot. Slot order can differ from tracker numbers. Select a tracker for details or use **Trackers → Find** to flash its LED.

**Adding a tracker still needs hardware testing.** Orbit UT uses one confirmed free slot at a time. It cannot remove pairings.

1. Close VIVE Hub, connect a single dongle and turn on the tracker you want to add.
2. Select **Start pairing**. Within 60 seconds, hold the tracker's power button for two seconds until the LED flashes blue.
3. Stay on Pairing and wait for **Just paired**. Leaving the page stops the search. Completed pairings remain intact.

If pairing fails, exit Orbit UT and follow [HTC's pairing instructions](https://www.vive.com/us/support/ultimate-tracker/category_howto/pairing-ultimate-tracker-with-the-dongle.html).

## Tracking map

Check the current master tracker and synchronization status here. HTC's server chooses the master that shares the map. The saved map stays in memory when you switch tabs. Live uses a separate coordinate space.

### Inspect a saved map

- **Scan USB** reads an existing diagnostic report from one powered tracker connected by a USB data cable. The report may predate the current map.
- **More → Save map…** saves the displayed map as an `.orbitmap` file. Choose a location and a name. The suggested name includes the save date and time. This action needs no USB connection and runs no diagnostics.
- **More → Open local map…** opens an Orbit UT snapshot, an HTC `.tgz` report or a single `map_<number>.db` file. If a report contains several maps, open the individual database you want.
- **More → Create fresh report** asks for confirmation before starting HTC diagnostics. This can interrupt tracking, replace an earlier report and change debug logging. It can take several minutes. **Cancel** stops Orbit UT from waiting, but the tracker may continue generating the report.

The snapshot preserves all loaded landmarks, their observation counts, camera positions and gravity alignment, even when the viewer draws only a subset. It excludes images, device identifiers, logs, PC scan scores and live poses. Orbit UT opens these files for viewing only. They cannot restore a map to a tracker. **Clear view** leaves saved files intact.

> [!CAUTION]
> Snapshots can reveal room layout. HTC reports may also contain room images and device identifiers. Keep both out of public bug reports.

Orbit UT uses HTC's copy of ADB to make a temporary copy on the PC. It reads landmarks, keyframes and gravity using `System.Formats.Tar` and Windows `winsqlite3`. It skips image databases and deletes the temporary copy after processing. **More → Clear view** or exiting Orbit UT releases the point cloud from memory.

Drag to rotate, right-drag to pan and scroll to zoom. **Top** looks down, **Fit** recenters the map and **Keyframes** shows camera positions. A point's color indicates how often the tracker observed it. Select a point to see its count. These counts alone cannot establish accuracy or identify blind spots. Above 40,000 points, the viewer draws a subset and uses all points for statistics.

Try `Orbit.exe --demo --map` to inspect a synthetic map without accessing a tracker.

### Read PC scan quality

**Refresh** reloads the date and scores from HTC's last saved scan. S1–S8 follow HTC's scan order, each scored out of 100. The records do not establish compass directions or a match to the USB map.

Orbit UT uses the latest session with confirmed tracking from the last 14 days of logs. It counts tracking-loss notifications after tracking began and calculates the median sync time from complete start and finish records. Missing times are excluded.

### Create a map with HTC setup

Connect the dongle and at least one paired tracker. Select **Open setup** and confirm to launch HTC's `ViveUTTrackerSetup\tracker_setup.exe` directly. A tracker LED may flash and tracking may pause. Keep Orbit UT running until setup closes. Manual exit, power controls, Find and pairing are unavailable during setup. In 0.5.7, automatic exit with SteamVR waits for setup to finish.

**To keep the existing map, close the first setup screen without pressing the flashing tracker's power button.** Pressing the button can start a scan that replaces your map. HTC's setup window handles scanning and saving.

With tracker server 1.2.7 and HTC Setup 1.0.12.0, testing covered launch, device detection and closing before a scan. Scanning and saving still need hardware testing. If setup fails to open, exit Orbit UT and follow [HTC's map creation guide](https://www.vive.com/us/support/ultimate-tracker/category_howto/creating-a-tracking-map.html).

## Settings

Choose the theme, acrylic background, always-on-top behavior, server startup and tray options, then select **Save**. You can show the last four characters of serial numbers beside tracker names in Trackers and below names in Pairing. The device details always show the full serial number.

Close VIVE Hub before saving **Power frequency** (50 or 60 Hz) or **Auto sleep** (three minutes of inactivity). Both take effect the next time the tracker server starts. See [HTC's power settings](https://www.vive.com/us/support/ultimate-tracker/category_howto/setting-power-frequency-and-auto-sleep-options.html).

### Exit behavior

In 0.5.7, **Settings → Orbit UT → Power off connected trackers on exit** is checked by default, including on upgrade from 0.5.6. Clear it and select **Save** to exit without sending a power command. This applies to exits from the window, the tray menu and [SteamVR startup](#steamvr-startup). Minimizing or hiding the window keeps Orbit UT running.

### SteamVR startup

Select **Settings → SteamVR startup → Register** to add Orbit UT to SteamVR's startup overlay apps and enable automatic startup. **Remove** deletes the entry. Both actions apply immediately, even without **Save**. SteamVR must be installed and set up on this PC. Demo mode disables these buttons.

In 0.5.7, **only a copy launched through SteamVR startup exits with SteamVR**. When the SteamVR server stops, Orbit UT waits five seconds before exiting, even in the tray. If map setup or another operation is in progress, it waits for that work to finish. The saved [power-off setting](#exit-behavior) applies.

Orbit UT stays open if you started it manually, Windows launched it at sign-in or it was already running when SteamVR started. You can turn automatic startup off in SteamVR and keep the registration. Reopen Settings to check its status.

**After upgrading**, open 0.5.7 once to refresh the registered launcher. If you use a custom launcher or moved the app, choose **Remove** and then **Register** in the new copy. To use automatic exit next time, exit the manually opened copy before starting SteamVR.

Orbit UT uses OpenVR's application registration API. It keeps a launcher and a manifest in `%LOCALAPPDATA%\OrbitTracker\SteamVR`. Keep releases in their original `Orbit-UT-x.y.z-win-x64` folders side by side in a trusted local directory to start the newest complete version. If you renamed the folder, the launcher uses that specific copy. Select **Remove** before uninstalling or moving to a different location, then register again from the new location if needed.

## Local data and compatibility

- Orbit UT can start HTC's `ViveTrackerServer.exe` directly. If VIVE Hub or a tracker server is already running, Orbit UT avoids starting a second server. A server started by Orbit UT stops with it. Orbit UT never force-quits external processes.
- The app reads registration data and server and dongle logs under `%ProgramData%\HTC\ViveSoftware\ViveUltimateTracker`. It does not upload these logs or maps.
- Tracker settings live in the JSON file `config\Config.ini` under that folder. Orbit UT preserves unrelated fields, backs up the previous file as `Config.ini.orbit.bak` and cancels the save if the file changed since it was read.
- Orbit UT stores its preferences in `%LOCALAPPDATA%\OrbitTracker\settings.json`. The last successful OSC destination is saved locally. Keep it private when reporting issues.
- HTC updates can affect compatibility. Exit Orbit UT and use HTC's official tools for firmware updates.

## Build from source

On Windows x64, install the .NET 10 SDK, PowerShell 7.2 or later, Visual Studio C++ x64 build tools with C++20 support and the Windows 11 SDK with C++/WinRT headers and `fxc`. Run these commands from the repository root in PowerShell 7.

```powershell
.\build.ps1
.\artifacts\Orbit-UT-win-x64\Orbit.exe --demo
```

The first restore needs access to NuGet.org. The script restores locked dependencies, runs tests with synthetic data, builds the renderer through `tools/Build-Scene.ps1` and publishes an x64 folder with the .NET and Windows App SDK runtimes. The native dashboard build runs `tests/DashboardTests.cpp` through `tools/Build-Dashboard.ps1`. Choose an empty destination for a second build.

```powershell
.\build.ps1 -Destination .\artifacts\second-build
dotnet run --project tests\Orbit.Core.Tests -c Release
```

`Orbit.slnx` includes the WinUI application, core library and tests. The default tests leave hardware alone. To print aggregate counts from the running system, use `dotnet run --project tests\Orbit.Core.Tests -c Release -- --live`.

The build uses [Valve’s OpenVR header](src/Orbit.Dashboard/vendor/openvr.h) under its [own license](src/Orbit.Dashboard/vendor/LICENSE). SteamVR supplies the runtime on the user’s PC. Keep the `Notices` folder and [third-party notices](THIRD-PARTY.md) with the build when redistributing it.

The radar icon in [tools/Orbit.svg](tools/Orbit.svg) uses a 48 × 48 grid based on [Microsoft's app icon guidance](https://learn.microsoft.com/en-us/windows/apps/design/iconography/app-icon-design). Standard builds use the included PNG and ICO. To regenerate them, install Inkscape and run `.\tools\RenderIcon.ps1`. Use `-Inkscape` to specify a custom path to `inkscape.com`. The script produces a transparent title-bar PNG and an ICO containing 15 sizes from 16 to 256 pixels.

## Implementation references

- [Windows HID reports](https://learn.microsoft.com/windows-hardware/drivers/ddi/hidsdi/nf-hidsdi-hidd_setfeature) and [dongle packet format](https://github.com/neon-izm/ViveUltimateTrackerWithoutHmdUnity/blob/main/Assets/ViveUltimateTrackerStandalone/Runtime/Scripts/IO/DongleHidClient.cs)
- [Per-tracker power control](https://github.com/mgschwan/ViveUltimateTrackerMobile/blob/main/android/app/src/main/java/io/xrworkout/htctrackerdongle/HidBridge.java) and [LED identification command](https://github.com/citrand/Vive_Ultimate_tracker_Wifi_Solution/blob/main/server/utk_keepalive_server.py)
- [OpenUT pairing notes](https://github.com/Rytaryu/OpenUT/blob/main/docs/design/k5-pairing.md#L142-L154) and [dongle status reports](https://github.com/Rytaryu/OpenUT/blob/main/crates/openut-dongle/src/decode/rf_status.rs)
- [USB diagnostic report and map format](https://github.com/uzugu/vive-ultimate-linux/blob/main/docs/re/vivehub-map-format.md)
