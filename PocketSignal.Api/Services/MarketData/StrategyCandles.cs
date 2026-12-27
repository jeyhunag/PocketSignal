using System.Globalization;
using PocketSignal.Api.Models;
using PocketSignal.Api.Models.Common;
namespace PocketSignal.Api.Services.MarketData;

public static class StrategyCandles
{
    public const int Count = 300;

    // endExclusive is the first bar unavailable to the strategy.
    public static IReadOnlyList<Candle> Window(IReadOnlyList<Candle> candles, int endExclusive)
    {
        var window = new Candle[Count];
        for (var i = 0; i < Count; i++)
            window[i] = candles[endExclusive - Count + i];
        return window;
    }

    public static List<Candle> ClosedCandles(IEnumerable<CandleDto> rows, string symbol,
        TimeSpan interval, DateTime cutoffUtc)
    {
        var latestOpen = cutoffUtc - interval;
        var candles = new SortedDictionary<DateTime, Candle>();
        foreach (var row in rows)
        {
            if (!DateTime.TryParseExact(row.DateTime,
                    new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd" },
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var time) || time > latestOpen)
                continue;

            candles.TryAdd(time, new Candle
            {
                Symbol = symbol, Time = time, Open = row.Open, High = row.High,
                Low = row.Low, Close = row.Close
            });
        }
        return candles.Values.ToList();
    }
}
