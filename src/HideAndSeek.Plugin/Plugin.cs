using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using HideAndSeek.Core.Engine;
using HideAndSeek.Plugin.Game;
using HideAndSeek.Plugin.Net;
using HideAndSeek.Plugin.UI;
using HideAndSeek.Protocol;

namespace HideAndSeek.Plugin;

public sealed class Plugin : IDalamudPlugin
{
    private const string LongCommand = "/hideandseek";
    private const string ShortCommand = "/has";
    private const string Usage = "/has — main window · join CODE · leave · ready · catch · hint · hud · host · settings";

    public static string ConfigDirectory { get; private set; } = "";

    private readonly IDalamudPluginInterface pi;
    private readonly ICommandManager commands;
    private readonly IFramework framework;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly SettingsStore store;
    private readonly PluginSettings settings;
    private readonly GameClient client;
    private readonly GameSession session;
    private readonly WindowSystem windows = new("HideAndSeek");
    private readonly MainWindow main;
    private readonly LobbyWindow lobby;
    private readonly HostWindow host;
    private readonly HudWindow hud;
    private readonly ResultsWindow results;
    private readonly SetupWizard setup;
    private readonly ChangelogWindow changelog;
    private GamePhase lastPhase = GamePhase.Lobby;
    private bool wasInRoom;

    public Plugin(IDalamudPluginInterface pi, ICommandManager commands, IFramework framework, IChatGui chat, IPluginLog log,
        IObjectTable objects, ITargetManager targets, IClientState clientState, ICondition condition, IPlayerState playerState,
        IDataManager data, INotificationManager notifications, IKeyState keys)
    {
        this.pi = pi;
        this.commands = commands;
        this.framework = framework;
        this.chat = chat;
        this.log = log;
        ConfigDirectory = pi.ConfigDirectory.FullName;
        Directory.CreateDirectory(ConfigDirectory);

        store = new SettingsStore(Path.Combine(ConfigDirectory, "settings.json"));
        var (loaded, message) = store.Load();
        settings = loaded;
        if (message.Length > 0) log.Warning("Settings: {Message}", message);
        Theme.Settings = settings;
        Loc.Load(ConfigDirectory, clientState.ClientLanguage.ToString().ToLowerInvariant());

        client = new GameClient(settings, Save, e => log.Warning("{Error}", e));
        var game = new LocalGame(objects, targets, clientState, condition, playerState, data);
        session = new GameSession(client, game, settings, chat, notifications, keys, log);

        changelog = new ChangelogWindow(settings, Save);
        main = new MainWindow(session, settings, Save, OpenLobby, () => changelog.IsOpen = true);
        host = new HostWindow(session, settings, Save);
        lobby = new LobbyWindow(session, settings, () => host.IsOpen = true);
        hud = new HudWindow(session, settings, Save, () => main.Open(MainTab.Play)) { IsOpen = true };
        results = new ResultsWindow(session, settings);
        setup = new SetupWizard(session, settings, Save) { IsOpen = !settings.SetupCompleted };
        changelog.IsOpen = changelog.ShouldAutoOpen;
        foreach (var w in new Window[] { main, lobby, host, hud, results, setup, changelog, new BannerWindow(session, settings) }) windows.AddWindow(w);

        session.ToggleHudRequested += ToggleHud;
        pi.UiBuilder.Draw += windows.Draw;
        pi.UiBuilder.OpenMainUi += ToggleMain;
        pi.UiBuilder.OpenConfigUi += OpenSettings;
        framework.Update += OnUpdate;

        commands.AddHandler(LongCommand, new CommandInfo(OnCommand) { HelpMessage = "Open Hide and Seek. " + Usage });
        commands.AddHandler(ShortCommand, new CommandInfo(OnCommand) { HelpMessage = "Short for /hideandseek." });

        if (settings.ResumeToken.Length > 0 && settings.AutoReconnect)
            _ = Task.Run(async () =>
            {
                var error = await client.ResumeSaved();
                if (error == null) log.Information("Rejoined lobby {Code}", settings.ResumeRoomCode);
            });
    }

