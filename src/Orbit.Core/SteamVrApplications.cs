using System.Runtime.InteropServices;
using System.Text;

namespace Orbit.Core;

// The caller serializes OpenVR sessions. Utility exposes IVRApplications without a headset.
internal sealed class SteamVrApplications : ISteamVrApplications
{
    private const int Utility = 4, BinaryPathProperty = 13, DashboardOverlayProperty = 60, PropertyNotSet = 201;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint Init(ref int error, int type);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Shutdown();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint Query([MarshalAs(UnmanagedType.LPUTF8Str)] string version, ref int error);

    // Valve's openvr_capi.h, VR_IVRApplications_FnTable. C bool is one byte.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Change([MarshalAs(UnmanagedType.LPUTF8Str)] string value, [MarshalAs(UnmanagedType.I1)] bool flag);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RemoveManifest([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool ReadFlag([MarshalAs(UnmanagedType.LPUTF8Str)] string key);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool BoolProperty([MarshalAs(UnmanagedType.LPUTF8Str)] string key, int property, out int error);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint StringProperty([MarshalAs(UnmanagedType.LPUTF8Str)] string key, int property,
        [Out] byte[] buffer, uint size, out int error);

    private nint _module;
    private readonly Shutdown? _shutdown;
    private readonly Change _add, _setAutoLaunch;
    private readonly RemoveManifest _remove;
    private readonly ReadFlag _installed, _autoLaunch;
    private readonly StringProperty _stringProperty;
    private readonly BoolProperty _boolProperty;

    internal static bool IsAvailable()
    {
        try { _ = SteamVrLibrary.Locate(); return true; }
        catch (Exception) { return false; }
    }

    internal static SteamVrApplications Open()
    {
        try { return new SteamVrApplications(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or System.Text.Json.JsonException or System.ComponentModel.Win32Exception or NotSupportedException
            or ArgumentException or TypeLoadException or BadImageFormatException)
        {
            throw new InvalidOperationException("Could not open SteamVR. Verify its installation and run it once.", ex);
        }
    }

    private SteamVrApplications()
    {
        var paths = SteamVrLibrary.Locate();
        SteamVrLibrary.CheckInstallation(paths.Server);
        using var client = SteamVrLibrary.OpenVerified(paths.Client);
        using var api = SteamVrLibrary.OpenVerified(paths.Api);
        _module = NativeLibrary.Load(api.Name, typeof(SteamVrApplications).Assembly,
            DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32);
        try
        {
            T Export<T>(string name) where T : Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_module, name));
            var init = Export<Init>("VR_InitInternal");
            var shutdown = Export<Shutdown>("VR_ShutdownInternal");
            var query = Export<Query>("VR_GetGenericInterface");
            int error = 0;
            init(ref error, Utility);
            Check(error, "initialize OpenVR utilities");
            _shutdown = shutdown;

            // Slots 0–18 are identical in IVRApplications_008 and _007.
            nint table = query("FnTable:IVRApplications_008", ref error);
            if (table == 0 || error != 0)
            {
                error = 0;
                table = query("FnTable:IVRApplications_007", ref error);
            }
            if (table == 0 || error != 0)
                throw new InvalidOperationException($"SteamVR applications interface unavailable ({error}).");
            T Slot<T>(int index) where T : Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(table, index * IntPtr.Size));
            _add = Slot<Change>(0);
            _remove = Slot<RemoveManifest>(1);
            _installed = Slot<ReadFlag>(2);
            _stringProperty = Slot<StringProperty>(14);
            _boolProperty = Slot<BoolProperty>(15);
            _setAutoLaunch = Slot<Change>(17);
            _autoLaunch = Slot<ReadFlag>(18);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static void Check(int error, string operation)
    {
        if (error != 0) throw new InvalidOperationException($"SteamVR could not {operation} ({error}).");
    }

    private string Argument(string value)
    {
        ObjectDisposedException.ThrowIf(_module == 0, this);
        if (string.IsNullOrWhiteSpace(value) || value.Contains('\0'))
            throw new InvalidOperationException("Invalid SteamVR application key or manifest path.");
        return value;
    }

    private string Manifest(string path) => Path.IsPathFullyQualified(Argument(path)) ? path :
        throw new InvalidOperationException("SteamVR requires an absolute manifest path.");

    public bool IsInstalled(string appKey) => _installed(Argument(appKey));
    public bool AutoLaunch(string appKey) => _autoLaunch(Argument(appKey));

    public bool IsDashboardOverlay(string appKey)
    {
        bool result = _boolProperty(Argument(appKey), DashboardOverlayProperty, out int error);
        if (error == PropertyNotSet) return false;
        Check(error, "read the startup application type");
        return result;
    }

    public string BinaryPath(string appKey)
    {
        var bytes = new byte[32768];
        uint length = _stringProperty(Argument(appKey), BinaryPathProperty, bytes, (uint)bytes.Length, out int error);
        if (error == PropertyNotSet) return string.Empty;
        Check(error, "read the application path");
        if (length == 0) return string.Empty;
        int end = Array.IndexOf(bytes, (byte)0);
        if (end < 0 || (length != end && length != end + 1))
            throw new InvalidOperationException("SteamVR returned an invalid application path.");
        try { return new UTF8Encoding(false, true).GetString(bytes, 0, end); }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidOperationException("SteamVR returned an invalid UTF-8 application path.", ex);
        }
    }

    public void SetAutoLaunch(string appKey, bool enabled) =>
        Check(_setAutoLaunch(Argument(appKey), enabled), "change automatic startup");

    public void Add(string manifestPath) =>
        Check(_add(Manifest(manifestPath), false), "register the application manifest");

    public void Remove(string manifestPath) =>
        Check(_remove(Manifest(manifestPath)), "remove the application manifest");

    public void Dispose()
    {
        nint module = Interlocked.Exchange(ref _module, 0);
        if (module == 0) return;
        try { _shutdown?.Invoke(); }
        finally { NativeLibrary.Free(module); }
    }
}
