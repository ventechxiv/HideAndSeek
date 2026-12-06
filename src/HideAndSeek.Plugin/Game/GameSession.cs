using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using HideAndSeek.Core.Engine;
using HideAndSeek.Plugin.Net;
using HideAndSeek.Protocol;

namespace HideAndSeek.Plugin.Game;

public sealed record Banner(string Title, string Text, NoticeKind Kind, DateTime ShownAt);

/// <summary>
/// Glue between the game, the server connection and the UI. Runs on the framework thread:
/// identity hash, opt-in position reports, voluntary-rule warnings, notices, sounds and hotkeys.
/// It never moves the character, targets anyone, or blocks input.
/// </summary>
public sealed partial class GameSession : IDisposable
{
    private const long PositionIntervalMs = 2_000;

    private readonly GameClient client;
    private readonly LocalGame game;
    private readonly PluginSettings settings;
    private readonly IChatGui chat;
    private readonly INotificationManager notifications;
    private readonly IKeyState keys;
    private readonly IPluginLog log;
    private readonly ConcurrentQueue<Func<Task>> pending = new();

    private string identitySentFor = "";
    private bool? sharingSent;
    private long lastPositionMs;
    private long lastClockSyncMs;
    private bool wasOutside;
    private long lastOutsideWarnMs;
    private bool wasMounted;
    private bool wasFlying;
    private uint lastTerritory;
    private readonly HashSet<string> autoConfirmed = new();
    private readonly Dictionary<int, bool> keyWasDown = new();

    public GameSession(GameClient client, LocalGame game, PluginSettings settings, IChatGui chat, INotificationManager notifications, IKeyState keys, IPluginLog log)
    {
        this.client = client;
        this.game = game;
        this.settings = settings;
        this.chat = chat;
        this.notifications = notifications;
        this.keys = keys;
        this.log = log;
        client.Joined += OnJoined;
    }

    public List<Banner> Banners { get; } = new();
    public string StatusMessage { get; private set; } = "";
    public event Action? ToggleHudRequested;
    public event Action? OpenCatchPicker;

    public RoomView? View => client.View;
    public GameClient Client => client;
    public LocalGame Game => game;

    /// <summary>Queue work that must run on the framework thread (game reads), e.g. a catch on the current target.</summary>
    public void OnFramework(Func<Task> work) => pending.Enqueue(work);

    private Task OnJoined()
    {
        identitySentFor = "";
        sharingSent = null;
        pending.Enqueue(async () =>
        {
            await client.Player(PlayerAction.SetPositionSharing, c => c.Flag = settings.SharePosition);
            sharingSent = settings.SharePosition;
        });
        return Task.CompletedTask;
    }

    public void Update()
    {
        game.Refresh();
        while (pending.TryDequeue(out var work)) _ = Run(work);

        var view = client.View;
        DrainNotices();
        PollHotkeys(view);
        if (view == null || !game.LoggedIn) return;

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (now - lastClockSyncMs > 60_000)
        {
            lastClockSyncMs = now;
            _ = client.SyncClock();
        }

        // Identity hash for "catch my target": computed locally with the room's salt; the name never leaves the PC.
        var identityKey = client.IdentitySalt + game.CharacterName + game.HomeWorldId;
        if (client.IdentitySalt.Length > 0 && game.CharacterName.Length > 0 && identitySentFor != identityKey)
        {
            identitySentFor = identityKey;
            var hash = Ids.IdentityHash(client.IdentitySalt, game.CharacterName, game.HomeWorldId);
            _ = Run(() => client.SetIdentity(hash));
        }

        if (sharingSent != null && sharingSent != settings.SharePosition)
        {
            var share = settings.SharePosition;
            sharingSent = share;
            _ = Run(() => client.Player(PlayerAction.SetPositionSharing, c => c.Flag = share));
        }

        var playing = PhaseMachine.IsRoundActive(view.Phase) && view.You.Status == PlayerStatus.Active &&
                      view.You.Role is PlayerRole.Hider or PlayerRole.Seeker;

        if (playing && settings.SharePosition && !game.InPvP && game.Position is { } pos && !game.BetweenAreas && now - lastPositionMs >= PositionIntervalMs)
        {
            lastPositionMs = now;
            var report = new PositionReport { TerritoryId = game.TerritoryId, WorldId = game.WorldId, Instance = game.Instance, X = pos.X, Y = pos.Y, Z = pos.Z };
            _ = client.ReportPosition(report);
        }

        if (playing && view.Phase is GamePhase.Hiding or GamePhase.Seeking or GamePhase.SuddenDeath) CheckRules(view, now);
        else
        {
            wasOutside = false;
            lastTerritory = game.TerritoryId;
        }
        AutoConfirmCheckpoint(view);
    }

