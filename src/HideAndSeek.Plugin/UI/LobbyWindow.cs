using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using HideAndSeek.Plugin.Game;
using HideAndSeek.Plugin.Net;
using HideAndSeek.Protocol;

namespace HideAndSeek.Plugin.UI;

public sealed class LobbyWindow : Window
{
    private readonly GameSession session;
    private readonly PluginSettings settings;
    private readonly Action openHost;
    private string copied = "";

    public LobbyWindow(GameSession session, PluginSettings settings, Action openHost)
        : base("Hide and Seek — Lobby###HideAndSeekLobby")
    {
        this.session = session;
        this.settings = settings;
        this.openHost = openHost;
        Size = new Vector2(520, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override bool DrawConditions() => session.View != null;
    public override void PreDraw() => Theme.Push();
    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        var view = session.View!;
        var client = session.Client;
        ImGui.SetWindowFontScale(settings.UiScale);

        ImGui.TextUnformatted("Room code");
        ImGui.SameLine();
        ImGui.SetWindowFontScale(settings.UiScale * 1.4f);
        ImGui.TextColored(Theme.Accent, view.RoomCode);
        ImGui.SetWindowFontScale(settings.UiScale);
        ImGui.SameLine();
        if (ImGui.SmallButton("Copy code")) { ImGui.SetClipboardText(view.RoomCode); copied = "Code copied."; }
        ImGui.SameLine();
        if (ImGui.SmallButton("Copy invite"))
        {
            ImGui.SetClipboardText($"Join my Hide and Seek lobby! Install the Hide and Seek plugin, then type /has join {view.RoomCode}");
            copied = "Invite copied. Paste it in chat or Discord.";
        }
        if (copied.Length > 0) Theme.Dimmed(copied);

        var host = view.Players.FirstOrDefault(p => p.IsHost);
        var state = client.State == ConnectionState.Connected ? "Connected" : client.State.ToString();
        Theme.Dimmed($"Host: {host?.Name ?? "—"} · {HudWindow.PhaseLabel(view.Phase).ToLowerInvariant()} · {state}{(view.Locked ? " · locked" : "")}");
        if (view.SimulationEnabled) ImGui.TextColored(Theme.Chaos, "Development server: simulated players are allowed.");
        ImGui.Separator();

        var you = view.Players.FirstOrDefault(p => p.Id == view.YouId);
        var inLobby = view.Phase is GamePhase.Lobby or GamePhase.ReadyCheck or GamePhase.Completed or GamePhase.Cancelled;
        if (you != null && inLobby)
        {
            var watch = you.Watching;
            if (!watch)
            {
                if (ImGui.Button(you.Ready ? "Not ready" : "Ready!", new Vector2(120, 0)))
                    session.Do(() => client.Player(PlayerAction.SetReady, c => c.Flag = !you.Ready));
                ImGui.SameLine();
            }
            if (ImGui.Button(watch ? "Play instead" : "Just watch"))
                session.Do(() => client.Player(PlayerAction.Spectate, c => c.Flag = !watch));
            ImGui.SameLine();
        }
        if (view.IsHost)
        {
            if (inLobby && view.Phase != GamePhase.ReadyCheck)
            {
                if (ImGui.Button("Start Match", new Vector2(120, 0))) session.Do(() => client.Host(HostAction.StartMatch));
                ImGui.SameLine();
            }
            if (ImGui.Button("Host controls")) openHost();
            ImGui.SameLine();
        }
        if (ImGui.Button("Leave")) _ = client.Leave();
        if (session.StatusMessage.Length > 0) ImGui.TextColored(Theme.Chaos, session.StatusMessage);

        ImGui.Spacing();
        var participants = view.Players.Count(p => !p.Watching);
        ImGui.TextUnformatted($"Players ({participants}/{view.Settings.Players.MaxPlayers})");
        if (ImGui.BeginTable("##players", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
        {
            ImGui.TableSetupColumn("Name");
            ImGui.TableSetupColumn("Ready", ImGuiTableColumnFlags.WidthFixed, 60);
            ImGui.TableSetupColumn("Role", ImGuiTableColumnFlags.WidthFixed, 90);
            ImGui.TableSetupColumn("Score", ImGuiTableColumnFlags.WidthFixed, 50);
            ImGui.TableSetupColumn("Link", ImGuiTableColumnFlags.WidthFixed, 80);
            ImGui.TableHeadersRow();
            foreach (var p in view.Players)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(p.Name + (p.IsHost ? " (host)" : "") + (p.Id == view.YouId ? " (you)" : "") + (p.IsBot ? " [sim]" : ""));
                ImGui.TableNextColumn();
                if (p.Watching) Theme.Dimmed("watching");
                else ImGui.TextColored(p.Ready ? Theme.Good : Theme.Dim, p.Ready ? "✓ ready" : "—");
                ImGui.TableNextColumn();
                var role = p.Role == PlayerRole.Unassigned ? "—" : p.Role.ToString();
                if (p.Status == PlayerStatus.Spectating && p.Role != PlayerRole.Spectator) role += " (out)";
                ImGui.TextColored(RulesEditor.RoleColor(p.Role), role);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(p.Score.ToString());
                ImGui.TableNextColumn();
                ImGui.TextColored(p.Connected ? Theme.Good : Theme.Bad, p.Connected ? "online" : "offline");
            }
            ImGui.EndTable();
        }

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("Match settings", ImGuiTreeNodeFlags.DefaultOpen))
        {
            Theme.Dimmed($"{view.Settings.PresetName} · {(view.Ruleset == RulesetClass.Standard ? "standard rules" : "customized rules")}");
            RulesEditor.SummaryTable(view.Settings);
            var area = view.Settings.Area;
            if (area.TerritoryId != 0) ImGui.TextUnformatted("Play area: " + session.Game.TerritoryName(area.TerritoryId) + (area.Shape != BoundaryShape.None ? $" ({area.Shape.ToString().ToLowerInvariant()} boundary)" : ""));
            if (view.Settings.Tournament.Prizes.Count > 0)
            {
                ImGui.TextUnformatted("Prizes (handed out by the host, not by the plugin):");
                foreach (var prize in view.Settings.Tournament.Prizes) ImGui.BulletText($"#{prize.Place}: {prize.Description}{(prize.Delivered ? " (delivered)" : "")}");
            }
        }
        if (view.Standings.Count > 0 && view.Round > 0 && ImGui.CollapsingHeader("Standings"))
        {
            foreach (var s in view.Standings) ImGui.TextUnformatted($"{s.Rank}. {s.Name} — {s.Points} pts, {s.RoundWins} wins, {s.Catches} catches");
        }
        if (ImGui.CollapsingHeader("Activity"))
        {
            foreach (var a in view.Activity.AsEnumerable().Reverse().Take(15))
                ImGui.TextWrapped($"{DateTimeOffset.FromUnixTimeMilliseconds(a.AtMs).ToLocalTime():HH:mm}  {a.Text}");
        }
    }
}

public sealed class ResultsWindow : Window
{
    private readonly GameSession session;
    private readonly PluginSettings settings;
    private long shownForVersionRound = -1;

