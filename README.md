![Orbit UT showing the Trackers page with simulated devices](docs/orbit-ut.png)

# Orbit UT

Check battery levels, locate a tracker by flashing its LED, and view live poses from up to five VIVE Ultimate Trackers. Orbit UT runs on Windows 11 x64 and uses HTC’s installed tracker service. You can leave VIVE Hub closed.

**[Download 0.5.6 pre-release for Windows x64](https://github.com/ugokutennp/Orbit-UT/releases/download/v0.5.6/Orbit-UT-0.5.6-win-x64.zip)** · [Release notes and checksum](https://github.com/ugokutennp/Orbit-UT/releases/tag/v0.5.6) · [User guide](GUIDE.md)

The public 0.5.6 download includes the [SteamVR dashboard](#steamvr-dashboard). The [0.5.7 source build](GUIDE.md#build-from-source) adds [automatic exit with SteamVR](GUIDE.md#steamvr-startup) and a setting to leave trackers powered on when Orbit UT exits.

> [!IMPORTANT]
> **By default, exiting Orbit UT sends a power-off command to every connected tracker.** In 0.5.7, clear **Settings → Orbit UT → Power off connected trackers on exit** and select **Save** to exit without sending that command. To keep Orbit UT running when you press ×, enable **Minimize to the system tray on close** and save.

## Get started

1. Install [HTC’s tracker service and drivers](https://www.vive.com/us/setup/vive-ultimate-tracker/). Development and testing used the 1.2.7 beta service.
2. Close VIVE Hub and connect the VIVE Wireless Dongle.
3. Extract the entire **win-x64 ZIP** and run **Orbit.exe**. The download is unsigned. The .NET and Windows App SDK runtimes are bundled.
4. Turn on your paired trackers. Check their status in **Trackers**. Start SteamVR separately if you use it for play.

To explore the desktop app without hardware, run `Orbit.exe --demo`.

## SteamVR dashboard

Run **Orbit.exe** and start SteamVR in either order. Select **Orbit UT** on the SteamVR dashboard bar. The panel works while the desktop app is minimized or in the tray. [Launching Orbit UT with SteamVR](GUIDE.md#steamvr-startup) is optional.

In 0.5.7, Orbit UT exits five seconds after the SteamVR server stops if SteamVR launched it. It stays open if you started it manually, Windows started it at sign-in or it was already running. After upgrading, open 0.5.7 once to refresh the registered launcher, then exit Orbit UT before your next VR session.

![SteamVR Live showing two simulated trackers and the Set floor, Top and Fit all controls](docs/steamvr-live.png)

- **[Trackers](docs/steamvr-trackers.png)** shows battery and tracking status. Flash an LED or power off devices from the headset.
- **Live** shows tracker positions in 3D. Drag to rotate, scroll to zoom or [set the floor](#set-the-floor) in VR.
- **[OSC](GUIDE.md#osc-in-vr)** shows the destination, tracker routes and sending status. Select **Start sending** to use the default `127.0.0.1:9000` on the first launch, or **Stop sending** to end the stream. Change the address or port on the PC.

For a simulated dashboard, open `Orbit.Dashboard.exe` on the PC or run `Orbit.exe --demo` with SteamVR for a headset demo. Only one Orbit UT dashboard can run in SteamVR at a time. Both demos simulate OSC without sending packets.

## What’s inside

| Page | Features |
| --- | --- |
| **Trackers** | Battery, connection and tracking status, LED identification, individual and group power controls |
| **Live** | Real-time 3D poses at physical scale, a top view, and a floor reference you can set with one tracker |
| **OSC** | Send poses in VRChat’s tracker format to a local app or another device on your network |
| **Pairing** | Registered trackers, available slots and pairing |
| **Tracking map** | Map synchronization, current master, USB import, offline map snapshots, PC scan quality and HTC’s map setup |
| **Settings** | Theme, acrylic, tray and exit behavior, [SteamVR startup](GUIDE.md#steamvr-startup), tracker server startup, power frequency and auto sleep |

### Set the floor

Place one tracked device on the floor with the others higher. Select **Live → Set floor** on the PC or in VR. Orbit UT sets both grids to the lowest tracked position at that moment. OSC uses that height as zero immediately, even while sending.

The reference survives camera changes, tab switches and minimization. It clears when Orbit UT or the tracker server restarts, or when map setup opens. There is no correction for the thickness of the device. SteamVR and HTC settings stay unchanged.

### Save a map for offline viewing

With a map displayed, choose **Tracking map → More → Save map…**. Use **More → Open local map…** to view the `.orbitmap` file later without a tracker. The file contains room geometry and observation counts. It excludes camera images, serial numbers and logs. Keep it private. See the [map guide](GUIDE.md#inspect-a-saved-map) for details.

### Send poses to VRChat

Enable OSC in VRChat. In **OSC**, leave the destination at `127.0.0.1:9000` for this PC, then select **Start sending**. Output continues while minimized and stops when you select **Stop sending** or exit. The next launch starts with output off.

Orbit UT reads poses directly from HTC’s service, so OSC works without SteamVR. It sends positions and rotations in [VRChat’s OSC tracker format](https://docs.vrchat.com/docs/osc-trackers). **Headset alignment is manual.** The floor reference adjusts height only. A mismatch in horizontal position or heading can still affect full-body tracking. See the [OSC guide](GUIDE.md#osc) for details.

To test with another application, see [how to check reception without VRChat](GUIDE.md#check-reception-without-vrchat). The included Python example prints positions and rotations on your PC.

## Limitations and privacy

- Nonstandard HTC interfaces may change. Pairing, end-to-end map creation and VRChat full-body calibration still need hardware testing. Use HTC’s tools for firmware updates.
- **Scan USB** reads an existing report. **Create fresh report** may interrupt tracking, replace diagnostics and change logging. Proceeding through HTC map setup can overwrite an existing map.
- OSC sends pose data over unencrypted UDP to the address you choose. Only use a trusted network. Orbit UT does not upload logs or maps.
- **Keep diagnostic archives, room scans, serial numbers and personal logs out of public issues.** Include the app version, service version and steps to reproduce the problem instead.

## Build

Use Windows x64, the .NET 10 SDK, PowerShell 7.2 or newer, Visual Studio C++ x64 build tools and the Windows 11 SDK with C++/WinRT headers and `fxc`.

```powershell
.\build.ps1
.\artifacts\Orbit-UT-win-x64\Orbit.exe --demo --live
```

The build runs automated tests, including synthetic OSC packets sent to a temporary loopback listener. See [build details and implementation references](GUIDE.md#build-from-source).

## License

Original Orbit UT code and artwork are available under the [MIT License](LICENSE). Valve’s OpenVR header and other [third-party components](THIRD-PARTY.md) retain their own licenses. The app loads HTC product images and models from the local installation. The screenshots show simulated data.

Orbit UT is an independent project unaffiliated with HTC or Valve. VIVE and SteamVR are trademarks of their respective owners.
