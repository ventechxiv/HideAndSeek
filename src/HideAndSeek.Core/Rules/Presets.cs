using System.Text.Json;
using HideAndSeek.Protocol;

namespace HideAndSeek.Core.Rules;

/// <summary>The three built-in rulesets (values from the design table).</summary>
public static class Presets
{
    public const string Casual = "Casual";
    public const string Competitive = "Competitive";
    public const string KittyChaos = "Kitty Chaos";

    public static IReadOnlyList<string> Names { get; } = [Casual, Competitive, KittyChaos];

    public static MatchSettings Create(string name) => name switch
    {
        Competitive => CompetitivePreset(),
        KittyChaos => KittyChaosPreset(),
        _ => CasualPreset(),
    };

    private static MatchSettings CasualPreset()
    {
        var s = new MatchSettings { PresetName = Casual, Mode = GameModeId.Classic };
        s.Timing.HidingSeconds = 60;
        s.Timing.SeekingSeconds = 600;
        s.Timing.Rounds = 3;
        s.Players.SeekerCount = 1;
        s.Players.HidersCanRelocate = false;
        s.Players.Lives = 1;
        s.Movement.Mounts = false;
        s.Movement.Flying = false;
        s.Hints.Level = HintLevel.Manual;
        s.Hints.LocationHints = false;
        s.Chaos.Enabled = false;
        return s;
    }

    private static MatchSettings CompetitivePreset()
    {
        var s = new MatchSettings { PresetName = Competitive, Mode = GameModeId.Classic };
        s.Timing.HidingSeconds = 90;
        s.Timing.SeekingSeconds = 900;
        s.Timing.Rounds = 5;
        s.Players.SeekerCount = 2;
        s.Players.HidersCanRelocate = false;
        s.Players.Lives = 1;
        s.Players.Assignment = SeekerSelection.Rotate;
        s.Movement.Mounts = false;
        s.Movement.Flying = false;
        s.Hints.Level = HintLevel.Limited;
        s.Hints.LocationHints = true;
        s.Hints.HotColdCooldownSeconds = 120;
        s.Chaos.Enabled = false;
        return s;
    }