    public ResultsWindow(GameSession session, PluginSettings settings) : base("Hide and Seek — Results###HideAndSeekResults")
    {
        this.session = session;
        this.settings = settings;
        Size = new Vector2(560, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>Opens automatically once per round when results arrive.</summary>
    public void AutoOpen()
    {
        var v = session.View;
        if (v?.LastRound == null || v.Phase is not (GamePhase.RoundResults or GamePhase.TournamentResults or GamePhase.Completed)) return;
        var key = v.Round * 10L + (v.Phase == GamePhase.RoundResults ? 0 : 1);
        if (key == shownForVersionRound) return;
        shownForVersionRound = key;
        IsOpen = true;
    }

    public override bool DrawConditions() => session.View?.LastRound != null;
    public override void PreDraw() => Theme.Push();
    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        var view = session.View!;
        var r = view.LastRound!;
        ImGui.SetWindowFontScale(settings.UiScale);
        var final = view.Phase is GamePhase.TournamentResults or GamePhase.Completed;
        ImGui.SetWindowFontScale(settings.UiScale * 1.4f);
        ImGui.TextColored(Theme.Accent, final ? "Final results" : $"Round {r.Round} — {r.Winner} win!");
        ImGui.SetWindowFontScale(settings.UiScale);
        Theme.Dimmed($"{HudWindow.ModeName(r.Mode)} · {r.Reason} · seeking lasted {Theme.Clock(r.DurationMs)}");
        if (r.ChaosEventsFired > 0) Theme.Dimmed($"Chaos: {r.ChaosEventsFired} events, {r.ChaosChallengesCompleted} challenges completed");

        if (r.Awards.Count > 0)
        {
            ImGui.Spacing();
            ImGui.TextUnformatted("Awards");
            foreach (var a in r.Awards) ImGui.BulletText($"{a.Name}: {a.PlayerName} ({a.Detail})");
        }

        ImGui.Spacing();
        ImGui.TextUnformatted(final ? "Last round" : "This round");
        if (ImGui.BeginTable("##res", 6, ImGuiTableFlags.RowBg))
        {
            foreach (var h in new[] { "Player", "Role", "Result", "Survived", "Catches", "Points" }) ImGui.TableSetupColumn(h);
            ImGui.TableHeadersRow();
            foreach (var p in r.Results)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(p.Name);
                ImGui.TableNextColumn(); ImGui.TextColored(RulesEditor.RoleColor(p.StartRole), p.StartRole + (p.EndRole != p.StartRole ? $"→{p.EndRole}" : ""));
                ImGui.TableNextColumn(); ImGui.TextColored(p.Won ? Theme.Good : Theme.Dim, p.Won ? "Won" : p.WasCaught ? "Caught" : "Lost");
                ImGui.TableNextColumn(); ImGui.TextUnformatted(p.StartRole == PlayerRole.Hider ? Theme.Clock(p.SurvivalMs) : "—");
                ImGui.TableNextColumn(); ImGui.TextUnformatted(p.Catches.ToString());
                ImGui.TableNextColumn(); ImGui.TextUnformatted(p.Points.ToString("+0;-0;0"));
            }
            ImGui.EndTable();
        }

        ImGui.Spacing();
        ImGui.TextUnformatted(view.TotalRounds > 1 ? "Tournament standings" : "Standings");
        foreach (var s in view.Standings)
            ImGui.TextColored(s.Rank == 1 ? Theme.Accent : Theme.Text, $"{s.Rank}. {s.Name} — {s.Points} pts · {s.RoundWins} round wins · {s.Catches} catches");

        if (view.IsHost)
        {
            ImGui.Spacing();
            if (view.Phase is GamePhase.RoundResults or GamePhase.Intermission or GamePhase.TournamentResults)
            {
                if (ImGui.Button(view.Phase == GamePhase.TournamentResults ? "Finish match" : "Next Round")) session.Do(() => session.Client.Host(HostAction.NextRound));
                ImGui.SameLine();
            }
            if (view.Phase is GamePhase.Completed or GamePhase.Cancelled or GamePhase.TournamentResults)
            {
                if (ImGui.Button("Return to Lobby")) session.Do(() => session.Client.Host(HostAction.ReturnToLobby));
            }
        }
        else if (view.PhaseEndsAtMs > 0) Theme.Dimmed($"Next step in {Theme.Clock(view.PhaseEndsAtMs - session.Client.ServerNowMs)}");
    }
}

public sealed class SetupWizard : Window
{
    private readonly GameSession session;
    private readonly PluginSettings settings;
    private readonly Action save;
    private int step;

