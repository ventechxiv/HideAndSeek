using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace HideAndSeek.Plugin.Game;

/// <summary>
/// Read-only snapshot of the local client, refreshed on the framework thread.
/// Reads only: own character, own position, own target, own conditions. Never other players' account ids.
/// </summary>
public sealed class LocalGame(IObjectTable objects, ITargetManager targets, IClientState client, ICondition condition, IPlayerState player, IDataManager data)
{
    private readonly Dictionary<uint, string> territoryNames = new();

    public bool LoggedIn { get; private set; }
    public string CharacterName { get; private set; } = "";
    public uint HomeWorldId { get; private set; }
    public uint WorldId { get; private set; }
    public uint TerritoryId { get; private set; }
    public uint Instance { get; private set; }
    public Vector3? Position { get; private set; }
    public bool Mounted { get; private set; }
    public bool Flying { get; private set; }
    public bool BetweenAreas { get; private set; }
    public bool InPvP { get; private set; }

    /// <summary>Call from IFramework.Update only.</summary>
    public void Refresh()
    {
        LoggedIn = client.IsLoggedIn && player.IsLoaded;
        if (!LoggedIn)
        {
            Position = null;
            return;
        }
        CharacterName = player.CharacterName;
        HomeWorldId = player.HomeWorld.RowId;
        WorldId = player.CurrentWorld.RowId;
        TerritoryId = client.TerritoryType;
        Instance = (uint)client.Instance;
        InPvP = client.IsPvP;
        Position = objects.LocalPlayer?.Position;
        Mounted = condition[ConditionFlag.Mounted];
        Flying = condition[ConditionFlag.InFlight] || condition[ConditionFlag.Diving];
        BetweenAreas = condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
    }

    /// <summary>The currently targeted player character (name + home world), if any. Framework thread only.</summary>
    public (string Name, uint HomeWorld)? TargetedPlayer()
    {
        if (targets.Target is IPlayerCharacter pc) return (pc.Name.TextValue, pc.HomeWorld.RowId);
        return null;
    }

    public string TerritoryName(uint id)
    {
        if (id == 0) return "Anywhere";
        if (territoryNames.TryGetValue(id, out var name)) return name;
        var row = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(id);
        name = row?.PlaceName.ValueNullable?.Name.ToString() ?? "";
        if (string.IsNullOrEmpty(name)) name = $"Zone {id}";
        territoryNames[id] = name;
        return name;
    }
}
