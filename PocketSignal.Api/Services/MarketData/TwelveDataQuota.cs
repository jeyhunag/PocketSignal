using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PocketSignal.Api.Services.MarketData;

public sealed class TwelveDataQuota
{
    private const int DailyLimit = 800;
    private const int MinuteLimit = 8;
    private readonly object _gate = new();
    private readonly string _path;
    private readonly string[] _keys;
    private readonly string[] _ids;
    private readonly Dictionary<string, Usage> _usage;

    private sealed class Usage
    {
        public DateOnly Day { get; set; }
        public int Used { get; set; }
        public List<DateTimeOffset> Recent { get; set; } = [];
        public DateTimeOffset? BlockedUntil { get; set; }

        public void Refresh(DateTimeOffset now)
        {
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            if (Day != today)
            {
                Day = today;
                Used = 0;
            }

            // The rolling minute can span UTC midnight.
            Recent.RemoveAll(time => time <= now.AddMinutes(-1));
            if (BlockedUntil <= now) BlockedUntil = null;
        }
    }

    public TwelveDataQuota(IConfiguration configuration, IWebHostEnvironment environment)
    {
        var section = configuration.GetSection("TwelveData");
        _keys = Candidates(section)
            .Select(value => value?.Trim())
            .OfType<string>()
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Take(2)
            .ToArray();

        // Keep counters associated with the same credential if slots are reordered.
        _ids = _keys.Select(key => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))).ToArray();
        _path = Path.Combine(environment.ContentRootPath, "twelvedata-quota.json");
        try
        {
            _usage = JsonSerializer.Deserialize<Dictionary<string, Usage>>(File.ReadAllBytes(_path))
                ?? throw new InvalidDataException("Invalid TwelveData quota state.");
        }
        catch (FileNotFoundException)
        {
            _usage = new();
        }

        foreach (var id in _ids) _usage.TryAdd(id, new Usage());
    }

    private static IEnumerable<string?> Candidates(IConfigurationSection section)
    {
        yield return section["ApiKeys:0"];
        yield return section["ApiKeys:1"];
        var groups = section.GetChildren()
            .Where(group => group["ApiKey"] != null || group.GetSection("SymbolApiKeys").Exists())
            .ToArray();
        foreach (var group in groups) yield return group["ApiKey"];
        yield return section["ApiKey"];
        foreach (var scope in groups.Append(section))
            foreach (var entry in scope.GetSection("SymbolApiKeys").GetChildren())
                yield return entry.Value;
    }

    public int KeyCount => _keys.Length;

    public object Status()
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            var keys = _ids.Select((id, index) =>
            {
                var usage = _usage[id];
                usage.Refresh(now);
                return new
                {
                    index,
                    dailyUsed = usage.Used,
                    dailyRemaining = DailyLimit - usage.Used,
                    minuteUsed = usage.Recent.Count,
                    minuteRemaining = MinuteLimit - usage.Recent.Count,
                    blockedUntilUtc = usage.BlockedUntil
                };
            }).ToArray();
            return new
            {
                keyCount = KeyCount, dailyLimit = DailyLimit, minuteLimit = MinuteLimit,
                resetsAtUtc = now.UtcDateTime.Date.AddDays(1), keys
            };
        }
    }

    internal int Reserve(int exclude)
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            var selected = -1;
            Usage? best = null;
            for (var i = 0; i < KeyCount; i++)
            {
                if (i == exclude) continue;
                var usage = _usage[_ids[i]];
                usage.Refresh(now);
                if (usage.Used >= DailyLimit || usage.Recent.Count >= MinuteLimit ||
                    usage.BlockedUntil != null) continue;

                if (best == null || usage.Used < best.Used ||
                    (usage.Used == best.Used && usage.Recent.Count < best.Recent.Count))
                {
                    best = usage;
                    selected = i;
                }
            }

            if (best == null) return -1;
            best.Used++;
            best.Recent.Add(now);
            Save(); // Charge before dispatch, including failed or interrupted requests.
            return selected;
        }
    }

    internal void Authorize(HttpRequestMessage request, int index)
    {
        request.Headers.Authorization = new("apikey", _keys[index]);
    }

    internal void Throttle(int index, DateTimeOffset? retryAt, bool daily)
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            var usage = _usage[_ids[index]];
            var until = retryAt is { } retry && retry > now ? retry : now.AddMinutes(1);
            var midnight = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1));
            if (daily && until < midnight) until = midnight;
            if (usage.BlockedUntil == null || usage.BlockedUntil < until)
                usage.BlockedUntil = until;
            Save();
        }
    }

    private void Save()
    {
        var temp = _path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(_usage));
        File.Move(temp, _path, overwrite: true);
    }
}