    public SetupWizard(GameSession session, PluginSettings settings, Action save)
        : base("Welcome to Hide and Seek###HideAndSeekSetup", ImGuiWindowFlags.NoCollapse)
    {
        this.session = session;
        this.settings = settings;
        this.save = save;
        Size = new Vector2(500, 380);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void PreDraw() => Theme.Push();
    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        ImGui.SetWindowFontScale(settings.UiScale);
        Theme.Dimmed($"Step {step + 1} of 4");
        ImGui.Separator();
        switch (step)
        {
            case 0:
                ImGui.TextWrapped("Hide and Seek is a multiplayer minigame for friends, Free Companies and events. Hiders hide in the world, seekers find them, and Kitty Chaos events keep things lively.");
                ImGui.Spacing();
                ImGui.TextUnformatted("What should other players call you?");
                var name = settings.DisplayName;
                if (ImGui.InputText("Display name", ref name, ProtocolInfo.MaxNameLength)) settings.DisplayName = name;
                if (session.Game.CharacterName.Length > 0 && ImGui.SmallButton("Use my character name")) settings.DisplayName = session.Game.CharacterName;
                break;
            case 1:
                ImGui.TextWrapped("Lobbies run on a synchronization server. Everyone in a lobby must use the same one. Your community or host will tell you its address; advanced users can run their own (SERVER_SETUP.md).");
                var url = settings.ServerUrl;
                ImGui.SetNextItemWidth(320);
                if (ImGui.InputTextWithHint("Server address", "https://…", ref url, 200)) settings.ServerUrl = url.Trim();
                if (ImGui.SmallButton("Local test server")) settings.ServerUrl = "http://localhost:5080";
                ImGui.SameLine();
                Theme.Dimmed("You can change this later in Settings.");
                break;
            case 2:
                ImGui.TextWrapped("Privacy choices (all off by default except rule warnings):");
                var share = settings.SharePosition;
                if (ImGui.Checkbox("Share my position during rounds", ref share)) settings.SharePosition = share;
                ImGui.TextWrapped("Enables catch distance checks and hot/cold hints. Your position goes only to the server, is never shown to anyone (seekers just get Warm/Hot), and is deleted at the end of each round.");
                var stats = settings.ShareStats;
                if (ImGui.Checkbox("Save my results for leaderboards and history", ref stats)) settings.ShareStats = stats;
                var report = settings.ReportRuleWarnings;
                if (ImGui.Checkbox("Tell the host when I might break a movement rule", ref report)) settings.ReportRuleWarnings = report;
                break;
            default:
                var kitty = settings.KittyTheme;
                if (ImGui.Checkbox("Kitty cosmetics (turn off for a neutral look)", ref kitty)) settings.KittyTheme = kitty;
                var theme = (int)settings.Theme;
                if (ImGui.Combo("Theme", ref theme, ["Dark", "Light"], 2)) settings.Theme = (UiTheme)theme;
                var cb = settings.ColorblindMode;
                if (ImGui.Checkbox("Colourblind-friendly colours", ref cb)) settings.ColorblindMode = cb;
                ImGui.Spacing();
                ImGui.TextWrapped("All set! Open the main window with /has. Create a lobby or join one with a room code.");
                break;
        }
        ImGui.Spacing();
        ImGui.Separator();
        if (step > 0 && ImGui.Button("Back")) step--;
        ImGui.SameLine();
        var canContinue = step != 0 || settings.DisplayName.Trim().Length >= 2;
        ImGui.BeginDisabled(!canContinue);
        if (step < 3 && ImGui.Button("Next")) step++;
        else if (step == 3 && ImGui.Button("Finish"))
        {
            settings.SetupCompleted = true;
            save();
            IsOpen = false;
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Skip"))
        {
            settings.SetupCompleted = true;
            save();
            IsOpen = false;
        }
    }
}

public sealed class ChangelogWindow : Window
{
    public const string CurrentVersion = "0.1.0";
    private readonly PluginSettings settings;
    private readonly Action save;

