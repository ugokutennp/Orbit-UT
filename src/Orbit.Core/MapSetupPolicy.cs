namespace Orbit.Core;

/// <summary>Checks for opening HTC's external setup window, not for starting a scan.</summary>
public static class MapSetupPolicy
{
    public static string? BlockReason(TrackerSnapshot? data, bool hubRunning,
        bool setupRunning, bool pairing, bool installed)
    {
        if (setupRunning) return "HTC setup is open. Keep Orbit UT running until you close the setup window.";
        if (!installed) return "HTC setup is missing. Install the Ultimate Tracker component using VIVE Hub.";
        if (hubRunning || data?.HubRunning == true) return "Close VIVE Hub before opening setup from Orbit UT.";
        if (data == null || data.Warning != null) return "Waiting for the tracker server to confirm device status.";
        if (!data.ServerRunning) return "Start the server on the Trackers page first.";
        if (pairing || data.PairingMask is not (null or 0)) return "Finish pairing before opening setup.";
        if (data.DongleConnected != true) return "Connect the VIVE Wireless Dongle first.";
        if (!data.Trackers.Any(t => t.Connected)) return "Turn on at least one paired tracker.";
        return null;
    }
}
