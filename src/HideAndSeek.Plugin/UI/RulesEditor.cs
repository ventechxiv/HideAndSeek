using System.Numerics;
using Dalamud.Bindings.ImGui;
using HideAndSeek.Core.Chaos;
using HideAndSeek.Core.Modes;
using HideAndSeek.Core.Scoring;
using HideAndSeek.Protocol;

namespace HideAndSeek.Plugin.UI;

/// <summary>Edits a <see cref="MatchSettings"/> in place. Used by the preset tab and the host panel.</summary>
public static class RulesEditor
{
    private static readonly string[] ModeNames = GameModes.All.Select(m => m.Name).ToArray();

    public static bool Draw(MatchSettings s, bool compact = false)
    {
        var changed = false;
        ImGui.PushItemWidth(180);

        var mode = (int)s.Mode;
        if (ImGui.Combo("Game mode", ref mode, ModeNames, ModeNames.Length)) { s.Mode = (GameModeId)mode; changed = true; }
        Theme.Dimmed(GameModes.Get(s.Mode).Summary);

        if (ImGui.CollapsingHeader("Timing", compact ? ImGuiTreeNodeFlags.None : ImGuiTreeNodeFlags.DefaultOpen))
        {
            changed |= Seconds("Preparation countdown", s.Timing, t => t.PreparationSeconds, (t, v) => t.PreparationSeconds = v, 0, 120);
            changed |= Seconds("Hiding time", s.Timing, t => t.HidingSeconds, (t, v) => t.HidingSeconds = v, 10, 900);
            changed |= Minutes("Seeking time", s.Timing, t => t.SeekingSeconds, (t, v) => t.SeekingSeconds = v, 1, 120);
            changed |= Int("Rounds", s.Timing, t => t.Rounds, (t, v) => t.Rounds = v, 1, 20);
            changed |= Seconds("Break between rounds", s.Timing, t => t.IntermissionSeconds, (t, v) => t.IntermissionSeconds = v, 0, 600);
            changed |= Seconds("Sudden death length", s.Timing, t => t.SuddenDeathSeconds, (t, v) => t.SuddenDeathSeconds = v, 30, 900);
        }

        if (ImGui.CollapsingHeader("Players and roles"))
        {
            var p = s.Players;
            changed |= Int("Seekers", p, x => x.SeekerCount, (x, v) => x.SeekerCount = v, 1, 12);
            var assign = (int)p.Assignment;
            if (ImGui.Combo("Seeker selection", ref assign, ["Random", "Host picks (manual)", "Rotate each round"], 3)) { p.Assignment = (SeekerSelection)assign; changed = true; }
            changed |= Int("Lives", p, x => x.Lives, (x, v) => x.Lives = v, 1, 9);
            var caught = (int)p.WhenCaught;
            if (ImGui.Combo("When caught", ref caught, ["Become a spectator", "Become a seeker", "Stay out"], 3)) { p.WhenCaught = (CaughtOutcome)caught; changed = true; }
            changed |= Check("Hiders may relocate", p.HidersCanRelocate, v => p.HidersCanRelocate = v);
            if (p.HidersCanRelocate || s.Mode == GameModeId.HideAndSneak)
                changed |= Seconds("Relocation cooldown", p, x => x.RelocationCooldownSeconds, (x, v) => x.RelocationCooldownSeconds = v, 0, 600);
            changed |= Int("Player limit", p, x => x.MaxPlayers, (x, v) => x.MaxPlayers = v, 2, ProtocolInfo.MaxPlayersHardLimit);
            changed |= Check("Allow late joining", p.AllowLateJoin, v => p.AllowLateJoin = v);
            changed |= Check("Allow spectators", p.AllowSpectators, v => p.AllowSpectators = v);
            changed |= Seconds("Disconnect grace period", p, x => x.DisconnectGraceSeconds, (x, v) => x.DisconnectGraceSeconds = v, 0, 900);
            Theme.Help("How long a disconnected player keeps their place before the host should act. Reconnecting within it restores everything.");
        }

        if (ImGui.CollapsingHeader("Movement rules (voluntary)"))
        {
            Theme.Dimmed("These are honour rules. The plugin never blocks controls; it can warn and report possible issues to the host.");
            var m = s.Movement;
            changed |= Check("Mounts", m.Mounts, v => m.Mounts = v);
            changed |= Check("Flying", m.Flying, v => m.Flying = v);
            changed |= Check("Sprint", m.Sprint, v => m.Sprint = v);
            changed |= Check("Teleport", m.Teleport, v => m.Teleport = v);
            changed |= Check("Zone changes", m.ZoneTransitions, v => m.ZoneTransitions = v);
            changed |= Check("Indoor hiding", m.IndoorHiding, v => m.IndoorHiding = v);
            changed |= Check("Hiding in housing furniture", m.FurnitureHiding, v => m.FurnitureHiding = v);
            var notes = m.Notes;
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputTextWithHint("##notes", "Extra house rules (e.g. no hiding on rooftops)", ref notes, 300)) { m.Notes = notes; changed = true; }
        }

