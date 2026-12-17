using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace ScriptletRBX;

/* ══════════════════════════ 1. MODELS & PERSISTENCE ══════════════════════════ */

public sealed class ClientState
{
    public bool ProcessRunning { get; set; }
    public long MemoryMb { get; set; }
    public bool InGame { get; set; }
    public string PlaceId { get; set; } = "";
    public string JobId { get; set; } = "";
    public string GameName { get; set; } = "Not in a game";
    public string ServerIp { get; set; } = "";
    public string ServerRegion { get; set; } = "—";
    public DateTime? JoinedAtUtc { get; set; }
}

public sealed class PlaytimeEntry
{
    public string PlaceId { get; set; } = "";
    public string Name { get; set; } = "";
    public double TotalSeconds { get; set; }
    public int Sessions { get; set; }
    public DateTime LastPlayedUtc { get; set; }
}

public sealed class ServerBreadcrumb
{
    public string PlaceId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string JobId { get; set; } = "";
    public string Region { get; set; } = "—";
    public DateTime JoinedAtUtc { get; set; }
}

public sealed class AppSettings
{
    public bool AutoRejoinOnDisconnect { get; set; } = false;
    public bool HudEnabled { get; set; } = true;
    public bool CrosshairEnabled { get; set; } = false;
    public string CrosshairStyle { get; set; } = "CrossDot"; // Dot, Cross, Ring, CrossDot
    public string CrosshairColorHex { get; set; } = "#00E5FF";
    public int CrosshairSize { get; set; } = 10;
    public int CrosshairThickness { get; set; } = 2;
    public int CrosshairGap { get; set; } = 3;
    public bool DimmerEnabled { get; set; } = false;
    public int DimmerOpacity { get; set; } = 35; // 5 - 75
    public bool DimmerWarmTint { get; set; } = false;
    public bool DiscordRpcEnabled { get; set; } = false;
    public string DiscordClientId { get; set; } = "";
    public bool AutoDeployModsOnLaunch { get; set; } = false;
}

public sealed class DataStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    public string DataDir { get; }
    public AppSettings Settings { get; private set; } = new();
    public Dictionary<string, PlaytimeEntry> Playtime { get; private set; } = new();
    public List<ServerBreadcrumb> Breadcrumbs { get; private set; } = new();

    private string SettingsPath => Path.Combine(DataDir, "settings.json");
    private string PlaytimePath => Path.Combine(DataDir, "playtime.json");
    private string BreadcrumbsPath => Path.Combine(DataDir, "servers.json");

    public DataStore()
    {
        DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ScriptletRBX");
        Directory.CreateDirectory(DataDir);
        Load();
    }

    public void Load()
    {
        Settings = ReadJson(SettingsPath, new AppSettings());
        Playtime = ReadJson(PlaytimePath, new Dictionary<string, PlaytimeEntry>());
        Breadcrumbs = ReadJson(BreadcrumbsPath, new List<ServerBreadcrumb>());
    }

    public void SaveSettings() => WriteJson(SettingsPath, Settings);
    public void SavePlaytime() => WriteJson(PlaytimePath, Playtime);
    public void SaveBreadcrumbs() => WriteJson(BreadcrumbsPath, Breadcrumbs);

    public void RecordSession(string placeId, string gameName, double seconds)
    {
        if (string.IsNullOrWhiteSpace(placeId) || seconds < 5) return;
        if (!Playtime.TryGetValue(placeId, out var entry))
        {
            entry = new PlaytimeEntry { PlaceId = placeId, Name = gameName };
            Playtime[placeId] = entry;
        }
        if (!string.IsNullOrWhiteSpace(gameName) && !gameName.StartsWith("Place #"))
            entry.Name = gameName;
        entry.TotalSeconds += seconds;
        entry.Sessions++;
        entry.LastPlayedUtc = DateTime.UtcNow;
        SavePlaytime();
    }

    public void AddBreadcrumb(string placeId, string gameName, string jobId, string region)
    {
        if (string.IsNullOrWhiteSpace(placeId) || string.IsNullOrWhiteSpace(jobId)) return;
        Breadcrumbs.RemoveAll(b => b.JobId == jobId);
        Breadcrumbs.Insert(0, new ServerBreadcrumb
        {
            PlaceId = placeId,
            GameName = gameName,
            JobId = jobId,
            Region = region,
            JoinedAtUtc = DateTime.UtcNow
        });
        if (Breadcrumbs.Count > 25) Breadcrumbs.RemoveRange(25, Breadcrumbs.Count - 25);
        SaveBreadcrumbs();
    }

    public void UpdateBreadcrumbMeta(string jobId, string? gameName = null, string? region = null)
    {
        var b = Breadcrumbs.FirstOrDefault(x => x.JobId == jobId);
        if (b == null) return;
        if (!string.IsNullOrWhiteSpace(gameName)) b.GameName = gameName;
        if (!string.IsNullOrWhiteSpace(region)) b.Region = region;
        SaveBreadcrumbs();
    }

    private static T ReadJson<T>(string path, T fallback)
    {
        try
        {
            if (!File.Exists(path)) return fallback;
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? fallback;
        }
        catch { return fallback; }
    }

    private static void WriteJson<T>(string path, T data)
    {
        try { File.WriteAllText(path, JsonSerializer.Serialize(data, JsonOpts)); }
        catch { }
    }
}

