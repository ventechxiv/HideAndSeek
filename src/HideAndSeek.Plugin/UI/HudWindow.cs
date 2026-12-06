using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using HideAndSeek.Core.Engine;
using HideAndSeek.Core.Modes;
using HideAndSeek.Plugin.Game;
using HideAndSeek.Plugin.Net;
using HideAndSeek.Protocol;

namespace HideAndSeek.Plugin.UI;

/// <summary>
/// Compact, movable, resizable in-game HUD (layout from the design mockup). Shows only what the
/// player's own role may know; everything comes from the server-filtered view.
/// </summary>
public sealed class HudWindow : Window
{
    private readonly GameSession session;
    private readonly PluginSettings settings;
    private readonly Action save;
    private readonly Action openMain;
    private string clue = "";
    private bool pickerOpen;

    public HudWindow(GameSession session, PluginSettings settings, Action save, Action openMain)
        : base("Hide and Seek HUD###HideAndSeekHud", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoCollapse)
    {
        this.session = session;
        this.settings = settings;
        this.save = save;
        this.openMain = openMain;
        Size = new Vector2(500, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(320, 220), MaximumSize = new Vector2(900, 1200) };
        RespectCloseHotkey = false;
        session.OpenCatchPicker += () => pickerOpen = true;
    }

    public override bool DrawConditions() => settings.ShowHud && session.View != null;