        if (ImGui.CollapsingHeader("Catching"))
        {
            var c = s.Catch;
            changed |= Check("Hider must confirm catches", c.RequireConfirmation, v => c.RequireConfirmation = v);
            Theme.Help("When off, a catch is confirmed automatically only if both players share positions and are within the catch distance. Otherwise it still needs confirmation.");
            changed |= Seconds("Confirmation timeout", c, x => x.ConfirmTimeoutSeconds, (x, v) => x.ConfirmTimeoutSeconds = v, 10, 300);
            changed |= Seconds("Seeker catch cooldown", c, x => x.SeekerCooldownSeconds, (x, v) => x.SeekerCooldownSeconds = v, 0, 120);
            changed |= Seconds("Immunity after losing a life", c, x => x.ImmunitySeconds, (x, v) => x.ImmunitySeconds = v, 0, 120);
            var dist = c.MaxDistance;
            if (ImGui.SliderFloat("Catch distance (yalms, 0 = off)", ref dist, 0, 50, "%.0f")) { c.MaxDistance = dist; changed = true; }
            Theme.Help("Only checked when both players opted into position sharing.");
            changed |= Int("Guesses per round (0 = unlimited)", c, x => x.MaxGuesses, (x, v) => x.MaxGuesses = v, 0, 50);
            changed |= Int("Wrong guess penalty", c, x => x.IncorrectGuessPenalty, (x, v) => x.IncorrectGuessPenalty = v, 0, 500);
        }

        if (ImGui.CollapsingHeader("Hints"))
        {
            var h = s.Hints;
            var level = (int)h.Level;
            if (ImGui.Combo("Hint level", ref level, ["Manual (clues only)", "Limited", "Enabled"], 3)) { h.Level = (HintLevel)level; changed = true; }
            changed |= Check("Location hints (hot/cold, zone)", h.LocationHints, v => h.LocationHints = v);
            Theme.Help("Uses positions of players who opted in. Seekers only ever see a band like Warm or Very Hot, never coordinates.");
            changed |= Seconds("Hot/cold cooldown", h, x => x.HotColdCooldownSeconds, (x, v) => x.HotColdCooldownSeconds = v, 15, 900);
            changed |= Int("Room hint limit per minute", h, x => x.HotColdRoomLimitPerMinute, (x, v) => x.HotColdRoomLimitPerMinute = v, 1, 10);
            Theme.Help("Shared by all seekers, so a team can't triangulate by asking many times at once.");
            changed |= Seconds("Timed clue requests (0 = off)", h, x => x.TimedClueIntervalSeconds, (x, v) => x.TimedClueIntervalSeconds = v, 0, 1800);
            changed |= Check("More hints when one hider is left", h.LastHiderAssistance, v => h.LastHiderAssistance = v);
            if (!compact)
            {
                changed |= Float("Very hot within", h, x => x.VeryHotWithin, (x, v) => x.VeryHotWithin = v);
                changed |= Float("Hot within", h, x => x.HotWithin, (x, v) => x.HotWithin = v);
                changed |= Float("Warm within", h, x => x.WarmWithin, (x, v) => x.WarmWithin = v);
                changed |= Float("Cold within", h, x => x.ColdWithin, (x, v) => x.ColdWithin = v);
            }
        }

        if (ImGui.CollapsingHeader("Kitty Chaos events"))
        {
            changed |= DrawChaos(s);
        }