    private static MatchSettings KittyChaosPreset()
    {
        var s = new MatchSettings { PresetName = KittyChaos, Mode = GameModeId.KittyChaos };
        s.Timing.HidingSeconds = 60;
        s.Timing.SeekingSeconds = 600;
        s.Timing.Rounds = 5;
        s.Players.SeekerCount = 1;
        s.Players.HidersCanRelocate = true;
        s.Players.Lives = 2;
        s.Movement.Mounts = false;
        s.Movement.Flying = false;
        s.Hints.Level = HintLevel.Enabled;
        s.Hints.LocationHints = true;
        s.Chaos.Enabled = true;
        s.Chaos.MinIntervalSeconds = 30;
        s.Chaos.MaxIntervalSeconds = 90;
        return s;
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string Export(MatchSettings settings) => JsonSerializer.Serialize(settings, Json);

    public static MatchSettings? Import(string json, out string error)
    {
        error = "";
        try
        {
            var s = JsonSerializer.Deserialize<MatchSettings>(json);
            if (s == null) { error = "That text is not a rule configuration."; return null; }
            SettingsMigrator.Migrate(s);
            var problems = SettingsValidator.Normalize(s);
            if (problems.Count > 0) error = "Adjusted: " + string.Join("; ", problems);
            return s;
        }
        catch (JsonException ex)
        {
            error = "Could not read the configuration: " + ex.Message;
            return null;
        }
    }

    public static MatchSettings Clone(MatchSettings s) => JsonSerializer.Deserialize<MatchSettings>(JsonSerializer.Serialize(s))!;

    /// <summary>Standard = identical to a built-in preset (apart from area, prizes and notes), so stats compare fairly.</summary>
    public static RulesetClass Classify(MatchSettings s)
    {
        foreach (var name in Names)
        {
            if (Fingerprint(Create(name)) == Fingerprint(s)) return RulesetClass.Standard;
        }
        return RulesetClass.Customized;
    }

    private static string Fingerprint(MatchSettings s)
    {
        var c = Clone(s);
        c.PresetName = "";
        c.Area = new PlayArea();
        c.Tournament.Prizes = new();
        c.Movement.Notes = "";
        c.Awards = new AwardRules();
        c.Players.MaxPlayers = 0;
        c.Players.AllowLateJoin = false;
        c.Players.AllowSpectators = false;
        return JsonSerializer.Serialize(c);
    }
}

public static class SettingsMigrator
{
    /// <summary>Upgrades older preset files. Version 1 is the first public format.</summary>
    public static void Migrate(MatchSettings s)
    {
        if (s.Version < 1) s.Version = 1;
        s.Version = MatchSettings.CurrentVersion;
    }
}

/// <summary>Clamps every value into a safe range. The server runs this on every settings update.</summary>
public static class SettingsValidator
{
    public static List<string> Normalize(MatchSettings s)
    {
        var problems = new List<string>();
        s.Timing ??= new();
        s.Players ??= new();
        s.Movement ??= new();
        s.Catch ??= new();
        s.Hints ??= new();
        s.Chaos ??= new();
        s.Chaos.Events ??= new();
        s.Scoring ??= new();
        s.Awards ??= new();
        s.Awards.Disabled ??= new();
        s.Area ??= new();
        s.Area.Checkpoints ??= new();
        s.Area.ExtraTerritories ??= new();
        s.Tournament ??= new();
        s.Tournament.ModeRotation ??= new();
        s.Tournament.Prizes ??= new();
        s.PresetName = Text(s.PresetName, 32);
        s.Movement.Notes = Text(s.Movement.Notes, 300);
        if (!Enum.IsDefined(s.Mode)) s.Mode = GameModeId.Classic;

        var t = s.Timing;
        t.PreparationSeconds = Clamp(t.PreparationSeconds, 0, 120, "preparation", problems);
        t.HidingSeconds = Clamp(t.HidingSeconds, 10, 900, "hiding time", problems);
        t.SeekingSeconds = Clamp(t.SeekingSeconds, 60, 7200, "seeking time", problems);
        t.Rounds = Clamp(t.Rounds, 1, 20, "rounds", problems);
        t.IntermissionSeconds = Clamp(t.IntermissionSeconds, 0, 600, "break", problems);
        t.RoundResultsSeconds = Clamp(t.RoundResultsSeconds, 5, 300, "results time", problems);
        t.ReadyCheckSeconds = Clamp(t.ReadyCheckSeconds, 10, 300, "ready check", problems);
        t.SuddenDeathSeconds = Clamp(t.SuddenDeathSeconds, 30, 900, "sudden death", problems);

        var p = s.Players;
        p.MaxPlayers = Clamp(p.MaxPlayers, 2, ProtocolInfo.MaxPlayersHardLimit, "player limit", problems);
        p.SeekerCount = Clamp(p.SeekerCount, 1, Math.Max(1, p.MaxPlayers - 1), "seekers", problems);
        p.Lives = Clamp(p.Lives, 1, 9, "lives", problems);
        p.RelocationCooldownSeconds = Clamp(p.RelocationCooldownSeconds, 0, 600, "relocation cooldown", problems);
        p.DisconnectGraceSeconds = Clamp(p.DisconnectGraceSeconds, 0, 900, "disconnect grace", problems);

        var c = s.Catch;
        c.ConfirmTimeoutSeconds = Clamp(c.ConfirmTimeoutSeconds, 10, 300, "confirm timeout", problems);
        c.SeekerCooldownSeconds = Clamp(c.SeekerCooldownSeconds, 0, 120, "catch cooldown", problems);
        c.ImmunitySeconds = Clamp(c.ImmunitySeconds, 0, 120, "immunity", problems);
        c.MaxDistance = ClampF(c.MaxDistance, 0, 50, "catch distance", problems);
        c.MaxGuesses = Clamp(c.MaxGuesses, 0, 50, "guesses", problems);
        c.IncorrectGuessPenalty = Clamp(c.IncorrectGuessPenalty, 0, 500, "guess penalty", problems);

        var h = s.Hints;
        h.HotColdCooldownSeconds = Clamp(h.HotColdCooldownSeconds, 15, 900, "hint cooldown", problems);
        h.HotColdRoomLimitPerMinute = Clamp(h.HotColdRoomLimitPerMinute, 1, 10, "room hint limit", problems);
        h.VeryHotWithin = ClampF(h.VeryHotWithin, 3, 200, "very hot band", problems);
        h.HotWithin = ClampF(Math.Max(h.HotWithin, h.VeryHotWithin + 1), 4, 300, "hot band", problems);
        h.WarmWithin = ClampF(Math.Max(h.WarmWithin, h.HotWithin + 1), 5, 500, "warm band", problems);
        h.ColdWithin = ClampF(Math.Max(h.ColdWithin, h.WarmWithin + 1), 6, 1000, "cold band", problems);
        h.TimedClueIntervalSeconds = h.TimedClueIntervalSeconds == 0 ? 0 : Clamp(h.TimedClueIntervalSeconds, 60, 1800, "timed clues", problems);

        var ch = s.Chaos;
        ch.MinIntervalSeconds = Clamp(ch.MinIntervalSeconds, 10, 900, "chaos minimum interval", problems);
        ch.MaxIntervalSeconds = Clamp(Math.Max(ch.MaxIntervalSeconds, ch.MinIntervalSeconds), 10, 1800, "chaos maximum interval", problems);
        ch.MaxSimultaneous = Clamp(ch.MaxSimultaneous, 1, 5, "simultaneous events", problems);
        ch.SuddenDeathHiderThreshold = Clamp(ch.SuddenDeathHiderThreshold, 1, 5, "sudden death threshold", problems);
        foreach (var key in ch.Events.Keys.ToList())
        {
            if (Chaos.ChaosCatalog.Find(key) == null) { ch.Events.Remove(key); continue; }
            var o = ch.Events[key] ??= new();
            if (o.Weight is { } w) o.Weight = Math.Clamp(w, 0, 100);
        }

        var sc = s.Scoring;
        foreach (var prop in typeof(ScoringRules).GetProperties())
        {
            var v = (int)prop.GetValue(sc)!;
            if (v < 0 || v > 1000) prop.SetValue(sc, Math.Clamp(v, 0, 1000));
        }

        var a = s.Area;
        a.TerritoryName = Text(a.TerritoryName, 64);
        a.Radius = ClampF(a.Radius, 1, 2000, "boundary radius", problems);
        if (a.MaxX < a.MinX) (a.MinX, a.MaxX) = (a.MaxX, a.MinX);
        if (a.MaxZ < a.MinZ) (a.MinZ, a.MaxZ) = (a.MaxZ, a.MinZ);
        if (a.MaxY < a.MinY) (a.MinY, a.MaxY) = (a.MaxY, a.MinY);
        if (a.Checkpoints.Count > 10) a.Checkpoints.RemoveRange(10, a.Checkpoints.Count - 10);
        foreach (var cp in a.Checkpoints)
        {
            cp.Name = Text(cp.Name, 32);
            cp.Radius = Math.Clamp(cp.Radius, 2, 100);
        }
        if (a.ExtraTerritories.Count > 10) a.ExtraTerritories.RemoveRange(10, a.ExtraTerritories.Count - 10);

        var tr = s.Tournament;
        tr.ModeRotation = tr.ModeRotation.Where(Enum.IsDefined).Take(20).ToList();
        if (tr.Prizes.Count > 10) tr.Prizes.RemoveRange(10, tr.Prizes.Count - 10);
        foreach (var prize in tr.Prizes)
        {
            prize.Description = Text(prize.Description, 80);
            prize.Place = Math.Clamp(prize.Place, 1, 48);
        }

        if (s.Awards.Disabled.Count > 20) s.Awards.Disabled = s.Awards.Disabled.Take(20).ToList();
        return problems;
    }

    private static string Text(string? v, int max) => Engine.TextRules.Clean(v, max);

    private static int Clamp(int v, int min, int max, string name, List<string> problems)
    {
        if (v >= min && v <= max) return v;
        problems.Add($"{name} set to {Math.Clamp(v, min, max)}");
        return Math.Clamp(v, min, max);
    }

    private static float ClampF(float v, float min, float max, string name, List<string> problems)
    {
        if (float.IsNaN(v)) v = min;
        if (v >= min && v <= max) return v;
        problems.Add($"{name} set to {Math.Clamp(v, min, max)}");
        return Math.Clamp(v, min, max);
    }
}
