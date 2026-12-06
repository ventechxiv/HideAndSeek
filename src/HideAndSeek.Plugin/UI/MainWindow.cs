using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Windowing;
using HideAndSeek.Core.Chaos;
using HideAndSeek.Core.Modes;
using HideAndSeek.Core.Rules;
using HideAndSeek.Core.Scoring;
using HideAndSeek.Plugin.Game;
using HideAndSeek.Plugin.Net;
using HideAndSeek.Protocol;

namespace HideAndSeek.Plugin.UI;

public enum MainTab
{
    Play,
    GameModes,
    Presets,
    Leaderboards,
    History,
    Achievements,
    Settings,
    Help,
}

public sealed class MainWindow : Window
{
    private readonly GameSession session;
    private readonly PluginSettings settings;
    private readonly Action save;
    private readonly Action openLobby;
    private readonly Action openChangelog;
    private MainTab? requested;

    private string joinCode = "";
    private bool joinAsSpectator;
    private string presetChoice;
    private MatchSettings editing;
    private string presetName = "";
    private string importText = "";
    private string presetMessage = "";
    private string busy = "";

    private LeaderboardScope boardScope = LeaderboardScope.Personal;
    private int boardMode = -1;
    private int boardRuleset = -1;
    private List<LeaderboardEntry>? board;
    private List<MatchHistoryEntry>? history;
    private string dataMessage = "";
    private bool confirmDelete;