        if (ImGui.CollapsingHeader("Scoring and awards"))
        {
            var sc = s.Scoring;
            changed |= Int("Catch", sc, x => x.Catch, (x, v) => x.Catch = v, 0, 1000);
            changed |= Int("Survival per minute", sc, x => x.SurvivalPerMinute, (x, v) => x.SurvivalPerMinute = v, 0, 1000);
            changed |= Int("Round win", sc, x => x.RoundWin, (x, v) => x.RoundWin = v, 0, 1000);
            changed |= Int("Seeker team win bonus", sc, x => x.SeekerWin, (x, v) => x.SeekerWin = v, 0, 1000);
            changed |= Int("Hider win bonus", sc, x => x.HiderWin, (x, v) => x.HiderWin = v, 0, 1000);
            changed |= Int("Final hider bonus", sc, x => x.FinalHider, (x, v) => x.FinalHider = v, 0, 1000);
            changed |= Int("Quick catch bonus", sc, x => x.QuickCatchBonus, (x, v) => x.QuickCatchBonus = v, 0, 1000);
            changed |= Seconds("…if within", sc, x => x.QuickCatchWithinSeconds, (x, v) => x.QuickCatchWithinSeconds = v, 10, 900);
            changed |= Int("Challenge completed (default)", sc, x => x.ChallengeComplete, (x, v) => x.ChallengeComplete = v, 0, 1000);
            changed |= Int("Challenge failed (default)", sc, x => x.ChallengeFailed, (x, v) => x.ChallengeFailed = v, 0, 1000);
            changed |= Int("Left the area (host penalty button)", sc, x => x.LeftArea, (x, v) => x.LeftArea = v, 0, 1000);
            changed |= Int("Rule violation (host penalty button)", sc, x => x.RuleViolation, (x, v) => x.RuleViolation = v, 0, 1000);
            ImGui.Separator();
            var a = s.Awards;
            changed |= Check("End-of-round awards", a.Enabled, v => a.Enabled = v);
            changed |= Check("Kitty-themed award names", a.ThemedNames, v => a.ThemedNames = v);
            foreach (var award in AwardCalculator.All)
            {
                var on = !a.Disabled.Contains(award.Id);
                if (ImGui.Checkbox($"{(a.ThemedNames ? award.ThemedName : award.NeutralName)}##aw{award.Id}", ref on))
                {
                    if (on) a.Disabled.Remove(award.Id);
                    else a.Disabled.Add(award.Id);
                    changed = true;
                }
                Theme.Tooltip(award.Description);
            }
        }