/* ══════════════════════════ 2. ROBLOX PATHS, FLAGS & MODS ══════════════════════════ */

public static class RobloxEnvironment
{
    public static string RobloxRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox");

    public static string GlobalXmlPath => Path.Combine(RobloxRoot, "GlobalBasicSettings_13.xml");

    public static string ModsRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScriptletRBX", "Mods");

    public static string CapturesRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScriptletRBX", "Captures");

    public static string? FindActiveVersionDir()
    {
        var versionsDir = Path.Combine(RobloxRoot, "Versions");
        if (!Directory.Exists(versionsDir)) return null;

        return Directory.GetDirectories(versionsDir, "version-*")
            .Where(d => File.Exists(Path.Combine(d, "RobloxPlayerBeta.exe")))
            .OrderByDescending(Directory.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    public static (int FpsCap, int Quality) ReadXmlSettings()
    {
        int fps = 240, quality = 5;
        try
        {
            if (!File.Exists(GlobalXmlPath)) return (fps, quality);
            var doc = XDocument.Load(GlobalXmlPath);
            var fpsEl = doc.Descendants("int").FirstOrDefault(e => (string?)e.Attribute("name") == "FramerateCap");
            if (fpsEl != null && int.TryParse(fpsEl.Value, out var f)) fps = Math.Clamp(f, 30, 9999);

            var qEl = doc.Descendants("token").FirstOrDefault(e => (string?)e.Attribute("name") == "SavedQualityLevel");
            if (qEl != null && int.TryParse(qEl.Value, out var q)) quality = Math.Clamp(q, 1, 10);
        }
        catch { }
        return (fps, quality);
    }

    public static string SaveXmlSettings(int fpsCap, int quality)
    {
        if (!File.Exists(GlobalXmlPath))
            return "GlobalBasicSettings_13.xml not found. Launch Roblox once first.";

        var doc = XDocument.Load(GlobalXmlPath);
        var props = doc.Descendants("Properties").FirstOrDefault();
        if (props == null) return "XML structure unreadable.";

        var fpsEl = props.Elements("int").FirstOrDefault(e => (string?)e.Attribute("name") == "FramerateCap");
        if (fpsEl != null) fpsEl.Value = fpsCap.ToString();
        else props.Add(new XElement("int", new XAttribute("name", "FramerateCap"), fpsCap));

        var qEl = props.Elements("token").FirstOrDefault(e => (string?)e.Attribute("name") == "SavedQualityLevel");
        if (qEl != null) qEl.Value = quality.ToString();
        else props.Add(new XElement("token", new XAttribute("name", "SavedQualityLevel"), quality));

        doc.Save(GlobalXmlPath);
        return $"Saved XML config (FPS Cap = {fpsCap}, Quality = {quality}). Applies on next launch.";
    }

    /// <summary>
    /// Writes strictly allowlisted FastFlags to ClientSettings\ClientAppSettings.json.
    /// </summary>
    public static string ApplyAllowlistedFastFlags(
        bool disableGrass,
        bool lowTextures,
        bool graySky,
        bool lowCsgLod,
        string renderer)
    {
        var verDir = FindActiveVersionDir();
        if (verDir == null) return "No active Roblox version folder found.";

        var settingsDir = Path.Combine(verDir, "ClientSettings");
        Directory.CreateDirectory(settingsDir);
        var file = Path.Combine(settingsDir, "ClientAppSettings.json");

        var flags = new Dictionary<string, object>();
        if (disableGrass) flags["FIntFRMMaxGrassDistance"] = 0;
        if (lowTextures)
        {
            flags["DFFlagTextureQualityOverrideEnabled"] = true;
            flags["DFIntTextureQualityOverride"] = 1;
        }
        if (graySky) flags["FFlagDebugSkyGray"] = true;
        if (lowCsgLod) flags["DFIntCSGLevelOfDetailSwitchingDistance"] = 100;

        if (renderer == "DirectX 11") flags["FFlagDebugGraphicsPreferD3D11"] = true;
        else if (renderer == "Vulkan") flags["FFlagDebugGraphicsPreferVulkan"] = true;
        else if (renderer == "OpenGL") flags["FFlagDebugGraphicsPreferOpenGL"] = true;

        var json = JsonSerializer.Serialize(flags, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(file, json);
        return $"Wrote {flags.Count} allowlisted FastFlag(s) to {Path.GetFileName(verDir)}\\ClientSettings.";
    }

    public static string ClearFastFlags()
    {
        var verDir = FindActiveVersionDir();
        if (verDir == null) return "No active Roblox version folder found.";
        var file = Path.Combine(verDir, "ClientSettings", "ClientAppSettings.json");
        if (File.Exists(file)) File.Delete(file);
        return "Cleared ClientAppSettings.json (restored Roblox defaults).";
    }

    public static string DeployMods()
    {
        Directory.CreateDirectory(ModsRoot);
        var verDir = FindActiveVersionDir();
        if (verDir == null) return "No active Roblox version folder found.";

        var files = Directory.GetFiles(ModsRoot, "*", SearchOption.AllDirectories);
        if (files.Length == 0)
            return $"Mods folder is empty. Drop files into: {ModsRoot}";

        int count = 0;
        foreach (var src in files)
        {
            var rel = Path.GetRelativePath(ModsRoot, src);
            // Hard safety block: never touch binaries
            if (rel.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                rel.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                continue;

            var dst = Path.Combine(verDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);

            var bak = dst + ".srbx.bak";
            if (File.Exists(dst) && !File.Exists(bak))
                File.Copy(dst, bak, overwrite: false);

            File.Copy(src, dst, overwrite: true);
            count++;
        }
        return $"Deployed {count} cosmetic mod file(s) to {Path.GetFileName(verDir)}.";
    }

    public static string RestoreMods()
    {
        var verDir = FindActiveVersionDir();
        if (verDir == null) return "No active Roblox version folder found.";
        int restored = 0;
        foreach (var bak in Directory.GetFiles(verDir, "*.srbx.bak", SearchOption.AllDirectories))
        {
            var orig = bak[..^".srbx.bak".Length];
            File.Move(bak, orig, overwrite: true);
            restored++;
        }
        return $"Restored {restored} original Roblox asset(s).";
    }

    public static string CleanTempAndOldLogs()
    {
        int deleted = 0;
        var tempRoblox = Path.Combine(Path.GetTempPath(), "Roblox");
        if (Directory.Exists(tempRoblox))
        {
            foreach (var f in Directory.GetFiles(tempRoblox, "*", SearchOption.AllDirectories))
            {
                try { File.Delete(f); deleted++; } catch { }
            }
        }
        var logsDir = Path.Combine(RobloxRoot, "logs");
        if (Directory.Exists(logsDir))
        {
            var oldLogs = Directory.GetFiles(logsDir, "*.log")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(5);
            foreach (var f in oldLogs)
            {
                try { f.Delete(); deleted++; } catch { }
            }
        }
        return $"Cleaned {deleted} temporary cache/log file(s).";
    }
}

/* ══════════════════════════ 3. PER-APP CORE AUDIO CONTROLLER ══════════════════════════ */

public static class RobloxAudioController
{
    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int NotImpl1();
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        int NotImpl1();
        int NotImpl2();
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int sessionCount);
        [PreserveSig] int GetSession(int sessionIndex, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        int NotImpl1(); int NotImpl2(); int NotImpl3(); int NotImpl4(); int NotImpl5();
        int NotImpl6(); int NotImpl7(); int NotImpl8(); int NotImpl9(); int NotImpl10(); int NotImpl11();
        [PreserveSig] int GetProcessId(out uint retVal);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    private static List<ISimpleAudioVolume> FindRobloxAudioSessions()
    {
        var list = new List<ISimpleAudioVolume>();
        var pids = Process.GetProcessesByName("RobloxPlayerBeta").Select(p => (uint)p.Id).ToHashSet();
        if (pids.Count == 0) return list;

        try
        {
            var type = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
            if (type == null) return list;
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
            enumerator.GetDefaultAudioEndpoint(0, 1, out var device); // eRender = 0, eMultimedia = 1
            var iid = IidAudioSessionManager2;
            device.Activate(ref iid, 23, IntPtr.Zero, out var mgrObj);
            var mgr = (IAudioSessionManager2)mgrObj;
            mgr.GetSessionEnumerator(out var sessionEnum);
            sessionEnum.GetCount(out int count);

            for (int i = 0; i < count; i++)
            {
                sessionEnum.GetSession(i, out var ctl);
                ctl.GetProcessId(out uint pid);
                if (pids.Contains(pid) && ctl is ISimpleAudioVolume vol)
                    list.Add(vol);
            }
        }
        catch { }
        return list;
    }

    public static bool ToggleMute(out bool isMutedNow)
    {
        isMutedNow = false;
        var sessions = FindRobloxAudioSessions();
        if (sessions.Count == 0) return false;
        var ctx = Guid.Empty;
        sessions[0].GetMute(out bool current);
        isMutedNow = !current;
        foreach (var s in sessions) s.SetMute(isMutedNow, ref ctx);
        return true;
    }

    public static bool SetVolumePercent(int percent)
    {
        var sessions = FindRobloxAudioSessions();
        if (sessions.Count == 0) return false;
        var ctx = Guid.Empty;
        float lvl = Math.Clamp(percent, 0, 100) / 100f;
        foreach (var s in sessions) s.SetMasterVolume(lvl, ref ctx);
        return true;
    }
}

/* ══════════════════════════ 4. ZERO-DEPENDENCY DISCORD IPC ══════════════════════════ */

public sealed class DiscordIpcClient : IDisposable
{
    private NamedPipeClientStream? _pipe;
    private string _connectedClientId = "";

    public bool Connect(string clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId)) return false;
        if (_pipe is { IsConnected: true } && _connectedClientId == clientId) return true;

        Disconnect();
        for (int i = 0; i < 10; i++)
        {
            try
            {
                var p = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut);
                p.Connect(200);
                _pipe = p;
                _connectedClientId = clientId;
                SendFrame(0, JsonSerializer.Serialize(new { v = 1, client_id = clientId }));
                DrainReply();
                return true;
            }
            catch { }
        }
        return false;
    }

    public void UpdatePresence(string clientId, string details, string state, DateTime? startUtc)
    {
        try
        {
            if (!Connect(clientId)) return;
            var payload = new
            {
                cmd = "SET_ACTIVITY",
                args = new
                {
                    pid = Environment.ProcessId,
                    activity = new
                    {
                        details,
                        state,
                        timestamps = startUtc.HasValue
                            ? new { start = new DateTimeOffset(startUtc.Value).ToUnixTimeSeconds() }
                            : null
                    }
                },
                nonce = Guid.NewGuid().ToString()
            };
            SendFrame(1, JsonSerializer.Serialize(payload));
            DrainReply();
        }
        catch { Disconnect(); }
    }

    public void ClearPresence()
    {
        try
        {
            if (_pipe is not { IsConnected: true }) return;
            var payload = new { cmd = "SET_ACTIVITY", args = new { pid = Environment.ProcessId }, nonce = Guid.NewGuid().ToString() };
            SendFrame(1, JsonSerializer.Serialize(payload));
            DrainReply();
        }
        catch { Disconnect(); }
    }

    private void SendFrame(int opcode, string json)
    {
        if (_pipe == null) return;
        var body = Encoding.UTF8.GetBytes(json);
        var header = new byte[8];
        BitConverter.GetBytes(opcode).CopyTo(header, 0);
        BitConverter.GetBytes(body.Length).CopyTo(header, 4);
        _pipe.Write(header, 0, 8);
        _pipe.Write(body, 0, body.Length);
        _pipe.Flush();
    }

    private void DrainReply()
    {
        if (_pipe == null || !_pipe.IsConnected) return;
        try
        {
            var hdr = new byte[8];
            if (_pipe.Read(hdr, 0, 8) == 8)
            {
                int len = BitConverter.ToInt32(hdr, 4);
                if (len > 0 && len < 65536)
                {
                    var buf = new byte[len];
                    _pipe.Read(buf, 0, len);
                }
            }
        }
        catch { }
    }

    public void Disconnect()
    {
        try { _pipe?.Dispose(); } catch { }
        _pipe = null;
        _connectedClientId = "";
    }

    public void Dispose() => Disconnect();
}