    public override void PreDraw()
    {
        Theme.Push();
        BgAlpha = settings.HudOpacity;
        Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoCollapse;
        if (settings.HudLocked) Flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12));
    }

    public override void PostDraw()
    {
        ImGui.PopStyleVar(3);
        Theme.Pop();
    }

    public override void Draw()
    {
        var view = session.View;
        if (view == null) return;
        ImGui.SetWindowFontScale(settings.HudScale);
        var now = session.Client.ServerNowMs;

        DrawHeader();
        ImGui.Separator();
        ImGui.Spacing();
        DrawInfoRow(view);
        ImGui.Spacing();
        DrawPhaseBox(view, now);
        ImGui.Spacing();
        DrawCounts(view);
        DrawCatchPrompts(view, now);
        foreach (var chaos in view.ActiveChaos) DrawChaos(chaos, now);
        DrawActions(view, now);
        if (settings.HudShowActivity) DrawActivity(view);
        DrawPicker(view);

        if (ImGui.IsWindowHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right)) openMain();
    }

    private void DrawHeader()
    {
        ImGui.PushFont(UiBuilder.IconFont);
        ImGui.TextUnformatted(FontAwesomeIcon.EyeSlash.ToIconString());
        ImGui.PopFont();
        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.TextUnformatted("Hide and Seek");
        Theme.Dimmed(Loc.T("Multiplayer community minigame"));
        ImGui.EndGroup();

        var (label, color) = session.Client.State switch
        {
            ConnectionState.Connected => ("Connected", Theme.Good),
            ConnectionState.Reconnecting => ("Reconnecting…", Theme.Chaos),
            ConnectionState.Connecting => ("Connecting…", Theme.Chaos),
            _ => ("Offline", Theme.Bad),
        };
        var size = ImGui.CalcTextSize(label);
        var x = ImGui.GetWindowContentRegionMax().X - size.X - 8;
        ImGui.SameLine(x);
        var p = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddRectFilled(p - new Vector2(6, 1), p + size + new Vector2(6, 2), ImGui.GetColorU32(Theme.PillGreenBg), 6f);
        ImGui.TextColored(color, label);
    }

    private static void Labeled(string label, string value, float x, bool alignRight = false)
    {
        ImGui.SetCursorPosX(x);
        ImGui.BeginGroup();
        Theme.Dimmed(label);
        ImGui.TextUnformatted(value);
        ImGui.EndGroup();
    }

    private void DrawInfoRow(RoomView view)
    {
        var w = ImGui.GetContentRegionAvail().X;
        var startX = ImGui.GetCursorPosX();
        var y = ImGui.GetCursorPosY();
        Labeled(Loc.T("Room code"), view.RoomCode, startX);
        ImGui.SetCursorPosY(y);
        Labeled(Loc.T("Game mode"), ModeName(view.Mode), startX + w * 0.42f);
        ImGui.SetCursorPosY(y);
        var round = view.Round == 0 ? "—" : $"{view.Round} / {view.TotalRounds}";
        Labeled(Loc.T("Round"), round, startX + w - Math.Max(ImGui.CalcTextSize(round).X, ImGui.CalcTextSize("Round").X));
    }

    public static string ModeName(GameModeId id) => GameModes.Get(id).Name.Replace(" Hide and Seek", "");

    public static string PhaseLabel(GamePhase p) => p switch
    {
        GamePhase.Lobby => "IN LOBBY",
        GamePhase.ReadyCheck => "READY CHECK",
        GamePhase.RoleAssignment => "ASSIGNING ROLES",
        GamePhase.Preparation => "GET READY",
        GamePhase.Hiding => "HIDING PHASE",
        GamePhase.Seeking => "SEEKING PHASE",
        GamePhase.Paused => "PAUSED",
        GamePhase.SuddenDeath => "SUDDEN DEATH",
        GamePhase.RoundResults => "ROUND RESULTS",
        GamePhase.Intermission => "BREAK",
        GamePhase.TournamentResults => "FINAL STANDINGS",
        GamePhase.Completed => "MATCH COMPLETE",
        GamePhase.Cancelled => "CANCELLED",
        _ => p.ToString().ToUpperInvariant(),
    };

    private void DrawPhaseBox(RoomView view, long now)
    {
        var height = ImGui.GetTextLineHeightWithSpacing() * 4.2f * settings.HudScale;
        ImGui.BeginChild("##phase", new Vector2(0, height), true);
        Theme.CenteredText(PhaseLabel(view.Phase), Theme.Dim);

        long remaining;
        float fraction;
        if (view.Phase == GamePhase.Paused)
        {
            remaining = view.PausedRemainingMs;
            fraction = 0;
        }
        else if (view.PhaseEndsAtMs > 0)
        {
            remaining = Math.Max(0, view.PhaseEndsAtMs - now);
            var total = Math.Max(1, view.PhaseEndsAtMs - view.PhaseStartedAtMs);
            fraction = remaining / (float)total;
        }
        else
        {
            remaining = -1;
            fraction = 0;
        }

        ImGui.SetWindowFontScale(settings.HudScale * 1.8f);
        var timerColor = view.Phase == GamePhase.SuddenDeath || remaining is >= 0 and < 30_000 ? Theme.Bad : Theme.Good;
        Theme.CenteredText(remaining >= 0 ? Theme.Clock(remaining) : "--:--", timerColor);
        ImGui.SetWindowFontScale(settings.HudScale);

        var role = view.You.Role switch
        {
            PlayerRole.Hider when view.You.InSardineGroup && view.Mode == GameModeId.Sardines => "In the sardine tin",
            PlayerRole.Seeker when view.You.InSardineGroup => "In the sardine tin",
            PlayerRole.Unassigned => "Not assigned yet",
            var r => r.ToString(),
        };
        if (view.You.Status == PlayerStatus.Spectating && view.You.Role != PlayerRole.Spectator) role += " (out)";
        Theme.CenteredText($"Your role: {role}");
        Theme.Bar(fraction, view.Phase == GamePhase.SuddenDeath ? Theme.Bad : Theme.Good);
        ImGui.EndChild();
    }

    private void DrawCounts(RoomView view)
    {
        var w = ImGui.GetContentRegionAvail().X;
        var x0 = ImGui.GetCursorPosX();
        var y = ImGui.GetCursorPosY();
        string Count(int n) => n < 0 ? "?" : n.ToString();
        void Cell(string value, string label, float centre)
        {
            ImGui.SetCursorPosY(y);
            var vw = ImGui.CalcTextSize(value).X;
            var lw = ImGui.CalcTextSize(label).X;
            ImGui.SetCursorPosX(centre - vw / 2);
            ImGui.TextUnformatted(value);
            ImGui.SetCursorPosX(centre - lw / 2);
            Theme.Dimmed(label);
        }
        Cell(Count(view.HidersLeft), Loc.T("Hiders left"), x0 + w / 6);
        Cell(Count(view.SeekerCount), Loc.T("Seekers"), x0 + w / 2);
        Cell(view.You.Score.ToString(), Loc.T("Your score"), x0 + w * 5 / 6);

        var extras = new List<string>();
        if (view.You.Role == PlayerRole.Hider) extras.Add($"Lives: {view.You.Lives}");
        if (view.You.Shielded) extras.Add("Lucky Paw ready");
        if (view.You.GuessesLeft >= 0) extras.Add($"Guesses left: {view.You.GuessesLeft}");
        if (view.You.ImmuneUntilMs > session.Client.ServerNowMs) extras.Add($"Immune {Theme.Clock(view.You.ImmuneUntilMs - session.Client.ServerNowMs)}");
        if (extras.Count > 0) Theme.CenteredText(string.Join("  ·  ", extras), Theme.Accent);
        if (!string.IsNullOrEmpty(view.You.Objective)) Theme.CenteredText(view.You.Objective, Theme.Dim);
        ImGui.Spacing();
    }

    private void DrawCatchPrompts(RoomView view, long now)
    {
        foreach (var c in view.Catches.Where(c => c.State == CatchState.Pending && c.HiderId == view.YouId))
        {
            ImGui.PushStyleColor(ImGuiCol.Border, Theme.Bad);
            ImGui.BeginChild("##catch" + c.Id, new Vector2(0, ImGui.GetTextLineHeightWithSpacing() * 3.2f * settings.HudScale), true);
            ImGui.TextColored(Theme.Bad, view.Mode == GameModeId.Sardines ? $"{c.SeekerName} says they found you!" : $"{c.SeekerName} says they caught you!");
            Theme.Dimmed($"Answer within {Theme.Clock(c.ExpiresAtMs - now)} or the host decides.");
            if (ImGui.Button("Confirm##" + c.Id)) session.Do(() => session.Client.Player(PlayerAction.RespondCatch, x => { x.TargetPlayerId = c.Id; x.Flag = true; }));
            ImGui.SameLine();
            if (ImGui.Button("Dispute##" + c.Id)) session.Do(() => session.Client.Player(PlayerAction.RespondCatch, x => { x.TargetPlayerId = c.Id; x.Flag = false; }));
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }
        foreach (var c in view.Catches.Where(c => c.SeekerId == view.YouId && now - c.CreatedAtMs < 60_000))
        {
            var state = c.State switch
            {
                CatchState.Pending => "waiting for confirmation",
                CatchState.Disputed => "disputed — host will decide",
                CatchState.Confirmed => "confirmed!",
                CatchState.Rejected => "rejected",
                _ => "cancelled",
            };
            Theme.Dimmed($"Catch on {c.HiderName}: {state}");
        }
    }

    private void DrawChaos(ChaosView chaos, long now)
    {
        var lines = 5.4f + (chaos.NeedsYourConfirmation ? 1.3f : 0);
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.Border);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0, 0, 0, 0));
        ImGui.BeginChild("##chaos" + chaos.InstanceId, new Vector2(0, ImGui.GetTextLineHeightWithSpacing() * lines * settings.HudScale), true);
        ImGui.PushFont(UiBuilder.IconFont);
        ImGui.TextColored(Theme.Chaos, FontAwesomeIcon.Bolt.ToIconString());
        ImGui.PopFont();
        ImGui.SameLine();
        ImGui.TextUnformatted(Loc.T("Active chaos event"));
        var left = Math.Max(0, chaos.EndsAtMs - now);
        Theme.RightAlignedText($"{(left + 999) / 1000}s", Theme.Chaos);

        ImGui.SetWindowFontScale(settings.HudScale * 1.15f);
        ImGui.TextUnformatted(chaos.Name);
        ImGui.SetWindowFontScale(settings.HudScale);
        ImGui.TextWrapped(chaos.Description);
        Theme.Bar(left / (float)Math.Max(1, chaos.EndsAtMs - chaos.StartedAtMs), Theme.ChaosBar);
        var bits = new List<string> { chaos.AffectsYou ? "Affects: YOU" + (chaos.AffectedText.Contains(',') ? $" ({chaos.AffectedText})" : "") : "Affects: " + chaos.AffectedText };
        if (chaos.Reward > 0) bits.Add($"Reward: +{chaos.Reward} points");
        if (chaos.YouCompleted) bits.Add("Completed ✓");
        Theme.Dimmed(string.Join("   ", bits));
        if (chaos.NeedsYourConfirmation && ImGui.Button("I did it!##" + chaos.InstanceId))
            session.Do(() => session.Client.Player(PlayerAction.ConfirmChallenge, x => x.Text = chaos.InstanceId));
        ImGui.EndChild();
        ImGui.PopStyleColor(2);
    }

    private void DrawActions(RoomView view, long now)
    {
        var hunting = PhaseMachine.IsHunting(view.Phase);
        var you = view.You;
        if (hunting && you.Role == PlayerRole.Seeker && you.Status == PlayerStatus.Active && !you.InSardineGroup)
        {
            var cooling = you.CatchCooldownUntilMs > now;
            var label = view.Mode == GameModeId.Sardines ? "Found them!" : "Catch target";
            ImGui.BeginDisabled(cooling);
            if (ImGui.Button(cooling ? $"{label} ({(you.CatchCooldownUntilMs - now + 999) / 1000}s)" : label)) session.CatchTarget();
            ImGui.EndDisabled();
            Theme.Tooltip("Target the player you found in game, then press this (or your Catch hotkey). They confirm, or the host decides.");
            ImGui.SameLine();
            if (ImGui.Button("Pick from list")) pickerOpen = true;
            if (view.Settings.Hints.Level != HintLevel.Manual && view.Settings.Hints.LocationHints)
            {
                ImGui.SameLine();
                var ready = you.HintReadyAtMs <= now && you.CanRequestHint;
                ImGui.BeginDisabled(!ready);
                if (ImGui.Button(ready ? "Hot/cold" : you.CanRequestHint ? $"Hot/cold ({(you.HintReadyAtMs - now + 999) / 1000}s)" : "Hints blocked")) session.RequestHint(HintKind.HotCold);
                ImGui.EndDisabled();
                ImGui.SameLine();
                if (ImGui.Button("Zone hint")) session.RequestHint(HintKind.Zone);
            }
            ImGui.SameLine();
            if (ImGui.Button("Ask for clue")) session.RequestHint(HintKind.Clue);

            if (view.LastHint is { } hint && now - hint.AtMs < 120_000)
            {
                var color = hint.Band switch
                {
                    ProximityBand.VeryHot or ProximityBand.Hot => Theme.Bad,
                    ProximityBand.Warm => Theme.Chaos,
                    _ => Theme.Good,
                };
                ImGui.TextColored(color, hint.Kind == HintKind.HotCold ? $"Hint: {hint.Text}" : $"Hint: {hint.Text}");
            }
            foreach (var c in view.Clues.TakeLast(3)) ImGui.TextWrapped($"Clue from {c.From}: “{c.Text}”");
        }

        var canClue = (you.Role == PlayerRole.Hider && you.Status == PlayerStatus.Active || you.InSardineGroup) &&
                      view.Phase is GamePhase.Hiding or GamePhase.Seeking or GamePhase.SuddenDeath;
        if (canClue)
        {
            if (you.CluesRequested) ImGui.TextColored(Theme.Accent, "The seekers want a clue!");
            ImGui.SetNextItemWidth(-90);
            ImGui.InputTextWithHint("##clue", "Send the seekers a clue…", ref clue, ProtocolInfo.MaxClueLength);
            ImGui.SameLine();
            ImGui.BeginDisabled(clue.Trim().Length < 3);
            if (ImGui.Button("Send clue"))
            {
                var text = clue;
                clue = "";
                session.Do(() => session.Client.Player(PlayerAction.SubmitClue, x => x.Text = text));
            }
            ImGui.EndDisabled();
        }
        if (session.StatusMessage.Length > 0) ImGui.TextColored(Theme.Chaos, session.StatusMessage);
    }

    private static void DrawActivity(RoomView view)
    {
        if (view.Activity.Count == 0) return;
        ImGui.Spacing();
        ImGui.TextUnformatted(Loc.T("Match activity"));
        foreach (var a in view.Activity.TakeLast(5))
        {
            var t = DateTimeOffset.FromUnixTimeMilliseconds(a.AtMs).ToLocalTime();
            Theme.Dimmed(t.ToString("HH:mm"));
            ImGui.SameLine();
            ImGui.TextWrapped(a.Text);
        }
    }

    private void DrawPicker(RoomView view)
    {
        if (pickerOpen)
        {
            ImGui.OpenPopup("##catchpicker");
            pickerOpen = false;
        }
        if (!ImGui.BeginPopup("##catchpicker")) return;
        ImGui.TextUnformatted(view.Mode == GameModeId.Sardines ? "Who did you find?" : "Who did you catch?");
        Theme.Dimmed("Only pick someone you actually found in game.");
        ImGui.Separator();
        foreach (var p in view.Players.Where(p => p.Id != view.YouId && p.Role == PlayerRole.Hider && p.Status == PlayerStatus.Active))
        {
            if (ImGui.Selectable(p.Name))
            {
                session.CatchPlayer(p.Id);
                ImGui.CloseCurrentPopup();
            }
        }
        if (view.Mode == GameModeId.Sardines)
        {
            foreach (var p in view.Players.Where(p => p.Id != view.YouId && p.Role == PlayerRole.Seeker))
            {
                if (ImGui.Selectable(p.Name + " (in the spot)"))
                {
                    session.CatchPlayer(p.Id);
                    ImGui.CloseCurrentPopup();
                }
            }
        }
        ImGui.EndPopup();
    }
}