        ImGui.PopItemWidth();
        return changed;
    }

    public static bool DrawChaos(MatchSettings s)
    {
        var changed = false;
        var ch = s.Chaos;
        var forced = GameModes.Get(s.Mode).ChaosAlwaysOn;
        if (forced) Theme.Dimmed("Kitty Chaos mode always has chaos events.");
        else changed |= Check("Enable chaos events in this mode", ch.Enabled, v => ch.Enabled = v);
        changed |= Seconds("Minimum time between events", ch, x => x.MinIntervalSeconds, (x, v) => x.MinIntervalSeconds = v, 10, 900);
        changed |= Seconds("Maximum time between events", ch, x => x.MaxIntervalSeconds, (x, v) => x.MaxIntervalSeconds = v, 10, 1800);
        changed |= Int("Max simultaneous events", ch, x => x.MaxSimultaneous, (x, v) => x.MaxSimultaneous = v, 1, 5);
        var diff = (int)ch.Difficulty;
        if (ImGui.Combo("Difficulty", ref diff, ["Gentle (longer timers, no penalties)", "Normal", "Wild (short timers, double penalties)"], 3)) { ch.Difficulty = (ChaosDifficulty)diff; changed = true; }
        var target = (int)ch.Targeting;
        if (ImGui.Combo("Who is affected", ref target, ["Everyone of the role", "Selected players"], 2)) { ch.Targeting = (ChaosTargetMode)target; changed = true; }
        changed |= Check("Events may repeat in a round", ch.AllowRepeats, v => ch.AllowRepeats = v);
        changed |= Int("Sudden death at hiders left", ch, x => x.SuddenDeathHiderThreshold, (x, v) => x.SuddenDeathHiderThreshold = v, 1, 5);

        if (ImGui.BeginTable("##chaosevents", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
        {
            ImGui.TableSetupColumn("On", ImGuiTableColumnFlags.WidthFixed, 30);
            ImGui.TableSetupColumn("Event");
            ImGui.TableSetupColumn("Weight", ImGuiTableColumnFlags.WidthFixed, 110);
            ImGui.TableHeadersRow();
            foreach (var e in ChaosCatalog.All)
            {
                var o = ch.Events.GetValueOrDefault(e.Id);
                var enabled = o?.Enabled ?? true;
                var weight = o?.Weight ?? e.Weight;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Checkbox("##on" + e.Id, ref enabled))
                {
                    (ch.Events[e.Id] = o ?? new ChaosEventOverride()).Enabled = enabled;
                    changed = true;
                }
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(s.Awards.ThemedNames ? e.Name : e.NeutralName);
                if (!e.Modes.Contains(s.Mode)) { ImGui.SameLine(); Theme.Dimmed("(not in this mode)"); }
                Theme.Tooltip(e.Description + (e.ConflictsWith.Count > 0 ? "\nNever together with: " + string.Join(", ", e.ConflictsWith.Select(c => ChaosCatalog.Find(c)!.Name)) : ""));
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(100);
                if (ImGui.SliderInt("##w" + e.Id, ref weight, 0, 50))
                {
                    (ch.Events[e.Id] = o ?? new ChaosEventOverride()).Weight = weight;
                    changed = true;
                }
            }
            ImGui.EndTable();
        }
        return changed;
    }

    private static bool Check(string label, bool value, Action<bool> set)
    {
        if (!ImGui.Checkbox(label, ref value)) return false;
        set(value);
        return true;
    }

    private static bool Int<T>(string label, T obj, Func<T, int> get, Action<T, int> set, int min, int max)
    {
        var v = get(obj);
        if (!ImGui.InputInt(label, ref v)) return false;
        set(obj, Math.Clamp(v, min, max));
        return true;
    }

    private static bool Float<T>(string label, T obj, Func<T, float> get, Action<T, float> set)
    {
        var v = get(obj);
        if (!ImGui.InputFloat(label, ref v, 1, 5, "%.0f")) return false;
        set(obj, Math.Clamp(v, 1, 1000));
        return true;
    }

    private static bool Seconds<T>(string label, T obj, Func<T, int> get, Action<T, int> set, int min, int max)
    {
        var v = get(obj);
        if (!ImGui.SliderInt(label, ref v, min, max, "%d s")) return false;
        set(obj, v);
        return true;
    }

    private static bool Minutes<T>(string label, T obj, Func<T, int> get, Action<T, int> set, int min, int max)
    {
        var v = get(obj) / 60;
        if (!ImGui.SliderInt(label, ref v, min, max, "%d min")) return false;
        set(obj, v * 60);
        return true;
    }

    /// <summary>Short human summary used in lobby and HUD tooltips.</summary>
    public static IEnumerable<(string Label, string Value)> Summary(MatchSettings s)
    {
        yield return ("Mode", GameModes.Get(s.Mode).Name);
        yield return ("Hiding time", $"{s.Timing.HidingSeconds}s");
        yield return ("Seeking time", $"{s.Timing.SeekingSeconds / 60} min");
        yield return ("Seekers", s.Players.SeekerCount.ToString());
        yield return ("Hider movement", s.Players.HidersCanRelocate || GameModes.Get(s.Mode).AllowsRelocation(s) ? "Yes" : "No");
        yield return ("Mounts", s.Movement.Mounts ? "Yes" : "No");
        yield return ("Flying", s.Movement.Flying ? "Yes" : "No");
        yield return ("Hints", s.Hints.Level.ToString());
        var chaos = s.Chaos.Enabled || GameModes.Get(s.Mode).ChaosAlwaysOn;
        yield return ("Chaos events", chaos ? "On" : "Off");
        yield return ("Event interval", chaos ? $"{s.Chaos.MinIntervalSeconds}–{s.Chaos.MaxIntervalSeconds}s" : "—");
        yield return ("Lives", s.Players.Lives.ToString());
        yield return ("Rounds", s.Timing.Rounds.ToString());
    }

    public static void SummaryTable(MatchSettings s)
    {
        if (!ImGui.BeginTable("##summary", 2, ImGuiTableFlags.RowBg)) return;
        foreach (var (label, value) in Summary(s))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            Theme.Dimmed(label);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(value);
        }
        ImGui.EndTable();
        if (!string.IsNullOrWhiteSpace(s.Movement.Notes)) ImGui.TextWrapped("House rules: " + s.Movement.Notes);
    }

    public static Vector4 RoleColor(PlayerRole r) => r switch
    {
        PlayerRole.Seeker => Theme.Bad,
        PlayerRole.Hider => Theme.Good,
        _ => Theme.Dim,
    };
}
