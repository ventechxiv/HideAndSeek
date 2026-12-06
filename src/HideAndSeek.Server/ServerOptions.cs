namespace HideAndSeek.Server;

public sealed class ServerOptions
{
    public const string Section = "HideAndSeek";

    /// <summary>Folder for the SQLite database. Relative paths are under the content root.</summary>
    public string DataDirectory { get; set; } = "data";
    /// <summary>Allows simulated players (Add bot). Never enable on a public server.</summary>
    public bool Simulation { get; set; }
    public int MaxRooms { get; set; } = 2000;
    /// <summary>Rooms with no connected player for this long are closed.</summary>
    public int EmptyRoomMinutes { get; set; } = 30;
    /// <summary>Rooms with no activity at all for this long are closed (room codes expire with them).</summary>
    public int IdleRoomMinutes { get; set; } = 120;
    /// <summary>How long match statistics are kept. 0 = forever.</summary>
    public int StatsRetentionDays { get; set; } = 365;
    public int CreateRoomsPerIpPer10Minutes { get; set; } = 6;
    public int JoinAttemptsPerIpPerMinute { get; set; } = 20;
    public int CommandsPerSecond { get; set; } = 10;
    public int CommandBurst { get; set; } = 30;
}
