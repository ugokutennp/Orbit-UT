using System.Runtime.CompilerServices;
using System.Text.Json;
using Orbit.Core;
using State = Orbit.Core.SteamVrStartupState;

// Dummy executables and a private manifest. No SteamVR installation or process is used.
internal static class SteamVrStartupTests
{
    public static void Run()
    {
        string root = Directory.CreateTempSubdirectory("OrbitStartupTest-").FullName;
        try
        {
            string releases = Path.Combine(root, "配布 フォルダー");
            string registration = Path.Combine(root, "常駐 Orbit");
            string launcher = Path.Combine(registration, "OrbitLatest.exe");
            string target = Path.Combine(registration, "Releases.txt");
            var apps = new Applications(registration);
            SteamVrStartup Install(string name)
            {
                string folder = Directory.CreateDirectory(Path.Combine(releases, name)).FullName;
                File.WriteAllText(Path.Combine(folder, "Orbit.exe"), "application");
                File.WriteAllText(Path.Combine(folder, "OrbitLatest.exe"), "launcher");
                return new SteamVrStartup(folder, registration, () => apps);
            }

            Check(SteamVrStartup.AppKey == "ugokutennp.orbitut");
            var startup = Install("Orbit-UT-1.2.3-win-x64");
            Check(startup.Read() == State.NotRegistered && apps.Writes == 0);
            Check(startup.Register() == State.Enabled && startup.Read() == State.Enabled);
            Check(File.ReadAllText(launcher) == "launcher" && File.ReadAllText(target).Trim() == releases);
            int writes = apps.Writes;
            Check(startup.Register() == State.Enabled && apps.Enabled && apps.Writes == writes);

            // A SteamVR-side toggle takes effect even if Orbit has not changed its files.
            apps.Enabled = false;
            Check(startup.Read() == State.Disabled && !apps.Enabled);
            var updated = Install("Orbit-UT-1.2.4-win-x64");
            Check(updated.Register() == State.Disabled && apps.Writes == writes && apps.Binary == launcher);
            var source = Path.Combine(releases, "Orbit-UT-1.2.4-win-x64", "OrbitLatest.exe");
            File.WriteAllText(source, "new launcher");
            var manifest = File.ReadAllBytes(apps.Manifest);
            bool Fixture(string path, byte[] old) => path == source && old.AsSpan().SequenceEqual("launcher"u8);
            // Production checks reject even a correctly named fixture executable.
            Check(!updated.UpgradeLauncherIfRegistered());
            Check(updated.TryUpgradeLauncher(Fixture));
            Check(!updated.TryUpgradeLauncher(Fixture));
            Check(!apps.Enabled && apps.Writes == writes && File.ReadAllText(launcher) == "new launcher");
            Check(File.ReadAllBytes(apps.Manifest).SequenceEqual(manifest) && File.ReadAllText(target) == releases);

            // Never replace a changed launcher, altered manifest or a registration
            // pointing to a different release tree, binary or overlay.
            File.WriteAllText(launcher, "custom launcher");
            Check(!updated.TryUpgradeLauncher(Fixture) && File.ReadAllText(launcher) == "custom launcher");
            File.WriteAllText(launcher, "launcher");
            File.WriteAllText(target, root);
            Check(!updated.TryUpgradeLauncher(Fixture));
            File.WriteAllText(target, releases);
            File.WriteAllText(apps.Manifest, File.ReadAllText(apps.Manifest).Replace("--startup", "--other"));
            Check(!updated.TryUpgradeLauncher(Fixture));
            File.WriteAllBytes(apps.Manifest, manifest);
            apps.Overlay = false;
            Check(!updated.TryUpgradeLauncher(Fixture));
            apps.Overlay = true;
            apps.Binary = null;
            Check(!updated.TryUpgradeLauncher(Fixture));
            apps.Binary = Path.Combine(root, "other", "OrbitLatest.exe");
            Check(!updated.TryUpgradeLauncher(Fixture));
            apps.Binary = launcher;
            Check(File.ReadAllText(launcher) == "launcher" && apps.Writes == writes && !apps.Enabled);
            apps.Enabled = true;
            Check(updated.Read() == State.Enabled);
            Check(File.ReadAllText(target).Trim() == releases);
            apps.FailRemove = true;
            ExpectFailure(updated.Remove, State.Unavailable);
            Check(updated.Read() == State.Enabled && File.Exists(launcher));
            apps.FailRemove = false;
            Check(updated.Remove() == State.NotRegistered && startup.Read() == State.NotRegistered);
            int removed = apps.Removes;
            Check(updated.Remove() == State.NotRegistered && apps.Removes == removed);

            var portable = Install("ポータブル版");
            Check(portable.Register() == State.Enabled && apps.Binary == launcher);
            Check(File.ReadAllText(target).Trim() == Path.Combine(releases, "ポータブル版", "Orbit.exe"));
            Check(!updated.TryUpgradeLauncher(Fixture));
            source = Path.Combine(releases, "ポータブル版", "OrbitLatest.exe");
            File.WriteAllText(source, "new launcher");
            writes = apps.Writes;
            Check(portable.TryUpgradeLauncher(Fixture));
            Check(File.ReadAllText(launcher) == "new launcher" && apps.Enabled && apps.Writes == writes);
            apps.Enabled = false;
            Check(portable.Remove() == State.NotRegistered);

            // The new manifest must not remain installed if its first enable fails.
            apps.FailEnable = true;
            removed = apps.Removes;
            ExpectFailure(portable.Register, State.Unavailable);
            Check(apps.EnableFailed && apps.Removes == removed + 1 && portable.Read() == State.NotRegistered);
            Check(!File.Exists(launcher) && !File.Exists(target) && !File.Exists(apps.Manifest));

            // A foreign registration must never be disabled, replaced or removed.
            apps.FailEnable = false;
            apps.Binary = Path.Combine(root, "other", "OrbitLatest.exe");
            apps.Enabled = true;
            writes = apps.Writes;
            Check(portable.Read() == State.Conflict);
            ExpectFailure(portable.Register, State.Conflict);
            ExpectFailure(portable.Remove, State.Conflict);
            apps.Binary = launcher;
            apps.Overlay = false;
            Check(portable.Read() == State.Conflict);
            ExpectFailure(portable.Remove, State.Conflict);
            Check(apps.Writes == writes && apps.Enabled);

            var unavailable = new SteamVrStartup(releases, registration,
                () => throw new InvalidOperationException("SteamVR unavailable"));
            ExpectFailure(unavailable.Read, State.Unavailable);
        }
        finally { Directory.Delete(root, true); }
    }

