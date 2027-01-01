using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using PocketSignal.Api.Models.Common;

namespace PocketSignal.Api.Services.MarketData;

public class TwelveDataMarketDataService(
    HttpClient httpClient, TwelveDataQuota quota, IMemoryCache cache) : IMarketDataService
{
    // Typed clients are transient. Publish one shared task per symbol, interval and UTC bar.
    private static readonly object CacheGate = new();
    private sealed record Entry(int Size, Lazy<Task<TwelveDataResponse?>> Fetch);

    public async Task<TwelveDataResponse?> GetCandlesAsync(
        string symbol,
        string interval,
        int outputSize,
        CancellationToken cancellationToken = default, bool intrabar = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputSize);
        var normalized = symbol.Replace("/", "_").Replace("-", "_").Replace(" ", "").ToUpperInvariant();
        interval = interval.Trim().ToLowerInvariant();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Entry entry;
            lock (CacheGate)
            {
                var now = DateTimeOffset.UtcNow;
                var end = BarEnd(now, intrabar ? "1min" : interval);
                var key = (typeof(Entry), MarketDataApiGroupContext.Group, normalized, interval, end);
                if (!cache.TryGetValue(key, out Entry? current) || current == null ||
                    NeedsRefresh(current, outputSize))
                {
                    current = new Entry(outputSize, new(() => FetchAsync(symbol, interval, outputSize)));
                    cache.Set(key, current, end);
                }
                entry = current;
            }

            // A cancelled waiter must not interrupt other users of this fetch.
            var data = await entry.Fetch.Value.WaitAsync(cancellationToken);
            if (data?.Status != "ok" || data.Values is not { Count: > 0 } rows) return data;
            if (entry.Size < outputSize && rows.Count < outputSize) continue;

            // Twelve Data returns newest first. Give each caller its own list.
            return new TwelveDataResponse
            {
                Status = data.Status, Meta = data.Meta, Code = data.Code,
                Values = rows.GetRange(0, Math.Min(rows.Count, outputSize))
            };
        }
    }

    private static bool NeedsRefresh(Entry entry, int size)
    {
        if (!entry.Fetch.IsValueCreated) return false;
        var task = entry.Fetch.Value;
        if (!task.IsCompleted) return false;
        return !task.IsCompletedSuccessfully ||
            task.Result is not { Status: "ok", Values.Count: > 0 } data ||
            (entry.Size < size && data.Values.Count < size);
    }

    private async Task<TwelveDataResponse?> FetchAsync(string symbol, string interval, int size)
    {
        if (quota.KeyCount == 0)
            throw new InvalidOperationException("No TwelveData API key configured.");

        var url = $"time_series?symbol={Uri.EscapeDataString(symbol)}&interval={Uri.EscapeDataString(interval)}" +
                  $"&outputsize={size}&timezone=UTC&order=desc";
        var previous = -1;
        for (var attempt = 0; attempt < quota.KeyCount; attempt++)
        {
            var index = quota.Reserve(previous);
            if (index < 0) break;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            quota.Authorize(request, index);
            using var response = await httpClient.SendAsync(request);
            var throttled = response.StatusCode == HttpStatusCode.TooManyRequests;
            if (!throttled) response.EnsureSuccessStatusCode();

            TwelveDataResponse? data;
            try
            {
                data = await response.Content.ReadFromJsonAsync<TwelveDataResponse>();
            }
            catch (Exception ex) when (throttled && ex is JsonException or NotSupportedException)
            {
                data = null; // A proxy may send an empty or non-JSON 429.
            }

            if (!throttled && data?.Code != 429)
            {
                if (data?.Status == "error") data.Message = "TwelveData request failed.";
                return data;
            }

            var retry = response.Headers.RetryAfter;
            var daily = data?.Message?.Contains("daily", StringComparison.OrdinalIgnoreCase) == true ||
                        data?.Message?.Contains("per day", StringComparison.OrdinalIgnoreCase) == true;
            quota.Throttle(index, retry?.Date ?? (DateTimeOffset.UtcNow + retry?.Delta), daily);
            previous = index;
        }

        return new TwelveDataResponse
        {
            Status = "error", Code = 429, Message = "TwelveData quota unavailable. Please retry later."
        };
    }

    private static DateTimeOffset BarEnd(DateTimeOffset now, string interval)
    {
        var minutes = interval switch
        {
            "5min" => 5, "15min" => 15, "30min" => 30, "45min" => 45,
            "1h" => 60, "2h" => 120, "4h" => 240, "8h" => 480, "1day" => 1440,
            _ => 1
        };
        var ticks = TimeSpan.FromMinutes(minutes).Ticks;
        return now.AddTicks(ticks - now.Ticks % ticks);
    }
}
