using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Orbit.Core;

internal static class SteamVrLibrary
{
    // Only inspect the registered Windows runtime. No PATH probing or process startup.
    internal static (string Api, string Client, string Server) Locate()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new InvalidOperationException("SteamVR startup requires Windows x64.");
        foreach (string name in new[] { "VR_OVERRIDE", "VR_PATHREG_OVERRIDE", "VR_CONFIG_PATH", "VR_LOG_PATH" })
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)))
                throw new InvalidOperationException("SteamVR startup requires the standard OpenVR registration.");

        string folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (folder.Length < 3 || !char.IsAsciiLetter(folder[0]) || folder[1] != ':' ||
            new DriveInfo(folder[..3]).DriveType != DriveType.Fixed)
            throw new InvalidDataException();
        using var file = File.OpenRead(Path.Combine(folder, "openvr", "openvrpaths.vrpath"));
        if (file.Length is 0 or > 262144) throw new InvalidDataException();
        using var document = JsonDocument.Parse(file, new JsonDocumentOptions { MaxDepth = 8 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("runtime", out var runtimes) ||
            runtimes.ValueKind != JsonValueKind.Array || runtimes.GetArrayLength() == 0 ||
            runtimes[0].ValueKind != JsonValueKind.String)
            throw new InvalidDataException();
        string raw = runtimes[0].GetString()!;
        if (!Path.IsPathFullyQualified(raw) || raw.Length < 3 || !char.IsAsciiLetter(raw[0]) || raw[1] != ':')
            throw new InvalidDataException();
        string runtime = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
        if (!runtime.EndsWith(@"\steamapps\common\SteamVR", StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(runtime[..3]).DriveType != DriveType.Fixed)
            throw new InvalidOperationException("A local SteamVR installation is required.");
        string bin = Path.Combine(runtime, "bin");
        string x64 = Path.Combine(bin, "win64");
        // Inspect each path component before descending to avoid following a junction
        // (including a link to a network share) from the user-editable registration.
        for (int i = 3; i <= x64.Length; i++)
            if ((i == x64.Length || x64[i] == Path.DirectorySeparatorChar) &&
                (File.GetAttributes(x64[..i]) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("SteamVR startup requires a direct local installation path.");
        var server = Path.Combine(x64, "vrserver.exe");
        var client = Path.Combine(bin, "vrclient_x64.dll");
        var api = Path.Combine(x64, "openvr_api.dll");
        if (!File.Exists(api) || !File.Exists(client) || !File.Exists(server))
            throw new InvalidOperationException("The registered SteamVR installation is incomplete.");
        return (api, client, server);
    }

    // A running SteamVR session is optional. If present it must match the registration.
    internal static bool CheckInstallation(string serverPath)
    {
        using var current = Process.GetCurrentProcess();
        var servers = Process.GetProcessesByName("vrserver");
        try
        {
            bool running = false;
            foreach (var server in servers)
            {
                if (server.SessionId != current.SessionId) continue;
                if (!serverPath.Equals(server.MainModule?.FileName, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("SteamVR registration does not match the running server.");
                running = true;
            }
            return running;
        }
        finally
        {
            foreach (var server in servers) server.Dispose();
        }
    }

    // Hold each DLL open against replacement until OpenVR initialization completes.
    internal static FileStream OpenVerified(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("SteamVR startup requires direct access to the installed libraries.");
        var file = File.OpenRead(path);
        try
        {
            if (FileVersionInfo.GetVersionInfo(path).CompanyName is not ("Valve" or "Valve Corporation") ||
                !TrustedSignature(file))
                throw new InvalidOperationException("SteamVR library verification failed. Verify SteamVR files in Steam.");
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    // Windows Authenticode policy, no prompts or network retrieval.
    private static bool TrustedSignature(FileStream file)
    {
        Guid policy = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var path = Marshal.StringToCoTaskMemUni(file.Name);
        GCHandle handle = default;
        try
        {
            var info = new TrustFile
            {
                Size = Marshal.SizeOf<TrustFile>(), Path = path, File = file.SafeFileHandle.DangerousGetHandle()
            };
            handle = GCHandle.Alloc(info, GCHandleType.Pinned);
            var data = new TrustData
            {
                Size = Marshal.SizeOf<TrustData>(), UI = 2, Choice = 1,
                File = handle.AddrOfPinnedObject(), Flags = 0x1000 // WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            return WinVerifyTrust(-1, ref policy, ref data) == 0;
        }
        finally
        {
            if (handle.IsAllocated) handle.Free();
            Marshal.FreeCoTaskMem(path);
            GC.KeepAlive(file);
        }
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(nint window, ref Guid action, ref TrustData data);

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustFile
    {
        public int Size;
        public nint Path, File, KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public int Size;
        public nint Policy, Sip;
        public int UI, Revocation, Choice;
        public nint File;
        public int StateAction;
        public nint State, URL;
        public int Flags, UIContext;
        public nint SignatureSettings;
    }
}