    private static void ExpectFailure(Func<State> operation, State result)
    {
        try { Check(operation() == result); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException) { }
    }

    private sealed class Applications(string registration) : ISteamVrApplications
    {
        internal string? Binary;
        internal string Manifest => Path.Combine(registration, "OrbitUT.vrmanifest");
        internal bool Enabled, FailEnable, EnableFailed, FailRemove, Overlay = true;
        internal int Writes, Removes;
        public bool IsInstalled(string appKey)
        {
            Check(appKey == SteamVrStartup.AppKey);
            return Binary != null;
        }
        public string BinaryPath(string appKey) { Check(IsInstalled(appKey)); return Binary!; }
        public bool IsDashboardOverlay(string appKey) => IsInstalled(appKey) && Overlay;
        public bool AutoLaunch(string appKey) => IsInstalled(appKey) && Enabled;
        public void SetAutoLaunch(string appKey, bool enabled)
        {
            Writes++;
            Check(IsInstalled(appKey));
            if (enabled && FailEnable)
            {
                EnableFailed = true;
                throw new InvalidOperationException("Simulated SteamVR failure");
            }
            Enabled = enabled;
        }
        public void Add(string manifestPath)
        {
            Writes++;
            Check(manifestPath == Manifest);
            using var json = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var app = json.RootElement.GetProperty("applications").EnumerateArray().Single();
            Check(app.GetProperty("app_key").GetString() == SteamVrStartup.AppKey);
            Check(app.GetProperty("launch_type").GetString() == "binary");
            Check(app.GetProperty("working_directory").GetString() == registration);
            Check(app.GetProperty("is_dashboard_overlay").GetBoolean());
            Check(app.GetProperty("arguments").GetString() == "--startup");
            Binary = app.GetProperty("binary_path_windows").GetString();
            Check(Binary == Path.Combine(registration, "OrbitLatest.exe"));
        }
        public void Remove(string manifestPath)
        {
            Writes++;
            Removes++;
            Check(manifestPath == Manifest);
            if (FailRemove) throw new IOException("Simulated failure removing a manifest");
            Binary = null;
            Enabled = false;
        }
        public void Dispose() { }
    }

    private static void Check(bool value, [CallerLineNumber] int line = 0)
    {
        if (!value) throw new Exception($"SteamVrStartupTests failed on line {line}.");
    }
}
