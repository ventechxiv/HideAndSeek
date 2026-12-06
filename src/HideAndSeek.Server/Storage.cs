using System.Text.Json;
using HideAndSeek.Core.Model;
using HideAndSeek.Core.Rules;
using HideAndSeek.Protocol;
using Microsoft.Data.Sqlite;

namespace HideAndSeek.Server;

/// <summary>SQLite: room snapshots (restart recovery) and opt-in statistics.</summary>
public sealed class Database
{
    private readonly string connectionString;

    public Database(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
        using var c = Open();
        Exec(c, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS schema_version (version INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS rooms (code TEXT PRIMARY KEY, json TEXT NOT NULL, updated_ms INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS profiles (
                profile_hash TEXT PRIMARY KEY, name TEXT NOT NULL, public_board INTEGER NOT NULL DEFAULT 0, updated_ms INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS results (
                id INTEGER PRIMARY KEY AUTOINCREMENT, profile_hash TEXT NOT NULL, ended_ms INTEGER NOT NULL, room_code TEXT NOT NULL,
                mode INTEGER NOT NULL, ruleset INTEGER NOT NULL, preset TEXT NOT NULL, round INTEGER NOT NULL, start_role INTEGER NOT NULL,
                won INTEGER NOT NULL, points INTEGER NOT NULL, catches INTEGER NOT NULL, survival_ms INTEGER NOT NULL,
                fastest_catch_ms INTEGER NOT NULL, challenges INTEGER NOT NULL, awards TEXT NOT NULL, winner TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_results_profile ON results(profile_hash, ended_ms);
            CREATE TABLE IF NOT EXISTS tournament_wins (profile_hash TEXT NOT NULL, ended_ms INTEGER NOT NULL, room_code TEXT NOT NULL);
            """);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM schema_version";
        if ((long)cmd.ExecuteScalar()! == 0) Exec(c, "INSERT INTO schema_version VALUES (1)");
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(connectionString);
        c.Open();
        return c;
    }

    public static void Exec(SqliteConnection c, string sql, params (string, object)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v);
        cmd.ExecuteNonQuery();
    }
}

public sealed class RoomStore(Database db)
{
    private static readonly JsonSerializerOptions Json = new();

    public void Save(Room room)
    {
        using var c = db.Open();
        Database.Exec(c, "INSERT INTO rooms(code, json, updated_ms) VALUES ($c, $j, $u) ON CONFLICT(code) DO UPDATE SET json=$j, updated_ms=$u",
            ("$c", room.Code), ("$j", JsonSerializer.Serialize(room, Json)), ("$u", room.LastActivityMs));
    }

    public void Delete(string code)
    {
        using var c = db.Open();
        Database.Exec(c, "DELETE FROM rooms WHERE code=$c", ("$c", code));
    }

    public List<Room> LoadAll(long newerThanMs)
    {
        var rooms = new List<Room>();
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM rooms WHERE updated_ms >= $t";
        cmd.Parameters.AddWithValue("$t", newerThanMs);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            try
            {
                var room = JsonSerializer.Deserialize<Room>(r.GetString(0), Json);
                if (room != null) rooms.Add(room);
            }
            catch (JsonException)
            {
                // A snapshot from an incompatible version is skipped rather than crashing startup.
            }
        }
        Database.Exec(c, "DELETE FROM rooms WHERE updated_ms < $t", ("$t", newerThanMs));
        return rooms;
    }
}

/// <summary>Opt-in statistics keyed by a hash of the player's secret profile key. No game identifiers are stored.</summary>
public sealed class StatsStore(Database db)
{
    public void RecordRound(Room room, RoundSummaryView summary, long nowMs)
    {
        var ruleset = Presets.Classify(room.Settings);
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        foreach (var result in summary.Results)
        {
            var p = room.Find(result.PlayerId);
            if (p == null || !p.StatsConsent || p.IsBot || string.IsNullOrEmpty(p.ProfileHash)) continue;
            Database.Exec(c, """
                INSERT INTO profiles(profile_hash, name, public_board, updated_ms) VALUES ($h, $n, $p, $u)
                ON CONFLICT(profile_hash) DO UPDATE SET name=$n, public_board=$p, updated_ms=$u
                """, ("$h", p.ProfileHash), ("$n", p.Name), ("$p", p.PublicLeaderboard ? 1 : 0), ("$u", nowMs));
            var awards = string.Join(", ", summary.Awards.Where(a => a.PlayerId == p.Id).Select(a => a.Name));
            Database.Exec(c, """
                INSERT INTO results(profile_hash, ended_ms, room_code, mode, ruleset, preset, round, start_role, won, points, catches,
                    survival_ms, fastest_catch_ms, challenges, awards, winner)
                VALUES ($h, $e, $r, $m, $rs, $pr, $rd, $sr, $w, $pt, $c, $s, $f, $ch, $a, $wn)
                """,
                ("$h", p.ProfileHash), ("$e", nowMs), ("$r", room.Code), ("$m", (int)summary.Mode), ("$rs", (int)ruleset),
                ("$pr", room.Settings.PresetName), ("$rd", summary.Round), ("$sr", (int)result.StartRole), ("$w", result.Won ? 1 : 0),
                ("$pt", result.Points), ("$c", result.Catches), ("$s", result.SurvivalMs), ("$f", result.FastestCatchMs),
                ("$ch", result.ChallengesCompleted), ("$a", awards), ("$wn", summary.Winner));
        }
        tx.Commit();
    }

    public void RecordTournamentWin(Room room, long nowMs)
    {
        var p = room.Find(room.ChampionId);
        if (p == null || !p.StatsConsent || p.IsBot || room.Settings.Timing.Rounds < 2) return;
        using var c = db.Open();
        Database.Exec(c, "INSERT INTO tournament_wins(profile_hash, ended_ms, room_code) VALUES ($h, $e, $r)",
            ("$h", p.ProfileHash), ("$e", nowMs), ("$r", room.Code));
    }

    private sealed record Row(string Hash, long Ended, GameModeId Mode, RulesetClass Ruleset, PlayerRole Role, bool Won, int Points,
        int Catches, long Survival, long Fastest, int Challenges, string Awards, string RoomCode, string Preset, int Round, string Winner);

    private List<Row> Rows(SqliteConnection c, string where, params (string, object)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            SELECT profile_hash, ended_ms, mode, ruleset, start_role, won, points, catches, survival_ms, fastest_catch_ms, challenges,
                   awards, room_code, preset, round, winner
            FROM results WHERE {where} ORDER BY ended_ms
            """;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v);
        using var r = cmd.ExecuteReader();
        var rows = new List<Row>();
        while (r.Read())
        {
            rows.Add(new Row(r.GetString(0), r.GetInt64(1), (GameModeId)r.GetInt32(2), (RulesetClass)r.GetInt32(3), (PlayerRole)r.GetInt32(4),
                r.GetInt32(5) == 1, r.GetInt32(6), r.GetInt32(7), r.GetInt64(8), r.GetInt64(9), r.GetInt32(10), r.GetString(11),
                r.GetString(12), r.GetString(13), r.GetInt32(14), r.GetString(15)));
        }
        return rows;
    }

    public List<LeaderboardEntry> Leaderboard(LeaderboardQuery q, string? profileHash, int limit = 50)
    {
        using var c = db.Open();
        var filters = new List<string>();
        var args = new List<(string, object)>();
        if (q.Scope == LeaderboardScope.Personal)
        {
            if (string.IsNullOrEmpty(profileHash)) return [];
            filters.Add("profile_hash = $h");
            args.Add(("$h", profileHash));
        }
        else filters.Add("profile_hash IN (SELECT profile_hash FROM profiles WHERE public_board = 1)");
        if (q.Mode is { } mode) { filters.Add("mode = $m"); args.Add(("$m", (int)mode)); }
        if (q.Ruleset is { } rs) { filters.Add("ruleset = $rs"); args.Add(("$rs", (int)rs)); }
        var rows = Rows(c, string.Join(" AND ", filters), args.ToArray());

        var names = new Dictionary<string, string>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT profile_hash, name FROM profiles";
            using var r = cmd.ExecuteReader();
            while (r.Read()) names[r.GetString(0)] = r.GetString(1);
        }
        var tournamentWins = new Dictionary<string, int>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT profile_hash, COUNT(*) FROM tournament_wins GROUP BY profile_hash";
            using var r = cmd.ExecuteReader();
            while (r.Read()) tournamentWins[r.GetString(0)] = r.GetInt32(1);
        }

        var entries = rows.GroupBy(r => r.Hash).Select(g =>
        {
            var list = g.ToList();
            var hiderRounds = list.Where(x => x.Role == PlayerRole.Hider).ToList();
            int streak = 0, longest = 0;
            foreach (var x in list)
            {
                streak = x.Won ? streak + 1 : 0;
                longest = Math.Max(longest, streak);
            }
            return new LeaderboardEntry
            {
                Name = names.GetValueOrDefault(g.Key, "?"),
                Games = list.Count,
                Wins = list.Count(x => x.Won),
                SeekerWins = list.Count(x => x.Won && x.Role == PlayerRole.Seeker),
                HiderWins = list.Count(x => x.Won && x.Role == PlayerRole.Hider),
                Catches = list.Sum(x => x.Catches),
                LongestSurvivalMs = hiderRounds.Count == 0 ? 0 : hiderRounds.Max(x => x.Survival),
                AverageSurvivalMs = hiderRounds.Count == 0 ? 0 : (long)hiderRounds.Average(x => x.Survival),
                FastestCatchMs = list.Where(x => x.Fastest > 0).Select(x => x.Fastest).DefaultIfEmpty(0).Min(),
                ChaosCompleted = list.Sum(x => x.Challenges),
                CurrentStreak = streak,
                LongestStreak = longest,
                TournamentWins = tournamentWins.GetValueOrDefault(g.Key),
                Awards = list.Sum(x => x.Awards.Length == 0 ? 0 : x.Awards.Split(", ").Length),
                Points = list.Sum(x => x.Points),
            };
        }).OrderByDescending(e => e.Wins).ThenByDescending(e => e.Points).Take(limit).ToList();
        for (var i = 0; i < entries.Count; i++) entries[i].Rank = i + 1;
        return entries;
    }

    public List<MatchHistoryEntry> History(string profileHash, int limit = 100)
    {
        using var c = db.Open();
        return Rows(c, "profile_hash = $h", ("$h", profileHash)).AsEnumerable().Reverse().Take(limit).Select(r => new MatchHistoryEntry
        {
            EndedAtMs = r.Ended,
            RoomCode = r.RoomCode,
            Mode = r.Mode,
            Ruleset = r.Ruleset,
            PresetName = r.Preset,
            Round = r.Round,
            Winner = r.Winner,
            YouWon = r.Won,
            YourRole = r.Role,
            YourPoints = r.Points,
            Awards = r.Awards,
        }).ToList();
    }

    public string Export(string profileHash)
    {
        using var c = db.Open();
        var history = History(profileHash, int.MaxValue);
        string? name = null;
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM profiles WHERE profile_hash=$h";
            cmd.Parameters.AddWithValue("$h", profileHash);
            name = cmd.ExecuteScalar() as string;
        }
        return JsonSerializer.Serialize(new { exportedAt = DateTimeOffset.UtcNow, name, rounds = history }, new JsonSerializerOptions { WriteIndented = true });
    }

    public int Delete(string profileHash)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM results WHERE profile_hash=$h; DELETE FROM tournament_wins WHERE profile_hash=$h; DELETE FROM profiles WHERE profile_hash=$h;";
        cmd.Parameters.AddWithValue("$h", profileHash);
        return cmd.ExecuteNonQuery();
    }

    public void Prune(long olderThanMs)
    {
        using var c = db.Open();
        Database.Exec(c, "DELETE FROM results WHERE ended_ms < $t; DELETE FROM tournament_wins WHERE ended_ms < $t;", ("$t", olderThanMs));
    }
}
