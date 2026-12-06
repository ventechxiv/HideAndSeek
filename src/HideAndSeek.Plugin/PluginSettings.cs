using System.Text.Json;
using HideAndSeek.Protocol;

namespace HideAndSeek.Plugin;

public enum UiTheme
{
    Dark,
    Light,
}

public enum HudCorner
{
    Free,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

/// <summary>Local preferences. Versioned JSON with explicit migrations; never contains other players' data.</summary>
public sealed class PluginSettings
{
    public const int CurrentVersion = 1;
    public const string DefaultServer = "";

    public int Version { get; set; } = CurrentVersion;
    public bool SetupCompleted { get; set; }
    public string LastSeenChangelog { get; set; } = "";
    public bool ShowChangelogOnUpdate { get; set; } = true;

    // Identity & server
    public string DisplayName { get; set; } = "";
    /// <summary>Random secret created on first run; ties opt-in stats together. Not a game identifier.</summary>
    public string ProfileKey { get; set; } = Guid.NewGuid().ToString();
    public string ServerUrl { get; set; } = DefaultServer;
    public bool AutoReconnect { get; set; } = true;
    /// <summary>Session to resume after a plugin reload or game restart.</summary>
    public string ResumeToken { get; set; } = "";
    public string ResumeRoomCode { get; set; } = "";
    public long ResumeSavedAtMs { get; set; }

    // Privacy
    public bool SharePosition { get; set; }
    public bool ShareStats { get; set; }
    public bool PublicLeaderboard { get; set; }
    public bool ReportRuleWarnings { get; set; } = true;

    // HUD & UI
    public bool ShowHud { get; set; } = true;
    public bool HudLocked { get; set; }
    public float HudScale { get; set; } = 1f;
    public float HudOpacity { get; set; } = 0.92f;
    public bool HudShowActivity { get; set; } = true;
    public UiTheme Theme { get; set; } = UiTheme.Dark;
    public bool KittyTheme { get; set; } = true;
    public bool ColorblindMode { get; set; }
    public float UiScale { get; set; } = 1f;

    // Notifications
    public bool ChatMessages { get; set; } = true;
    public bool ToastNotifications { get; set; } = true;
    public bool ChaosBanner { get; set; } = true;
    public HudCorner BannerPosition { get; set; } = HudCorner.Free;
    public float BannerSeconds { get; set; } = 6f;
    public bool BannerAnimation { get; set; } = true;
    public bool Sounds { get; set; } = true;
    /// <summary>Game chat sound effect numbers (1–16) per kind. 0 = silent.</summary>
    public int SoundChaos { get; set; } = 7;
    public int SoundCaught { get; set; } = 3;
    public int SoundRound { get; set; } = 1;
    public int SoundAlert { get; set; } = 2;

    // Hotkeys (Windows virtual-key codes; 0 = none). Read-only polling: never consumed or blocked.
    public int CatchKey { get; set; }
    public bool CatchKeyCtrl { get; set; } = true;
    public bool CatchKeyShift { get; set; }
    public int HintKey { get; set; }
    public bool HintKeyCtrl { get; set; } = true;
    public int HudKey { get; set; }
    public bool HudKeyCtrl { get; set; } = true;

    // Presets saved by this player (as hosts)
    public Dictionary<string, MatchSettings> SavedPresets { get; set; } = new();
    public string LastPreset { get; set; } = "Casual";

    public bool DebugMode { get; set; }
}

public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public (PluginSettings Settings, string Message) Load()
    {
        if (!File.Exists(path)) return (new PluginSettings(), "");
        try
        {
            var text = File.ReadAllText(path);
            var s = JsonSerializer.Deserialize<PluginSettings>(text, Json) ?? new PluginSettings();
            var message = Migrate(s);
            return (s, message);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            var backup = path + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss");
            try { File.Copy(path, backup, true); } catch (IOException) { }
            return (new PluginSettings(), $"Settings could not be read and were reset (backup: {Path.GetFileName(backup)}).");
        }
    }

    /// <summary>Upgrades older settings files step by step.</summary>
    public static string Migrate(PluginSettings s)
    {
        var from = s.Version;
        if (s.Version < 1) s.Version = 1;
        // Future: if (s.Version < 2) { ...; s.Version = 2; }
        if (!Guid.TryParse(s.ProfileKey, out _)) s.ProfileKey = Guid.NewGuid().ToString();
        s.SavedPresets ??= new();
        s.HudScale = Math.Clamp(s.HudScale, 0.6f, 2f);
        s.UiScale = Math.Clamp(s.UiScale, 0.6f, 2f);
        s.HudOpacity = Math.Clamp(s.HudOpacity, 0.3f, 1f);
        s.BannerSeconds = Math.Clamp(s.BannerSeconds, 2f, 20f);
        return from != s.Version ? $"Settings upgraded from version {from} to {s.Version}." : "";
    }

    public void Save(PluginSettings s)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Json));
        File.Move(tmp, path, true);
    }
}