    public void Dispose()
    {
        commands.RemoveHandler(LongCommand);
        commands.RemoveHandler(ShortCommand);
        framework.Update -= OnUpdate;
        pi.UiBuilder.Draw -= windows.Draw;
        pi.UiBuilder.OpenMainUi -= ToggleMain;
        pi.UiBuilder.OpenConfigUi -= OpenSettings;
        session.ToggleHudRequested -= ToggleHud;
        windows.RemoveAllWindows();
        session.Dispose();
        // Keep the resume token: a plugin reload rejoins the same lobby.
        _ = client.Disconnect().ContinueWith(_ => client.Dispose());
    }

    private void Save()
    {
        try { store.Save(settings); }
        catch (IOException ex) { log.Error(ex, "Could not save settings"); }
    }

    private void OnUpdate(IFramework _)
    {
        session.Update();
        var view = client.View;
        if (view == null)
        {
            if (wasInRoom) lobby.IsOpen = host.IsOpen = results.IsOpen = false;
            wasInRoom = false;
            return;
        }
        if (!wasInRoom)
        {
            wasInRoom = true;
            lobby.IsOpen = true;
        }
        if (view.Phase != lastPhase)
        {
            if (view.Phase is GamePhase.Preparation && lastPhase is GamePhase.Lobby or GamePhase.ReadyCheck) lobby.IsOpen = false;
            if (view.Phase is GamePhase.Lobby) lobby.IsOpen = true;
            lastPhase = view.Phase;
        }
        results.AutoOpen();
    }

    private void ToggleMain() => main.Toggle();
    private void OpenSettings() => main.Open(MainTab.Settings);
    private void OpenLobby() => lobby.IsOpen = true;

    private void ToggleHud()
    {
        settings.ShowHud = !settings.ShowHud;
        Save();
        chat.Print($"[Hide and Seek] HUD {(settings.ShowHud ? "shown" : "hidden")}.");
    }

    private void OnCommand(string command, string args)
    {
        var parts = args.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var verb = parts.Length > 0 ? parts[0].ToLowerInvariant() : "";
        var rest = parts.Length > 1 ? parts[1].Trim() : "";
        switch (verb)
        {
            case "":
                ToggleMain();
                break;
            case "join":
                if (rest.Length < 4)
                {
                    chat.PrintError("[Hide and Seek] Usage: /has join HS-XXXXXX");
                    break;
                }
                if (client.View != null)
                {
                    chat.PrintError("[Hide and Seek] Leave your current lobby first (/has leave).");
                    break;
                }
                if (settings.DisplayName.Trim().Length < 2)
                {
                    main.PrefillJoin(rest);
                    main.Open(MainTab.Play);
                    chat.PrintError("[Hide and Seek] Choose a display name first.");
                    break;
                }
                var code = Ids.NormalizeRoomCode(rest);
                _ = Task.Run(async () =>
                {
                    var error = await client.Join(code, false);
                    if (error != null) session.Local(error, NoticeKind.Error);
                });
                break;
            case "leave":
                if (client.View == null) chat.PrintError("[Hide and Seek] You're not in a lobby.");
                else _ = client.Leave();
                break;
            case "ready":
                var me = client.View?.Players.FirstOrDefault(p => p.Id == client.View.YouId);
                if (me == null) chat.PrintError("[Hide and Seek] You're not in a lobby.");
                else session.Do(() => client.Player(PlayerAction.SetReady, c => c.Flag = !me.Ready));
                break;
            case "catch":
                session.CatchTarget();
                break;
            case "hint":
                if (client.View == null) chat.PrintError("[Hide and Seek] You're not in a lobby.");
                else session.RequestHint(rest.Equals("clue", StringComparison.OrdinalIgnoreCase) ? HintKind.Clue : rest.Equals("zone", StringComparison.OrdinalIgnoreCase) ? HintKind.Zone : HintKind.HotCold);
                break;
            case "hud":
                ToggleHud();
                break;
            case "host":
                if (client.View is not { IsHost: true }) chat.PrintError("[Hide and Seek] Only the host has host controls.");
                else host.IsOpen = true;
                break;
            case "lobby":
                if (client.View == null) chat.PrintError("[Hide and Seek] You're not in a lobby.");
                else lobby.IsOpen = true;
                break;
            case "settings":
            case "config":
                OpenSettings();
                break;
            case "help":
                main.Open(MainTab.Help);
                break;
            default:
                chat.PrintError($"[Hide and Seek] Unknown command \"{verb}\". {Usage}");
                break;
        }
    }
}