    private async Task Run(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) { log.Error(ex, "Hide and Seek background task failed"); }
    }

    private async Task Run(Func<Task<string?>> work)
    {
        try
        {
            var error = await work();
            if (error != null) StatusMessage = error;
        }
        catch (Exception ex) { log.Error(ex, "Hide and Seek background task failed"); }
    }

    // ── Voluntary rules: warn locally, optionally tell the host. Never block anything. ──

    private void CheckRules(RoomView view, long now)
    {
        var rules = view.Settings.Movement;
        if (game.Mounted && !wasMounted && !rules.Mounts) Violation("Mounted (mounts are off in this match)");
        if (game.Flying && !wasFlying && !rules.Flying) Violation("Flying (flying is off in this match)");
        wasMounted = game.Mounted;
        wasFlying = game.Flying;

        if (lastTerritory != 0 && game.TerritoryId != lastTerritory && !game.BetweenAreas)
        {
            if (!rules.ZoneTransitions) Violation("Changed zone (zone changes are off in this match)");
        }
        if (!game.BetweenAreas) lastTerritory = game.TerritoryId;

        var area = view.Settings.Area;
        if ((area.TerritoryId != 0 || area.Shape != BoundaryShape.None) && game.Position is { } pos && !game.BetweenAreas)
        {
            var inside = Boundary.IsInside(area, game.TerritoryId, pos);
            if (!inside && (!wasOutside || now - lastOutsideWarnMs > 15_000))
            {
                lastOutsideWarnMs = now;
                Local("You are outside the play area. Please head back.", NoticeKind.Warning);
                if (!wasOutside && settings.ReportRuleWarnings) _ = Run(() => client.Player(PlayerAction.ReportRule, c => c.Text = "Left the play area"));
            }
            if (inside && wasOutside) Local("Back inside the play area.", NoticeKind.Success);
            wasOutside = !inside;
        }
    }

    private void Violation(string what)
    {
        Local("Rule reminder: " + what + ".", NoticeKind.Warning);
        if (settings.ReportRuleWarnings) _ = Run(() => client.Player(PlayerAction.ReportRule, c => c.Text = what));
    }

    /// <summary>Dinner Time: if your own position is inside a checkpoint, confirm for you (local check, nothing shared).</summary>
    private void AutoConfirmCheckpoint(RoomView view)
    {
        if (game.Position is not { } pos) return;
        foreach (var c in view.ActiveChaos.Where(c => c.EventId == "dinner_time" && c.NeedsYourConfirmation && !autoConfirmed.Contains(c.InstanceId)))
        {
            if (view.Settings.Area.Checkpoints.Any(cp => Boundary.IsAtCheckpoint(cp, game.TerritoryId, pos)))
            {
                autoConfirmed.Add(c.InstanceId);
                var id = c.InstanceId;
                _ = Run(() => client.Player(PlayerAction.ConfirmChallenge, x => x.Text = id));
                Local("You reached the checkpoint!", NoticeKind.Success);
            }
        }
    }

    // ── Actions used by the UI and commands ──

    /// <summary>Catch the in-game target if it's a player; otherwise open the participant picker.</summary>
    public void CatchTarget()
    {
        var view = client.View;
        if (view == null) { Local("You're not in a lobby.", NoticeKind.Error); return; }
        if (game.InPvP) { Local("Hide and Seek is disabled in PvP.", NoticeKind.Error); return; }
        if (view.You.Role != PlayerRole.Seeker) { Local("Only seekers can catch.", NoticeKind.Error); return; }
        var target = game.TargetedPlayer();
        if (target == null)
        {
            OpenCatchPicker?.Invoke();
            Local("Target a player first, or pick them from the list.", NoticeKind.Info);
            return;
        }
        var hash = Ids.IdentityHash(client.IdentitySalt, target.Value.Name, target.Value.HomeWorld);
        _ = Run(() => client.Player(PlayerAction.RequestCatch, c => c.TargetIdentity = hash));
    }

    public void CatchPlayer(string playerId) => _ = Run(() => client.Player(PlayerAction.RequestCatch, c => c.TargetPlayerId = playerId));

    public void RequestHint(HintKind kind) => _ = Run(() => client.Player(PlayerAction.RequestHint, c => c.HintKind = kind));

    public void Do(Func<Task<string?>> action) => _ = Run(action);

    // ── Notices, sounds, banners ──

    private void DrainNotices()
    {
        while (client.Removals.TryDequeue(out var reason)) Local(reason, NoticeKind.Warning);
        while (client.Notices.TryDequeue(out var n)) Show(n);
        Banners.RemoveAll(b => (DateTime.UtcNow - b.ShownAt).TotalSeconds > settings.BannerSeconds);
    }

    public void Local(string text, NoticeKind kind) => Show(new Notice { Text = text, Kind = kind });

    [GeneratedRegex(@"zone #(\d+)")]
    private static partial Regex ZoneRef();

    private void Show(Notice n)
    {
        var text = ZoneRef().Replace(n.Text, m => game.TerritoryName(uint.Parse(m.Groups[1].Value)));
        if (settings.ChatMessages)
        {
            if (n.Kind == NoticeKind.Error) chat.PrintError("[Hide and Seek] " + text);
            else chat.Print("[Hide and Seek] " + text);
        }
        if (settings.ToastNotifications && n.Kind != NoticeKind.Chaos)
        {
            notifications.AddNotification(new Notification
            {
                Title = "Hide and Seek",
                Content = text,
                Type = n.Kind switch
                {
                    NoticeKind.Success => NotificationType.Success,
                    NoticeKind.Warning => NotificationType.Warning,
                    NoticeKind.Error => NotificationType.Error,
                    _ => NotificationType.Info,
                },
            });
        }
        if (n.Kind == NoticeKind.Chaos && settings.ChaosBanner)
        {
            Banners.Add(new Banner("Kitty Chaos", text, n.Kind, DateTime.UtcNow));
            if (Banners.Count > 3) Banners.RemoveAt(0);
        }
        PlaySound(n);
    }

    private void PlaySound(Notice n)
    {
        if (!settings.Sounds || string.IsNullOrEmpty(n.SoundId)) return;
        var effect = n.SoundId switch
        {
            "chaos" => settings.SoundChaos,
            "caught" or "catch" or "found" => settings.SoundCaught,
            "win" or "seek" or "hide" or "role" or "ready" => settings.SoundRound,
            "dispute" or "escape" or "clue" => settings.SoundAlert,
            _ => 0,
        };
        if (effect is >= 1 and <= 16) PlayChatSound((uint)effect);
    }

    /// <summary>Plays one of the game's &lt;se.1&gt;–&lt;se.16&gt; chat sounds (verified: UIGlobals.PlayChatSoundEffect).</summary>
    public static void PlayChatSound(uint effect) => UIGlobals.PlayChatSoundEffect(effect);

    // ── Hotkeys: polled, never consumed ──

    private void PollHotkeys(RoomView? view)
    {
        if (Pressed(settings.HudKey, settings.HudKeyCtrl, false)) ToggleHudRequested?.Invoke();
        if (view == null) return;
        if (Pressed(settings.CatchKey, settings.CatchKeyCtrl, settings.CatchKeyShift)) CatchTarget();
        if (Pressed(settings.HintKey, settings.HintKeyCtrl, false)) RequestHint(HintKind.HotCold);
    }

    private bool Pressed(int vk, bool ctrl, bool shift)
    {
        if (vk <= 0 || !Enum.IsDefined(typeof(VirtualKey), (VirtualKey)vk) || !keys.IsVirtualKeyValid((VirtualKey)vk)) return false;
        var down = keys[(VirtualKey)vk] && (!ctrl || keys[VirtualKey.CONTROL]) && (!shift || keys[VirtualKey.SHIFT]);
        var was = keyWasDown.GetValueOrDefault(vk);
        keyWasDown[vk] = down;
        return down && !was;
    }

    public void Dispose() => client.Joined -= OnJoined;
}