    public static readonly (string Version, string[] Notes)[] Entries =
    [
        ("0.1.0", [
            "First release: lobbies with room codes, ready checks, reconnection and host migration.",
            "Six game modes: Classic, Hide and Sneak, Kitty Infection, Sardines, Hide in Plain Sight, Kitty Chaos.",
            "18 Kitty Chaos events with conflict checks, host triggering and per-event weights.",
            "Catch confirmation, disputes, lives, immunity and cooldowns.",
            "Clues, zone and hot/cold hints (opt-in positions, bands only).",
            "Scoring, awards, tournaments, prizes tracker, opt-in leaderboards and history.",
        ]),
    ];

    public ChangelogWindow(PluginSettings settings, Action save) : base("Hide and Seek — What's new###HideAndSeekChangelog")
    {
        this.settings = settings;
        this.save = save;
        Size = new Vector2(480, 340);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public bool ShouldAutoOpen => settings.ShowChangelogOnUpdate && settings.SetupCompleted && settings.LastSeenChangelog != CurrentVersion;

    public override void PreDraw() => Theme.Push();
    public override void PostDraw() => Theme.Pop();

    public override void OnClose()
    {
        settings.LastSeenChangelog = CurrentVersion;
        save();
    }

    public override void Draw()
    {
        foreach (var (version, notes) in Entries)
        {
            ImGui.TextColored(Theme.Accent, "Version " + version);
            foreach (var n in notes) ImGui.BulletText(n);
            ImGui.Spacing();
        }
        var auto = settings.ShowChangelogOnUpdate;
        if (ImGui.Checkbox("Show this after updates", ref auto))
        {
            settings.ShowChangelogOnUpdate = auto;
            save();
        }
        if (ImGui.Button("Close")) IsOpen = false;
    }
}