/// <summary>Chaos event banners: prominent, short-lived, non-blocking (no inputs).</summary>
public sealed class BannerWindow : Window
{
    private readonly GameSession session;
    private readonly PluginSettings settings;

    public BannerWindow(GameSession session, PluginSettings settings)
        : base("##HideAndSeekBanner", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoInputs |
                                       ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoSavedSettings)
    {
        this.session = session;
        this.settings = settings;
        IsOpen = true;
        RespectCloseHotkey = false;
    }

    public override bool DrawConditions() => settings.ChaosBanner && session.Banners.Count > 0;

    public override void PreDraw()
    {
        var vp = ImGui.GetMainViewport();
        var pos = settings.BannerPosition switch
        {
            HudCorner.TopLeft => vp.WorkPos + new Vector2(40, 80),
            HudCorner.TopRight => vp.WorkPos + new Vector2(vp.WorkSize.X - 460, 80),
            HudCorner.BottomLeft => vp.WorkPos + new Vector2(40, vp.WorkSize.Y - 220),
            HudCorner.BottomRight => vp.WorkPos + new Vector2(vp.WorkSize.X - 460, vp.WorkSize.Y - 220),
            _ => vp.WorkPos + new Vector2(vp.WorkSize.X / 2 - 210, vp.WorkSize.Y * 0.18f),
        };
        Position = pos;
        PositionCondition = ImGuiCond.Always;
        Theme.Push();
        BgAlpha = 0.9f;
    }

    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        foreach (var b in session.Banners.ToList())
        {
            var age = (float)(DateTime.UtcNow - b.ShownAt).TotalSeconds;
            var scale = settings.BannerAnimation && age < 0.25f ? 1f + (0.25f - age) * 1.6f : 1f;
            ImGui.SetWindowFontScale(scale * 1.3f * settings.HudScale);
            ImGui.PushFont(UiBuilder.IconFont);
            ImGui.TextColored(Theme.Chaos, FontAwesomeIcon.Bolt.ToIconString());
            ImGui.PopFont();
            ImGui.SameLine();
            ImGui.TextColored(Theme.Chaos, b.Title.ToUpperInvariant());
            ImGui.SetWindowFontScale(1.1f * settings.HudScale);
            ImGui.PushTextWrapPos(420);
            ImGui.TextUnformatted(b.Text);
            ImGui.PopTextWrapPos();
            Theme.Bar(1f - age / settings.BannerSeconds, Theme.ChaosBar, 3);
            ImGui.Spacing();
        }
        ImGui.SetWindowFontScale(1f);
    }
}
