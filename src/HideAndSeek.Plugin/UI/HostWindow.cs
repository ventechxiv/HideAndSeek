using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using HideAndSeek.Core.Chaos;
using HideAndSeek.Core.Engine;
using HideAndSeek.Core.Modes;
using HideAndSeek.Core.Rules;
using HideAndSeek.Plugin.Game;
using HideAndSeek.Protocol;

namespace HideAndSeek.Plugin.UI;

/// <summary>Host control panel. Every button sends an intent; the server checks host permission and phase.</summary>
public sealed class HostWindow : Window
{
    private readonly GameSession session;
    private readonly PluginSettings settings;
    private readonly Action save;
    private MatchSettings? draft;
    private long draftBaseVersion = -1;
    private string draftMessage = "";
    private int scoreDelta = 10;
    private string scoreReason = "";
    private string checkpointName = "";
    private string prizeText = "";
    private int prizePlace = 1;
    private bool confirmCancel;

    public HostWindow(GameSession session, PluginSettings settings, Action save) : base("Hide and Seek — Host controls###HideAndSeekHost")
    {
        this.session = session;
        this.settings = settings;
        this.save = save;
        Size = new Vector2(600, 620);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override bool DrawConditions() => session.View is { IsHost: true };
    public override void PreDraw() => Theme.Push();
    public override void PostDraw() => Theme.Pop();

    private void Host(HostAction a, Action<HostCommand>? fill = null) => session.Do(() => session.Client.Host(a, fill));

    public override void Draw()
    {
        var view = session.View!;
        ImGui.SetWindowFontScale(settings.UiScale);
        ImGui.TextUnformatted($"{view.RoomCode} · {HudWindow.PhaseLabel(view.Phase)} · round {view.Round}/{view.TotalRounds}");
        if (session.StatusMessage.Length > 0) ImGui.TextColored(Theme.Chaos, session.StatusMessage);
        var disputes = view.Catches.Count(c => c.State is CatchState.Disputed or CatchState.Pending);
        if (!ImGui.BeginTabBar("##host")) return;
        if (ImGui.BeginTabItem("Round")) { DrawRound(view); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("Players")) { DrawPlayers(view); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("Rules")) { DrawRules(view); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("Chaos")) { DrawChaos(view); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem(disputes > 0 ? $"Disputes ({disputes})###disp" : "Disputes###disp")) { DrawDisputes(view); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("Play area")) { DrawArea(view); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("Tournament")) { DrawTournament(view); ImGui.EndTabItem(); }
        ImGui.EndTabBar();
    }

    private void DrawRound(RoomView view)
    {
        var p = view.Phase;
        void Btn(string label, HostAction a, bool enabled, string tip)
        {
            ImGui.BeginDisabled(!enabled);
            if (ImGui.Button(label, new Vector2(140, 0))) Host(a);
            ImGui.EndDisabled();
            Theme.Tooltip(tip);
        }
        Btn("Start match", HostAction.StartMatch, p is GamePhase.Lobby or GamePhase.Completed or GamePhase.Cancelled, "Starts a ready check (or the first round if everyone is ready).");
        ImGui.SameLine();
        Btn("Skip countdown", HostAction.NextRound, p is GamePhase.ReadyCheck or GamePhase.Preparation or GamePhase.Hiding or GamePhase.RoundResults or GamePhase.Intermission or GamePhase.TournamentResults, "Ends the current countdown now.");
        ImGui.SameLine();
        Btn("End round", HostAction.EndRound, PhaseMachine.IsHunting(p), "Ends seeking now; scored as if time ran out.");

        Btn("Pause", HostAction.Pause, PhaseMachine.CanPause(p), "Freezes all timers.");
        ImGui.SameLine();
        Btn("Resume", HostAction.Resume, p == GamePhase.Paused, "Continues with the remaining time.");
        ImGui.SameLine();
        Btn("Restart round", HostAction.RestartRound, PhaseMachine.IsRoundActive(p) || p == GamePhase.Paused && PhaseMachine.IsRoundActive(view.PausedPhase), "Throws away this round's points and starts it again with new roles.");

        if (!confirmCancel)
        {
            ImGui.BeginDisabled(p is GamePhase.Lobby or GamePhase.Completed or GamePhase.Cancelled or GamePhase.TournamentResults);
            if (ImGui.Button("Cancel match…", new Vector2(140, 0))) confirmCancel = true;
            ImGui.EndDisabled();
        }
        else
        {
            ImGui.TextColored(Theme.Bad, "Cancel the whole match?");
            ImGui.SameLine();
            if (ImGui.Button("Yes, cancel")) { Host(HostAction.Cancel); confirmCancel = false; }
            ImGui.SameLine();
            if (ImGui.Button("No")) confirmCancel = false;
        }
        ImGui.SameLine();
        Btn("Return to lobby", HostAction.ReturnToLobby, p is GamePhase.Completed or GamePhase.Cancelled or GamePhase.TournamentResults, "Back to the lobby for a rematch.");

        ImGui.Separator();
        var locked = view.Locked;
        if (ImGui.Checkbox("Lock lobby (no new joins)", ref locked)) Host(HostAction.SetLocked, c => c.Flag = locked);
        ImGui.SameLine();
        if (ImGui.Button("New room code")) Host(HostAction.RotateCode);
        Theme.Tooltip("Old code stops working. Players already inside stay connected.");

        if (view.SimulationEnabled)
        {
            ImGui.Separator();
            ImGui.TextColored(Theme.Chaos, "Development: simulated players");
            if (ImGui.Button("Add simulated player")) Host(HostAction.AddBot);
            ImGui.SameLine();
            if (ImGui.Button("Ready all simulated players")) Host(HostAction.BotsReady);
            Theme.Dimmed("Simulated players auto-confirm catches against them and usually complete chaos challenges.");
        }
    }

    private void DrawPlayers(RoomView view)
    {
        ImGui.SetNextItemWidth(80);
        ImGui.InputInt("Points", ref scoreDelta);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(200);
        ImGui.InputTextWithHint("##reason", "Reason (optional)", ref scoreReason, 60);
        if (!ImGui.BeginTable("##hp", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH)) return;
        ImGui.TableSetupColumn("Player");
        ImGui.TableSetupColumn("Role", ImGuiTableColumnFlags.WidthFixed, 90);
        ImGui.TableSetupColumn("Actions");
        ImGui.TableHeadersRow();
        var preRound = view.Phase is GamePhase.Lobby or GamePhase.ReadyCheck or GamePhase.Intermission or GamePhase.RoundResults or GamePhase.Completed or GamePhase.Cancelled;
        var penaltyArea = view.Settings.Scoring.LeftArea;
        var penaltyRule = view.Settings.Scoring.RuleViolation;
        foreach (var p in view.Players)
        {
            ImGui.PushID(p.Id);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(p.Name + (p.IsHost ? " (host)" : "") + (p.IsBot ? " [sim]" : ""));
            Theme.Dimmed($"{p.Score} pts · {(p.Connected ? "online" : "offline")}{(p.SharesPosition ? " · shares position" : "")}{(p.Lives >= 0 && p.Role == PlayerRole.Hider ? $" · {p.Lives} lives" : "")}");
            ImGui.TableNextColumn();
            ImGui.TextColored(RulesEditor.RoleColor(p.Role), p.Watching ? "Watching" : p.Role.ToString());
            ImGui.TableNextColumn();
            if (!p.Watching && (preRound || view.Phase is GamePhase.Preparation or GamePhase.Hiding))
            {
                if (ImGui.SmallButton(preRound ? "Seeker next" : "Make seeker")) Host(HostAction.AssignRole, c => { c.TargetPlayerId = p.Id; c.Role = PlayerRole.Seeker; });
                ImGui.SameLine();
                if (ImGui.SmallButton(preRound ? "Hider next" : "Make hider")) Host(HostAction.AssignRole, c => { c.TargetPlayerId = p.Id; c.Role = PlayerRole.Hider; });
                if (preRound)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Random")) Host(HostAction.AssignRole, c => { c.TargetPlayerId = p.Id; c.Role = PlayerRole.Unassigned; });
                }
            }
            var delta = scoreDelta;
            var reason = scoreReason;
            if (ImGui.SmallButton($"{delta:+0;-0} pts")) Host(HostAction.AdjustScore, c => { c.TargetPlayerId = p.Id; c.Value = delta; c.Text = reason; });
            ImGui.SameLine();
            if (ImGui.SmallButton($"Left area −{penaltyArea}")) Host(HostAction.AdjustScore, c => { c.TargetPlayerId = p.Id; c.Value = -penaltyArea; c.Text = "left the play area"; });
            ImGui.SameLine();
            if (ImGui.SmallButton($"Rule −{penaltyRule}")) Host(HostAction.AdjustScore, c => { c.TargetPlayerId = p.Id; c.Value = -penaltyRule; c.Text = "rule violation"; });
            if (p.Id != view.YouId)
            {
                if (!p.IsBot && ImGui.SmallButton("Make host")) Host(HostAction.TransferHost, c => c.TargetPlayerId = p.Id);
                ImGui.SameLine();
                if (ImGui.SmallButton("Kick")) Host(HostAction.Kick, c => c.TargetPlayerId = p.Id);
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
        if (view.Settings.Players.Assignment != SeekerSelection.Manual && preRound)
            Theme.Dimmed("Tip: \"Seeker next\" picks only apply when seeker selection is set to Host picks (Rules tab).");
    }

    private void DrawRules(RoomView view)
    {
        if (draft == null || draftBaseVersion < 0)
        {
            draft = Presets.Clone(view.Settings);
            draftBaseVersion = view.Version;
        }
        var running = PhaseMachine.IsRoundActive(view.Phase) || view.Phase == GamePhase.Paused;
        if (running) ImGui.TextColored(Theme.Chaos, "Rules can be applied between rounds.");
        if (ImGui.BeginCombo("Load preset", draft.PresetName))
        {
            foreach (var n in Presets.Names.Concat(settings.SavedPresets.Keys.Where(k => !Presets.Names.Contains(k))))
            {
                if (ImGui.Selectable(n))
                {
                    var area = draft.Area;
                    var tournament = draft.Tournament;
                    draft = settings.SavedPresets.TryGetValue(n, out var saved) ? Presets.Clone(saved) : Presets.Create(n);
                    draft.Area = area;
                    draft.Tournament.Prizes = tournament.Prizes;
                }
            }
            ImGui.EndCombo();
        }
        ImGui.BeginDisabled(running);
        if (ImGui.Button("Apply rules")) ApplyDraft();
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Discard changes")) { draft = Presets.Clone(view.Settings); draftMessage = ""; }
        ImGui.SameLine();
        if (ImGui.Button("Save as my preset"))
        {
            var name = string.IsNullOrWhiteSpace(draft.PresetName) || Presets.Names.Contains(draft.PresetName) ? draft.PresetName + " (mine)" : draft.PresetName;
            draft.PresetName = name;
            settings.SavedPresets[name] = Presets.Clone(draft);
            save();
            draftMessage = $"Saved as \"{name}\".";
        }
        if (draftMessage.Length > 0) Theme.Dimmed(draftMessage);
        ImGui.Separator();
        RulesEditor.Draw(draft, compact: true);
    }

    private void ApplyDraft()
    {
        var copy = Presets.Clone(draft!);
        session.Do(async () =>
        {
            var error = await session.Client.UpdateSettings(copy);
            draftMessage = error ?? "Rules applied.";
            draftBaseVersion = -1;
            return null;
        });
    }

    private void DrawChaos(RoomView view)
    {
        var hunting = PhaseMachine.IsHunting(view.Phase);
        ImGui.TextWrapped("Trigger an event by hand. The server refuses events that conflict with active ones or whose conditions aren't met, and tells you why.");
        if (!hunting) ImGui.TextColored(Theme.Chaos, "Events can be triggered while seeking.");
        foreach (var active in view.ActiveChaos.Where(c => c.EndsAtMs > session.Client.ServerNowMs))
        {
            ImGui.TextColored(Theme.Chaos, $"Active: {active.Name} ({active.AffectedText}) — {Theme.Clock(active.EndsAtMs - session.Client.ServerNowMs)}");
            ImGui.SameLine();
            if (ImGui.SmallButton("End now##" + active.InstanceId)) Host(HostAction.EndChaos, c => c.Text = active.InstanceId);
        }
        ImGui.Separator();
        ImGui.BeginDisabled(!hunting);
        var i = 0;
        foreach (var e in ChaosCatalog.All)
        {
            var enabled = view.Settings.Chaos.Events.GetValueOrDefault(e.Id)?.Enabled ?? true;
            var inMode = e.Modes.Contains(view.Mode);
            ImGui.BeginDisabled(!inMode);
            if (ImGui.Button((view.Settings.Awards.ThemedNames ? e.Name : e.NeutralName) + "##trg" + e.Id, new Vector2(180, 0)))
                Host(HostAction.TriggerChaos, c => c.Text = e.Id);
            ImGui.EndDisabled();
            Theme.Tooltip(e.Description + (enabled ? "" : "\n(disabled for random selection)") + (inMode ? "" : "\nNot available in this mode."));
            if (++i % 3 != 0) ImGui.SameLine();
        }
        ImGui.EndDisabled();
        ImGui.NewLine();
        ImGui.Separator();
        Theme.Dimmed("Configure random events, weights and timing in the Rules tab (between rounds).");
    }

    private void DrawDisputes(RoomView view)
    {
        var open = view.Catches.Where(c => c.State is CatchState.Disputed or CatchState.Pending).ToList();
        if (open.Count == 0) Theme.Dimmed("No open catches.");
        foreach (var c in open)
        {
            ImGui.PushID(c.Id);
            ImGui.TextUnformatted($"{c.SeekerName} → {c.HiderName}: {(c.State == CatchState.Pending ? "waiting for the hider" : "disputed")}");
            var dist = c.DistanceOk switch { true => "within catch distance", false => "too far", _ => "distance not checked (no position consent)" };
            Theme.Dimmed($"{c.Note} · {dist} · {DateTimeOffset.FromUnixTimeMilliseconds(c.CreatedAtMs).ToLocalTime():HH:mm:ss}");
            if (ImGui.Button("Uphold catch")) Host(HostAction.ResolveCatch, x => { x.Text = c.Id; x.Flag = true; });
            ImGui.SameLine();
            if (ImGui.Button("Reject catch")) Host(HostAction.ResolveCatch, x => { x.Text = c.Id; x.Flag = false; });
            ImGui.Separator();
            ImGui.PopID();
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("Chaos challenges");
        Theme.Dimmed("Override a player's challenge result (e.g. someone clearly didn't jump).");
        foreach (var chaos in view.ActiveChaos)
        {
            ImGui.TextUnformatted($"{chaos.Name}: {chaos.AffectedText}");
            foreach (var p in view.Players.Where(p => chaos.AffectedText.Contains(p.Name)))
            {
                ImGui.PushID(chaos.InstanceId + p.Id);
                ImGui.BulletText(p.Name);
                ImGui.SameLine();
                if (ImGui.SmallButton("Completed")) Host(HostAction.ResolveChallenge, x => { x.TargetPlayerId = p.Id; x.Text = chaos.InstanceId; x.Flag = true; });
                ImGui.SameLine();
                if (ImGui.SmallButton("Failed")) Host(HostAction.ResolveChallenge, x => { x.TargetPlayerId = p.Id; x.Text = chaos.InstanceId; x.Flag = false; });
                ImGui.PopID();
            }
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("Rule reports");
        Theme.Dimmed("Sent automatically by players' plugins (mounting when mounts are off, leaving the area…). They're hints, not proof.");
        if (view.RuleReports.Count == 0) Theme.Dimmed("None.");
        foreach (var r in view.RuleReports.AsEnumerable().Reverse())
            ImGui.TextUnformatted($"{DateTimeOffset.FromUnixTimeMilliseconds(r.AtMs).ToLocalTime():HH:mm}  {r.PlayerName}: {r.Rule}");
    }

    private void DrawArea(RoomView view)
    {
        draft ??= Presets.Clone(view.Settings);
        var a = draft.Area;
        var game = session.Game;
        ImGui.TextWrapped("Define where the match takes place. Players get a local warning when they leave; nobody is moved automatically. Apply in the Rules tab.");
        ImGui.TextUnformatted($"Zone: {(a.TerritoryId == 0 ? "anywhere" : game.TerritoryName(a.TerritoryId))}");
        ImGui.SameLine();
        if (ImGui.SmallButton("Use my current zone")) { a.TerritoryId = game.TerritoryId; a.TerritoryName = game.TerritoryName(game.TerritoryId); a.WorldId = game.WorldId; }
        ImGui.SameLine();
        if (ImGui.SmallButton("Anywhere")) { a.TerritoryId = 0; a.Shape = BoundaryShape.None; }
        if (a.TerritoryId != 0)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Also allow my current zone") && game.TerritoryId != a.TerritoryId && !a.ExtraTerritories.Contains(game.TerritoryId))
                a.ExtraTerritories.Add(game.TerritoryId);
            Theme.Tooltip("For house interiors, apartments or connected zones.");
            if (a.ExtraTerritories.Count > 0)
            {
                Theme.Dimmed("Also allowed: " + string.Join(", ", a.ExtraTerritories.Select(game.TerritoryName)));
                ImGui.SameLine();
                if (ImGui.SmallButton("Clear extra zones")) a.ExtraTerritories.Clear();
            }
        }

        var shape = (int)a.Shape;
        if (ImGui.Combo("Boundary", ref shape, ["None (whole zone)", "Circle", "Rectangle"], 3)) a.Shape = (BoundaryShape)shape;
        var pos = game.Position;
        if (a.Shape == BoundaryShape.Circle)
        {
            if (pos != null && ImGui.Button("Centre on me")) { a.CenterX = pos.Value.X; a.CenterZ = pos.Value.Z; }
            var r = a.Radius;
            if (ImGui.SliderFloat("Radius (yalms)", ref r, 10, 500, "%.0f")) a.Radius = r;
            Theme.Dimmed($"Centre X {a.CenterX:0.0}, Z {a.CenterZ:0.0}");
        }
        else if (a.Shape == BoundaryShape.Rectangle)
        {
            if (pos != null && ImGui.Button("Corner 1 = my position")) { a.MinX = pos.Value.X; a.MinZ = pos.Value.Z; }
            ImGui.SameLine();
            if (pos != null && ImGui.Button("Corner 2 = my position")) { a.MaxX = pos.Value.X; a.MaxZ = pos.Value.Z; }
            if (a.MaxX < a.MinX) (a.MinX, a.MaxX) = (a.MaxX, a.MinX);
            if (a.MaxZ < a.MinZ) (a.MinZ, a.MaxZ) = (a.MaxZ, a.MinZ);
            Theme.Dimmed($"X {a.MinX:0.0} … {a.MaxX:0.0}, Z {a.MinZ:0.0} … {a.MaxZ:0.0}");
        }
        var limitHeight = a.MinY != 0 || a.MaxY != 0;
        if (ImGui.Checkbox("Limit height (floors, rooftops)", ref limitHeight))
        {
            if (limitHeight && pos != null) { a.MinY = pos.Value.Y - 5; a.MaxY = pos.Value.Y + 10; }
            else { a.MinY = 0; a.MaxY = 0; }
        }
        if (limitHeight)
        {
            var minY = a.MinY;
            var maxY = a.MaxY;
            if (ImGui.InputFloat("Lowest height", ref minY, 1, 5, "%.1f")) a.MinY = minY;
            if (ImGui.InputFloat("Highest height", ref maxY, 1, 5, "%.1f")) a.MaxY = maxY;
        }
        if (pos != null && (a.TerritoryId != 0 || a.Shape != BoundaryShape.None))
        {
            var inside = Boundary.IsInside(a, game.TerritoryId, pos.Value);
            ImGui.TextColored(inside ? Theme.Good : Theme.Bad, inside ? "You are inside this area." : "You are outside this area.");
        }

        ImGui.Separator();
        ImGui.TextUnformatted("Checkpoints (used by Dinner Time)");
        ImGui.SetNextItemWidth(180);
        ImGui.InputTextWithHint("##cp", "Name, e.g. the fountain", ref checkpointName, 32);
        ImGui.SameLine();
        ImGui.BeginDisabled(pos == null);
        if (ImGui.Button("Add checkpoint here") && pos != null)
        {
            a.Checkpoints.Add(new Checkpoint { Name = checkpointName.Trim(), TerritoryId = game.TerritoryId, X = pos.Value.X, Y = pos.Value.Y, Z = pos.Value.Z });
            checkpointName = "";
        }
        ImGui.EndDisabled();
        for (var i = 0; i < a.Checkpoints.Count; i++)
        {
            var cp = a.Checkpoints[i];
            ImGui.BulletText($"{(cp.Name.Length > 0 ? cp.Name : "Checkpoint " + (i + 1))} ({game.TerritoryName(cp.TerritoryId)}, {cp.Radius:0}y)");
            ImGui.SameLine();
            if (ImGui.SmallButton("Remove##cp" + i)) { a.Checkpoints.RemoveAt(i); break; }
        }
        ImGui.Separator();
        var running = PhaseMachine.IsRoundActive(view.Phase) || view.Phase == GamePhase.Paused;
        ImGui.BeginDisabled(running);
        if (ImGui.Button("Apply area")) ApplyDraft();
        ImGui.EndDisabled();
        if (draftMessage.Length > 0) Theme.Dimmed(draftMessage);
        Theme.Dimmed("Visual map editing is planned; for now use your own position to place shapes.");
    }

    private void DrawTournament(RoomView view)
    {
        draft ??= Presets.Clone(view.Settings);
        var t = draft.Tournament;
        ImGui.TextWrapped("A match with more than one round is a tournament: points add up across rounds and the top player wins.");
        var rounds = draft.Timing.Rounds;
        if (ImGui.SliderInt("Rounds", ref rounds, 1, 20)) draft.Timing.Rounds = rounds;
        var rotate = t.RotateSeekers;
        if (ImGui.Checkbox("Rotate seekers between rounds", ref rotate)) t.RotateSeekers = rotate;
        var random = t.RandomizeModes;
        if (ImGui.Checkbox("Random mode each round (from the list)", ref random)) t.RandomizeModes = random;
        ImGui.TextUnformatted("Mode rotation (empty = always the selected mode):");
        foreach (var m in GameModes.All)
        {
            var on = t.ModeRotation.Contains(m.Id);
            if (ImGui.Checkbox(m.Name + "##rot", ref on))
            {
                if (on) t.ModeRotation.Add(m.Id);
                else t.ModeRotation.RemoveAll(x => x == m.Id);
            }
        }

        ImGui.Separator();
        ImGui.TextUnformatted("Prizes");
        Theme.Dimmed("Records what you intend to give and whether you've handed it out. The plugin never trades, transfers gil or takes entry fees.");
        ImGui.SetNextItemWidth(60);
        ImGui.InputInt("Place", ref prizePlace);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(220);
        ImGui.InputTextWithHint("##prize", "e.g. 500k gil, a minion", ref prizeText, 80);
        ImGui.SameLine();
        if (ImGui.Button("Add prize") && prizeText.Trim().Length > 0)
        {
            t.Prizes.Add(new Prize { Place = Math.Clamp(prizePlace, 1, 48), Description = prizeText.Trim() });
            prizeText = "";
        }
        for (var i = 0; i < view.Settings.Tournament.Prizes.Count; i++)
        {
            var prize = view.Settings.Tournament.Prizes[i];
            var winner = view.Standings.FirstOrDefault(s => s.Rank == prize.Place);
            ImGui.BulletText($"#{prize.Place}: {prize.Description} → {(winner?.Name ?? "—")}");
            ImGui.SameLine();
            var delivered = prize.Delivered;
            var index = i;
            if (ImGui.Checkbox("Delivered##pz" + i, ref delivered)) Host(HostAction.MarkPrizeDelivered, c => { c.Value = index; c.Flag = delivered; });
        }
        if (t.Prizes.Count != view.Settings.Tournament.Prizes.Count) Theme.Dimmed("New prizes are saved when you apply the rules.");

        var running = PhaseMachine.IsRoundActive(view.Phase) || view.Phase == GamePhase.Paused;
        ImGui.BeginDisabled(running);
        if (ImGui.Button("Apply tournament settings")) ApplyDraft();
        ImGui.EndDisabled();

        ImGui.Separator();
        ImGui.TextUnformatted("Standings");
        Theme.Dimmed("Ties: round wins, then catches, then survival time. Use the Players tab to award bonus points.");
        foreach (var s in view.Standings) ImGui.TextUnformatted($"{s.Rank}. {s.Name} — {s.Points} pts · {s.RoundWins} wins · {s.Catches} catches");
    }
}
