using System.Security.Cryptography;
using System.Text;
using HideAndSeek.Protocol;

namespace HideAndSeek.Core.Engine;

public interface IClock
{
    long NowMs { get; }
}

public sealed class SystemClock : IClock
{
    public long NowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

/// <summary>Test clock: time moves only when told to.</summary>
public sealed class ManualClock(long startMs = 1_700_000_000_000) : IClock
{
    public long NowMs { get; private set; } = startMs;
    public void Advance(TimeSpan by) => NowMs += (long)by.TotalMilliseconds;
    public void AdvanceSeconds(double s) => NowMs += (long)(s * 1000);
}

public interface IRandomSource
{
    int Next(int maxExclusive);
    int Next(int minInclusive, int maxInclusive);
    double NextDouble();
}

public sealed class SeededRandom(int seed) : IRandomSource
{
    private readonly Random random = new(seed);
    public int Next(int maxExclusive) => random.Next(maxExclusive);
    public int Next(int minInclusive, int maxInclusive) => random.Next(minInclusive, maxInclusive + 1);
    public double NextDouble() => random.NextDouble();
}

public sealed class CryptoRandom : IRandomSource
{
    public int Next(int maxExclusive) => RandomNumberGenerator.GetInt32(maxExclusive);
    public int Next(int minInclusive, int maxInclusive) => RandomNumberGenerator.GetInt32(minInclusive, maxInclusive + 1);
    public double NextDouble() => RandomNumberGenerator.GetInt32(int.MaxValue) / (double)int.MaxValue;
}

public static class RandomExtensions
{
    public static T Pick<T>(this IRandomSource rng, IReadOnlyList<T> items) => items[rng.Next(items.Count)];

    public static List<T> Shuffle<T>(this IRandomSource rng, IEnumerable<T> items)
    {
        var list = items.ToList();
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list;
    }
}

public enum Audience
{
    Everyone,
    Player,
    Seekers,
    Hiders,
    Host,
}

public sealed record OutgoingNotice(Audience Audience, string PlayerId, Notice Notice);

public sealed class EngineResult
{
    public bool Ok { get; init; }
    public string Error { get; init; } = "";
    public static readonly EngineResult Success = new() { Ok = true };
    public static EngineResult Fail(string error) => new() { Ok = false, Error = error };
    public CommandResult ToCommandResult() => Ok ? CommandResult.Success : CommandResult.Fail(Error);
}

public static class Ids
{
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ2345678"; // 31 characters, no 0/O/1/I

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    /// <summary>HS- plus 6 characters from a 31-letter alphabet without 0/O/1/I.</summary>
    public static string NewRoomCode(IRandomSource rng)
    {
        Span<char> chars = stackalloc char[6];
        for (var i = 0; i < chars.Length; i++) chars[i] = CodeAlphabet[rng.Next(CodeAlphabet.Length)];
        return "HS-" + new string(chars);
    }

    public static string NormalizeRoomCode(string input)
    {
        var s = new string(input.Trim().ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
        if (s.StartsWith("HS", StringComparison.Ordinal)) s = s[2..];
        return "HS-" + s;
    }

    public static string NewSecret()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static string Sha256(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>The hash both sides compute for a character. Lower-cased name + home world row id.</summary>
    public static string IdentityHash(string salt, string characterName, uint homeWorldId) =>
        Sha256(salt + "|" + characterName.Trim().ToLowerInvariant() + "@" + homeWorldId);
}

public static class TextRules
{
    /// <summary>Strips control and formatting characters and trims to length.</summary>
    public static string Clean(string? input, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        var sb = new StringBuilder(Math.Min(input.Length, maxLength));
        foreach (var c in input)
        {
            if (char.IsControl(c)) continue;
            var cat = char.GetUnicodeCategory(c);
            if (cat is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.PrivateUse) continue;
            sb.Append(c);
            if (sb.Length >= maxLength) break;
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static string? ValidateName(string? input, out string cleaned)
    {
        cleaned = Clean(input, ProtocolInfo.MaxNameLength);
        if (cleaned.Length < 2) return "Display names need at least 2 characters.";
        return null;
    }
}