    public MainWindow(GameSession session, PluginSettings settings, Action save, Action openLobby, Action openChangelog)
        : base("Hide and Seek###HideAndSeekMain")
    {
        this.session = session;
        this.settings = settings;
        this.save = save;
        this.openLobby = openLobby;
        this.openChangelog = openChangelog;
        presetChoice = settings.LastPreset;
        editing = LoadPreset(presetChoice);
        Size = new Vector2(620, 640);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(480, 400), MaximumSize = new Vector2(1600, 1600) };
    }

    public void Open(MainTab tab)
    {
        requested = tab;
        IsOpen = true;
    }

    public override void PreDraw() => Theme.Push();
    public override void PostDraw() => Theme.Pop();

    private MatchSettings LoadPreset(string name) =>
        settings.SavedPresets.TryGetValue(name, out var saved) ? Presets.Clone(saved) : Presets.Create(name);

    public override void Draw()
    {
        ImGui.SetWindowFontScale(settings.UiScale);
        if (!ImGui.BeginTabBar("##maintabs")) return;
        Tab(MainTab.Play, "Play", DrawPlay);
        Tab(MainTab.GameModes, "Game Modes", DrawModes);
        Tab(MainTab.Presets, "Rule Presets", DrawPresets);
        Tab(MainTab.Leaderboards, "Leaderboards", DrawLeaderboards);
        Tab(MainTab.History, "Match History", DrawHistory);
        Tab(MainTab.Achievements, "Achievements", DrawAchievements);
        Tab(MainTab.Settings, "Settings", DrawSettings);
        Tab(MainTab.Help, "Help", DrawHelp);
        ImGui.EndTabBar();
        requested = null;
    }

    private void Tab(MainTab tab, string label, Action draw)
    {
        var flags = requested == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        var open = true;
        if (!ImGui.BeginTabItem(Loc.T(label) + "###" + tab, ref open, flags)) return;
        ImGui.BeginChild("##" + tab, Vector2.Zero, false);
        draw();
        ImGui.EndChild();
        ImGui.EndTabItem();
    }

    private void Run(string what, Func<Task<string?>> action)
    {
        busy = what;
        _ = Task.Run(async () =>
        {
            var error = await action();
            busy = "";
            if (error != null) session.Local(error, NoticeKind.Error);
            else if (session.View != null) openLobby();
        });
    }

    // ───────────── Play ─────────────

    private void DrawPlay()
    {
        var client = session.Client;
        var urlError = GameClient.ValidateServerUrl(settings.ServerUrl, out var insecure);
        if (urlError != null)
        {
            ImGui.TextColored(Theme.Chaos, urlError);
            if (ImGui.Button("Open connection settings")) requested = MainTab.Settings;
            ImGui.Separator();
        }
        else if (insecure) ImGui.TextColored(Theme.Chaos, "Warning: this server address is not encrypted (http). Use https:// for public servers.");

        if (session.Game.InPvP) ImGui.TextColored(Theme.Bad, "Hide and Seek is disabled in PvP areas.");

        if (client.View is { } view)
        {
            ImGui.TextUnformatted($"You are in lobby {view.RoomCode} ({HudWindow.PhaseLabel(view.Phase).ToLowerInvariant()}).");
            if (ImGui.Button("Open lobby")) openLobby();
            ImGui.SameLine();
            if (ImGui.Button("Leave lobby")) _ = client.Leave();
            return;
        }

        ImGui.TextUnformatted("Your display name");
        var name = settings.DisplayName;
        ImGui.SetNextItemWidth(220);
        if (ImGui.InputText("##name", ref name, ProtocolInfo.MaxNameLength)) { settings.DisplayName = name; save(); }
        ImGui.SameLine();
        if (ImGui.SmallButton("Use character name") && session.Game.CharacterName.Length > 0) { settings.DisplayName = session.Game.CharacterName; save(); }
        var nameOk = settings.DisplayName.Trim().Length >= 2;
        if (!nameOk) Theme.Dimmed("Pick a name of at least 2 characters.");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextUnformatted("Create a private lobby");
        ImGui.SetNextItemWidth(220);
        if (ImGui.BeginCombo("Rules", presetChoice))
        {
            foreach (var n in Presets.Names.Concat(settings.SavedPresets.Keys.Where(k => !Presets.Names.Contains(k))))
            {
                if (ImGui.Selectable(n, n == presetChoice))
                {
                    presetChoice = n;
                    editing = LoadPreset(n);
                    settings.LastPreset = n;
                    save();
                }
            }
            ImGui.EndCombo();
        }
        RulesEditor.SummaryTable(editing);
        ImGui.BeginDisabled(!nameOk || urlError != null || busy.Length > 0 || session.Game.InPvP);
        if (ImGui.Button("Create Lobby", new Vector2(160, 0))) Run("Creating…", () => client.Create(Presets.Clone(editing)));
        ImGui.EndDisabled();
        Theme.Dimmed("Lobbies are private: only people with the room code can join.");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextUnformatted("Join a lobby");
        ImGui.SetNextItemWidth(160);
        ImGui.InputTextWithHint("##code", "HS-XXXXXX", ref joinCode, 16);
        ImGui.SameLine();
        ImGui.Checkbox("Just watch", ref joinAsSpectator);
        ImGui.BeginDisabled(!nameOk || urlError != null || joinCode.Trim().Length < 4 || busy.Length > 0 || session.Game.InPvP);
        if (ImGui.Button("Join Lobby", new Vector2(160, 0))) Run("Joining…", () => client.Join(joinCode, joinAsSpectator));
        ImGui.EndDisabled();
        Theme.Dimmed("You don't need to be in the same party, world or data centre.");

        if (settings.ResumeToken.Length > 0)
        {
            ImGui.Spacing();
            if (ImGui.Button($"Reconnect to {settings.ResumeRoomCode}")) Run("Reconnecting…", client.ResumeSaved);
        }
        if (busy.Length > 0) Theme.Dimmed(busy);
        else if (client.LastError.Length > 0) ImGui.TextColored(Theme.Chaos, client.LastError);
    }

    public void PrefillJoin(string code) => joinCode = code;

    // ───────────── Modes ─────────────

    private static void DrawModes()
    {
        foreach (var mode in GameModes.All)
        {
            if (!ImGui.CollapsingHeader(mode.Name)) continue;
            ImGui.TextColored(Theme.Accent, mode.Summary);
            ImGui.TextWrapped(mode.HowToPlay);
            ImGui.Spacing();
        }
        ImGui.Separator();
        if (ImGui.CollapsingHeader("Kitty Chaos events"))
        {
            foreach (var e in ChaosCatalog.All)
            {
                ImGui.TextColored(Theme.Chaos, e.Name);
                ImGui.SameLine();
                Theme.Dimmed($"({e.NeutralName})");
                ImGui.TextWrapped(e.Description);
            }
        }
    }

    // ───────────── Presets ─────────────

    private void DrawPresets()
    {
        ImGui.TextWrapped("Pick a starting point, adjust the rules, and save it as your own preset. The host can also change rules inside a lobby.");
        ImGui.SetNextItemWidth(220);
        if (ImGui.BeginCombo("Start from", presetChoice))
        {
            foreach (var n in Presets.Names.Concat(settings.SavedPresets.Keys.Where(k => !Presets.Names.Contains(k))))
            {
                if (ImGui.Selectable(n, n == presetChoice))
                {
                    presetChoice = n;
                    editing = LoadPreset(n);
                    presetName = Presets.Names.Contains(n) ? "" : n;
                }
            }
            ImGui.EndCombo();
        }
        Theme.Dimmed(Presets.Classify(editing) == RulesetClass.Standard ? "Standard ruleset: counts toward standard leaderboards." : "Customized ruleset: statistics are filed separately.");
        RulesEditor.Draw(editing);
        ImGui.Separator();
        ImGui.SetNextItemWidth(220);
        ImGui.InputTextWithHint("##presetname", "My preset name", ref presetName, 32);
        ImGui.SameLine();
        ImGui.BeginDisabled(presetName.Trim().Length == 0);
        if (ImGui.Button("Save preset"))
        {
            editing.PresetName = presetName.Trim();
            SettingsValidator.Normalize(editing);
            settings.SavedPresets[editing.PresetName] = Presets.Clone(editing);
            presetChoice = editing.PresetName;
            save();
            presetMessage = "Saved.";
        }
        ImGui.EndDisabled();
        if (settings.SavedPresets.ContainsKey(presetChoice))
        {
            ImGui.SameLine();
            if (ImGui.Button("Delete preset"))
            {
                settings.SavedPresets.Remove(presetChoice);
                presetChoice = Presets.Casual;
                editing = Presets.Create(presetChoice);
                save();
            }
        }
        if (ImGui.Button("Copy rules to clipboard"))
        {
            ImGui.SetClipboardText(Presets.Export(editing));
            presetMessage = "Rules copied. Share them with other hosts.";
        }
        ImGui.SameLine();
        if (ImGui.Button("Import from clipboard"))
        {
            importText = ImGui.GetClipboardText() ?? "";
            var imported = Presets.Import(importText, out var error);
            if (imported != null)
            {
                editing = imported;
                presetName = imported.PresetName;
            }
            presetMessage = imported == null ? error : error.Length > 0 ? error : "Imported. Save it to keep it.";
        }
        if (presetMessage.Length > 0) Theme.Dimmed(presetMessage);
    }

    // ───────────── Leaderboards / history / achievements ─────────────

    private void DrawLeaderboards()
    {
        var scope = (int)boardScope;
        ImGui.SetNextItemWidth(160);
        if (ImGui.Combo("Board", ref scope, ["Current lobby", "My stats", "All-time (opt-in players)"], 3)) { boardScope = (LeaderboardScope)scope; board = null; }
        ImGui.SameLine();
        var modes = new[] { "All modes" }.Concat(GameModes.All.Select(m => m.Name)).ToArray();
        var mode = boardMode + 1;
        ImGui.SetNextItemWidth(160);
        if (ImGui.Combo("##mode", ref mode, modes, modes.Length)) { boardMode = mode - 1; board = null; }
        ImGui.SameLine();
        var rs = boardRuleset + 1;
        ImGui.SetNextItemWidth(130);
        if (ImGui.Combo("##rules", ref rs, ["Any rules", "Standard", "Customized"], 3)) { boardRuleset = rs - 1; board = null; }
        Theme.Dimmed("Standard = an unmodified built-in preset. Customized rounds are kept apart so radically different rules aren't compared.");
        if (!settings.ShareStats) ImGui.TextColored(Theme.Chaos, "You haven't opted into statistics. Turn it on in Settings → Privacy.");

        if (ImGui.Button("Refresh") || board == null && busy.Length == 0)
        {
            board = new();
            var q = new LeaderboardQuery
            {
                Scope = boardScope,
                Mode = boardMode >= 0 ? (GameModeId)boardMode : null,
                Ruleset = boardRuleset >= 0 ? (RulesetClass)boardRuleset : null,
            };
            if (GameClient.ValidateServerUrl(settings.ServerUrl, out _) == null)
                _ = Task.Run(async () => board = await session.Client.Leaderboard(q));
        }
        if (board == null || board.Count == 0)
        {
            Theme.Dimmed("No entries yet.");
            return;
        }
        if (!ImGui.BeginTable("##board", 8, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollX | ImGuiTableFlags.Resizable)) return;
        foreach (var h in new[] { "#", "Name", "Rounds", "Wins", "Catches", "Best survival", "Streak (best)", "Tourney wins" }) ImGui.TableSetupColumn(h);
        ImGui.TableHeadersRow();
        foreach (var e in board)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextUnformatted(e.Rank.ToString());
            ImGui.TableNextColumn(); ImGui.TextUnformatted(e.Name);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(e.Games.ToString());
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{e.Wins} ({e.SeekerWins}S/{e.HiderWins}H)");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(e.Catches.ToString());
            ImGui.TableNextColumn(); ImGui.TextUnformatted(AwardCalculator.Duration(e.LongestSurvivalMs));
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{e.CurrentStreak} ({e.LongestStreak})");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(e.TournamentWins.ToString());
        }
        ImGui.EndTable();
        if (boardScope == LeaderboardScope.Personal && board.Count == 1)
        {
            var e = board[0];
            Theme.Dimmed($"Average survival {AwardCalculator.Duration(e.AverageSurvivalMs)} · fastest catch {(e.FastestCatchMs > 0 ? AwardCalculator.Duration(e.FastestCatchMs) : "—")} · chaos challenges {e.ChaosCompleted} · awards {e.Awards}");
        }
    }

    private void DrawHistory()
    {
        if (!settings.ShareStats) Theme.Dimmed("Match history is stored on the server only if you opt into statistics (Settings → Privacy).");
        if (ImGui.Button("Refresh") || history == null)
        {
            history = new();
            if (GameClient.ValidateServerUrl(settings.ServerUrl, out _) == null)
                _ = Task.Run(async () => history = await session.Client.History());
        }
        if (history.Count == 0)
        {
            Theme.Dimmed("No rounds recorded yet.");
            return;
        }
        if (!ImGui.BeginTable("##hist", 7, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollX)) return;
        foreach (var h in new[] { "When", "Mode", "Rules", "Role", "Result", "Points", "Awards" }) ImGui.TableSetupColumn(h);
        ImGui.TableHeadersRow();
        foreach (var h in history)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextUnformatted(DateTimeOffset.FromUnixTimeMilliseconds(h.EndedAtMs).ToLocalTime().ToString("MMM d HH:mm"));
            ImGui.TableNextColumn(); ImGui.TextUnformatted(HudWindow.ModeName(h.Mode));
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{h.PresetName} ({h.Ruleset})");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(h.YourRole.ToString());
            ImGui.TableNextColumn(); ImGui.TextColored(h.YouWon ? Theme.Good : Theme.Dim, h.YouWon ? "Won" : "Lost");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(h.YourPoints.ToString());
            ImGui.TableNextColumn(); ImGui.TextUnformatted(h.Awards);
        }
        ImGui.EndTable();
    }

    private void DrawAchievements()
    {
        ImGui.TextWrapped("Awards are handed out at the end of every round. Hosts can switch them off or use neutral names.");
        var earned = (history ?? []).SelectMany(h => h.Awards.Split(", ", StringSplitOptions.RemoveEmptyEntries)).GroupBy(a => a).ToDictionary(g => g.Key, g => g.Count());
        if (history == null) Theme.Dimmed("Open Match History once to load your awards.");
        if (!ImGui.BeginTable("##awards", 3, ImGuiTableFlags.RowBg)) return;
        ImGui.TableSetupColumn("Award");
        ImGui.TableSetupColumn("How to earn it");
        ImGui.TableSetupColumn("Earned", ImGuiTableColumnFlags.WidthFixed, 60);
        ImGui.TableHeadersRow();
        foreach (var a in AwardCalculator.All)
        {
            var name = settings.KittyTheme ? a.ThemedName : a.NeutralName;
            var count = earned.GetValueOrDefault(a.ThemedName) + earned.GetValueOrDefault(a.NeutralName);
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextColored(count > 0 ? Theme.Accent : Theme.Text, name);
            ImGui.TableNextColumn(); ImGui.TextWrapped(a.Description);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(count > 0 ? $"×{count}" : "—");
        }
        ImGui.EndTable();
    }

    // ───────────── Settings ─────────────

    private void DrawSettings()
    {
        var changed = false;
        if (ImGui.CollapsingHeader("Connection", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var url = settings.ServerUrl;
            ImGui.SetNextItemWidth(320);
            if (ImGui.InputTextWithHint("Server address", "https://your-community-server.example", ref url, 200)) { settings.ServerUrl = url.Trim(); changed = true; }
            Theme.Help("Every player in a lobby must use the same server. Ask your host or community for the address, or run your own (see SERVER_SETUP.md).");
            if (ImGui.SmallButton("Use a local test server (http://localhost:5080)")) { settings.ServerUrl = "http://localhost:5080"; changed = true; }
            changed |= Checkbox("Reconnect automatically", settings.AutoReconnect, v => settings.AutoReconnect = v);
            Theme.Dimmed($"Status: {session.Client.State}" + (session.Client.RoundTripMs > 0 ? $" · ping {session.Client.RoundTripMs} ms" : ""));
        }
        if (ImGui.CollapsingHeader("Privacy", ImGuiTreeNodeFlags.DefaultOpen))
        {
            changed |= Checkbox("Share my position during rounds (off by default)", settings.SharePosition, v => settings.SharePosition = v);
            ImGui.TextWrapped("When on, your own position is sent to the game server every 2 seconds while you are a hider or seeker in a running round. " +
                              "It is used only for catch distance checks and hot/cold hints. It is kept in memory, never shown to anyone, never saved, and deleted when the round ends. " +
                              "Seekers only ever see a band like \"Warm\".");
            changed |= Checkbox("Save my results for leaderboards and history", settings.ShareStats, v => settings.ShareStats = v);
            ImGui.BeginDisabled(!settings.ShareStats);
            changed |= Checkbox("Show me on the all-time leaderboard", settings.PublicLeaderboard, v => settings.PublicLeaderboard = v);
            ImGui.EndDisabled();
            changed |= Checkbox("Tell the host when I might break a movement rule", settings.ReportRuleWarnings, v => settings.ReportRuleWarnings = v);
            Theme.Help("E.g. you mounted while mounts are off, or left the play area. Only a short text is sent (no coordinates).");
            if (ImGui.Button("Export my statistics"))
            {
                _ = Task.Run(async () =>
                {
                    var json = await session.Client.ExportMyData();
                    if (json != null)
                    {
                        var path = Path.Combine(Plugin.ConfigDirectory, $"my-stats-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                        await File.WriteAllTextAsync(path, json);
                        dataMessage = "Saved to " + path;
                    }
                    else dataMessage = session.Client.LastError;
                });
            }
            ImGui.SameLine();
            if (!confirmDelete && ImGui.Button("Delete my statistics…")) confirmDelete = true;
            if (confirmDelete)
            {
                ImGui.TextColored(Theme.Bad, "This permanently deletes your results on this server.");
                if (ImGui.Button("Yes, delete"))
                {
                    confirmDelete = false;
                    _ = Task.Run(async () => dataMessage = await session.Client.DeleteMyData() ?? "Your statistics were deleted.");
                }
                ImGui.SameLine();
                if (ImGui.Button("Cancel")) confirmDelete = false;
            }
            if (dataMessage.Length > 0) Theme.Dimmed(dataMessage);
        }
        if (ImGui.CollapsingHeader("HUD and appearance"))
        {
            changed |= Checkbox("Show HUD during matches", settings.ShowHud, v => settings.ShowHud = v);
            changed |= Checkbox("Lock HUD position and size", settings.HudLocked, v => settings.HudLocked = v);
            changed |= Checkbox("Show match activity in the HUD", settings.HudShowActivity, v => settings.HudShowActivity = v);
            changed |= Slider("HUD scale", settings.HudScale, 0.6f, 2f, v => settings.HudScale = v);
            changed |= Slider("HUD opacity", settings.HudOpacity, 0.3f, 1f, v => settings.HudOpacity = v);
            changed |= Slider("Window text scale", settings.UiScale, 0.6f, 2f, v => settings.UiScale = v);
            var theme = (int)settings.Theme;
            if (ImGui.Combo("Theme", ref theme, ["Dark", "Light"], 2)) { settings.Theme = (UiTheme)theme; changed = true; }
            changed |= Checkbox("Kitty cosmetics (off = neutral presentation)", settings.KittyTheme, v => settings.KittyTheme = v);
            changed |= Checkbox("Colourblind-friendly colours", settings.ColorblindMode, v => settings.ColorblindMode = v);
        }
        if (ImGui.CollapsingHeader("Notifications and sound"))
        {
            changed |= Checkbox("Chat messages", settings.ChatMessages, v => settings.ChatMessages = v);
            changed |= Checkbox("Pop-up notifications", settings.ToastNotifications, v => settings.ToastNotifications = v);
            changed |= Checkbox("Chaos event banner", settings.ChaosBanner, v => settings.ChaosBanner = v);
            var pos = (int)settings.BannerPosition;
            if (ImGui.Combo("Banner position", ref pos, ["Top centre", "Top left", "Top right", "Bottom left", "Bottom right"], 5)) { settings.BannerPosition = (HudCorner)pos; changed = true; }
            changed |= Slider("Banner duration (s)", settings.BannerSeconds, 2, 20, v => settings.BannerSeconds = v);
            changed |= Checkbox("Banner pop animation", settings.BannerAnimation, v => settings.BannerAnimation = v);
            changed |= Checkbox("Sounds", settings.Sounds, v => settings.Sounds = v);
            Theme.Dimmed("Sounds use the game's <se.1>–<se.16> chat sounds; volume follows the game's system sound volume. 0 = silent.");
            changed |= Sound("Chaos events", settings.SoundChaos, v => settings.SoundChaos = v);
            changed |= Sound("Catches", settings.SoundCaught, v => settings.SoundCaught = v);
            changed |= Sound("Round start/end", settings.SoundRound, v => settings.SoundRound = v);
            changed |= Sound("Disputes and clues", settings.SoundAlert, v => settings.SoundAlert = v);
        }
        if (ImGui.CollapsingHeader("Hotkeys"))
        {
            Theme.Dimmed("Hotkeys are only read, never blocked: the game still receives the key. Leave unset to avoid clashes.");
            changed |= Key("Catch target", settings.CatchKey, settings.CatchKeyCtrl, (k, c) => { settings.CatchKey = k; settings.CatchKeyCtrl = c; });
            changed |= Key("Hot/cold hint", settings.HintKey, settings.HintKeyCtrl, (k, c) => { settings.HintKey = k; settings.HintKeyCtrl = c; });
            changed |= Key("Toggle HUD", settings.HudKey, settings.HudKeyCtrl, (k, c) => { settings.HudKey = k; settings.HudKeyCtrl = c; });
        }
        if (ImGui.CollapsingHeader("Other"))
        {
            changed |= Checkbox("Show the changelog after updates", settings.ShowChangelogOnUpdate, v => settings.ShowChangelogOnUpdate = v);
            if (ImGui.Button("Open changelog")) openChangelog();
            ImGui.SameLine();
            if (ImGui.Button("Run setup wizard again")) { settings.SetupCompleted = false; changed = true; }
        }
        if (changed) save();
    }

    private static bool Checkbox(string label, bool value, Action<bool> set)
    {
        if (!ImGui.Checkbox(label, ref value)) return false;
        set(value);
        return true;
    }

    private static bool Slider(string label, float value, float min, float max, Action<float> set)
    {
        ImGui.SetNextItemWidth(200);
        if (!ImGui.SliderFloat(label, ref value, min, max, "%.2f")) return false;
        set(value);
        return true;
    }

    private static bool Sound(string label, int value, Action<int> set)
    {
        ImGui.SetNextItemWidth(160);
        var changed = ImGui.SliderInt(label + "##snd", ref value, 0, 16);
        if (changed) set(value);
        ImGui.SameLine();
        if (ImGui.SmallButton("Test##" + label) && value > 0) GameSession.PlayChatSound((uint)value);
        return changed;
    }

    private static readonly VirtualKey[] KeyChoices =
        [VirtualKey.NO_KEY, VirtualKey.F1, VirtualKey.F2, VirtualKey.F3, VirtualKey.F4, VirtualKey.F5, VirtualKey.F6, VirtualKey.F7, VirtualKey.F8,
         VirtualKey.F9, VirtualKey.F10, VirtualKey.F11, VirtualKey.F12, VirtualKey.C, VirtualKey.G, VirtualKey.H, VirtualKey.J, VirtualKey.K,
         VirtualKey.L, VirtualKey.N, VirtualKey.O, VirtualKey.P, VirtualKey.U, VirtualKey.Y];

    private static bool Key(string label, int key, bool ctrl, Action<int, bool> set)
    {
        var names = KeyChoices.Select(k => k == VirtualKey.NO_KEY ? "None" : k.ToString()).ToArray();
        var index = Math.Max(0, Array.IndexOf(KeyChoices, (VirtualKey)key));
        ImGui.SetNextItemWidth(100);
        var changed = ImGui.Combo(label + "##key", ref index, names, names.Length);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Ctrl##" + label, ref ctrl);
        if (changed) set((int)KeyChoices[index], ctrl);
        return changed;
    }

    // ───────────── Help ─────────────

    private static void DrawHelp()
    {
        ImGui.TextWrapped("Hide and Seek turns the classic game into a multiplayer minigame for friends, Free Companies and community events.");
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, "Getting started");
        ImGui.TextWrapped("1. Set your server address (Settings → Connection). Everyone in a lobby uses the same server.\n" +
                          "2. One player creates a lobby and shares the room code.\n" +
                          "3. Others join with the code (/has join HS-XXXXXX). No party needed.\n" +
                          "4. Everyone readies up; the host starts the match.");
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, "Catching");
        ImGui.TextWrapped("Seekers: target the player you found in game and press Catch (or pick them from the list). The hider confirms. " +
                          "If they disagree or don't answer, the host decides.");
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, "Fair play");
        ImGui.TextWrapped("Movement rules are voluntary. The plugin never moves you, targets for you, or blocks your controls. " +
                          "It cannot stop anyone from ignoring rules or using other tools, so play fair and let the host adjudicate.");
        ImGui.Spacing();
        ImGui.TextColored(Theme.Accent, "Commands");
        ImGui.TextWrapped("/hideandseek or /has — main window\n/has join CODE — join a lobby\n/has leave — leave\n/has ready — toggle ready\n" +
                          "/has catch — catch your target\n/has hint — hot/cold hint\n/has hud — toggle HUD\n/has host — host panel\n/has settings — settings");
    }
}
