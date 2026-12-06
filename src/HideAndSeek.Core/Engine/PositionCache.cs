using System.Numerics;
using HideAndSeek.Protocol;

namespace HideAndSeek.Core.Engine;

public sealed class PositionSample
{
    public uint TerritoryId { get; init; }
    public uint WorldId { get; init; }
    public uint Instance { get; init; }
    public Vector3 Position { get; init; }
    public long AtMs { get; init; }
    public long StillSinceMs { get; init; }
}

/// <summary>
/// Latest opted-in position per player. In memory only: never serialized, never logged, never put in a view,
/// cleared at the end of every round and whenever a player withdraws consent.
/// </summary>
public sealed class PositionCache
{
    public const long FreshForMs = 10_000;
    public const long MinIntervalMs = 1_000;
    private const float StillThreshold = 0.5f;

    private readonly Dictionary<string, PositionSample> latest = new();
    /// <summary>Longest stationary stretch per player this round (milliseconds), for the Sleepy Kitty award.</summary>
    public Dictionary<string, long> LongestStillMs { get; } = new();

    public bool Update(string playerId, PositionReport report, long now)
    {
        if (!float.IsFinite(report.X) || !float.IsFinite(report.Y) || !float.IsFinite(report.Z)) return false;
        var pos = new Vector3(report.X, report.Y, report.Z);
        latest.TryGetValue(playerId, out var previous);
        if (previous != null && now - previous.AtMs < MinIntervalMs) return false;

        var stillSince = now;
        if (previous != null && previous.TerritoryId == report.TerritoryId && Vector3.Distance(previous.Position, pos) < StillThreshold)
        {
            stillSince = previous.StillSinceMs;
            var still = now - stillSince;
            if (still > LongestStillMs.GetValueOrDefault(playerId)) LongestStillMs[playerId] = still;
        }

        latest[playerId] = new PositionSample
        {
            TerritoryId = report.TerritoryId,
            WorldId = report.WorldId,
            Instance = report.Instance,
            Position = pos,
            AtMs = now,
            StillSinceMs = stillSince,
        };
        return true;
    }

    public PositionSample? GetFresh(string playerId, long now) =>
        latest.TryGetValue(playerId, out var s) && now - s.AtMs <= FreshForMs ? s : null;

    /// <summary>Distance in yalms when both samples are fresh and in the same territory, world and instance.</summary>
    public float? Distance(string a, string b, long now)
    {
        var pa = GetFresh(a, now);
        var pb = GetFresh(b, now);
        if (pa == null || pb == null) return null;
        if (pa.TerritoryId != pb.TerritoryId || pa.WorldId != pb.WorldId || pa.Instance != pb.Instance) return null;
        return Vector3.Distance(pa.Position, pb.Position);
    }

    public void Forget(string playerId)
    {
        latest.Remove(playerId);
        LongestStillMs.Remove(playerId);
    }

    public void Clear()
    {
        latest.Clear();
        LongestStillMs.Clear();
    }

    public int Count => latest.Count;
}

public static class ProximityBands
{
    public static ProximityBand For(float distance, HintRules h) =>
        distance <= h.VeryHotWithin ? ProximityBand.VeryHot
        : distance <= h.HotWithin ? ProximityBand.Hot
        : distance <= h.WarmWithin ? ProximityBand.Warm
        : distance <= h.ColdWithin ? ProximityBand.Cold
        : ProximityBand.Freezing;

    public static string Label(ProximityBand b) => b switch
    {
        ProximityBand.VeryHot => "Very Hot",
        _ => b.ToString(),
    };
}

/// <summary>Play-area checks. Used locally by the plugin (own position only) and by tests.</summary>
public static class Boundary
{
    public static bool IsInside(PlayArea area, uint territoryId, Vector3 pos)
    {
        if (area.TerritoryId != 0 && territoryId != area.TerritoryId && !area.ExtraTerritories.Contains(territoryId)) return false;
        if (area.MinY != 0 || area.MaxY != 0)
        {
            if (pos.Y < area.MinY || pos.Y > area.MaxY) return false;
        }
        // Shapes only apply in the main territory; extra territories (e.g. a house interior) count as inside.
        if (territoryId != area.TerritoryId && area.TerritoryId != 0) return true;
        return area.Shape switch
        {
            BoundaryShape.Circle => Vector2.Distance(new(pos.X, pos.Z), new(area.CenterX, area.CenterZ)) <= area.Radius,
            BoundaryShape.Rectangle => pos.X >= area.MinX && pos.X <= area.MaxX && pos.Z >= area.MinZ && pos.Z <= area.MaxZ,
            _ => true,
        };
    }

    public static bool IsAtCheckpoint(Checkpoint cp, uint territoryId, Vector3 pos) =>
        (cp.TerritoryId == 0 || cp.TerritoryId == territoryId) && Vector3.Distance(pos, new Vector3(cp.X, cp.Y, cp.Z)) <= cp.Radius;

    /// <summary>Coarse compass direction from the area centre, used for zone hints (never exact coordinates).</summary>
    public static string Sector(PlayArea area, Vector3 pos)
    {
        Vector2 centre = area.Shape == BoundaryShape.Rectangle
            ? new((area.MinX + area.MaxX) / 2, (area.MinZ + area.MaxZ) / 2)
            : new(area.CenterX, area.CenterZ);
        var d = new Vector2(pos.X, pos.Z) - centre;
        var size = area.Shape == BoundaryShape.Rectangle ? Math.Max(area.MaxX - area.MinX, area.MaxZ - area.MinZ) / 2 : area.Radius;
        if (d.Length() < size * 0.25f) return "near the middle of the play area";
        // FFXIV: -Z is north, +X is east.
        var angle = Math.Atan2(d.X, -d.Y) * 180 / Math.PI;
        if (angle < 0) angle += 360;
        string[] names = ["north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west"];
        var dir = names[(int)Math.Round(angle / 45) % 8];
        var ring = d.Length() > size * 0.66f ? "toward the edge" : "part way out";
        return $"in the {dir} of the play area, {ring}";
    }
}
