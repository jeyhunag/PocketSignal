using PocketSignal.Api.Models;
using PocketSignal.Api.Models.Forex;

namespace PocketSignal.Api.Services.Forex;

public static class TradingStrategies
{
    public static ForexTradeSignal Evaluate(string strategy, string symbol, string timeframe,
        IReadOnlyList<Candle> candles)
    {
        var name = strategy switch
        {
            "bahali" => "Bahalı həyat",
            "bulud" => "Bulud",
            _ => throw new ArgumentException("Naməlum strategiya", nameof(strategy))
        };
        var signal = new ForexTradeSignal
        {
            StrategyName = name, Symbol = symbol, Timeframe = timeframe,
            LastPrice = candles.LastOrDefault()?.Close ?? 0,
            Message = "Təsdiq gözlənilir"
        };
        if (candles.Count < (strategy == "bahali" ? 200 : 83))
            return signal;

        var first = candles[^2];
        var confirmation = candles[^1];
        var entry = confirmation.Close;
        var pip = symbol.ToUpperInvariant() switch
        {
            "XAU/USD" or "XAUUSD" or "GOLD" => 0.1m,
            var pair when pair.EndsWith("JPY") => 0.01m,
            _ => 0.0001m
        };
        // GOLD example: $1 beyond the wick. Scale other pairs to ten pips.
        var buffer = 10 * pip;
        foreach (var side in new[] { 1, -1 })
        {
            var trigger = side == 1 ? first.High + buffer : first.Low - buffer;
            if (side * (entry - trigger) < 0)
                continue;

            var stop = side == 1 ? first.Low : first.High;
            var risk = side * (entry - stop);
            if (risk <= 0 || stop <= 0)
                continue;

            decimal target;
            if (strategy == "bahali")
            {
                if (!TrendBreak(candles, side))
                    continue;
                var levels = new[] { 50, 100, 200 }.Select(period => Ema(candles, period));
                target = levels.Where(price => side * (price - entry) > 0)
                    .OrderBy(price => Math.Abs(price - entry)).FirstOrDefault(entry + side * risk);
                signal.Reasons.Add("Williams %R(14), trend xəttinin qırılması və ikinci şam təsdiqi");
            }
            else
            {
                var previous = Cloud(candles, candles.Count - 3);
                var current = Cloud(candles, candles.Count - 2);
                var outside = side == 1 ? candles[^3].Close < previous.Low : candles[^3].Close > previous.High;
                if (!outside || first.Close <= current.Low || first.Close >= current.High ||
                    side * (first.Close - first.Open) <= 0)
                    continue;
                target = side == 1 ? current.High : current.Low;
                if (side * (target - entry) <= 0)
                    continue;
                signal.Reasons.Add("Ichimoku (9,26,55) buluduna giriş və ikinci şam təsdiqi");
            }
            if (target <= 0)
                continue;

            signal.Direction = side == 1 ? "LONG" : "SHORT";
            signal.Bias = side == 1 ? "BUY" : "SELL";
            signal.EntryPrice = entry;
            signal.StopLoss = stop;
            signal.TakeProfit1 = target;
            signal.RiskPips = risk / pip;
            signal.RewardPips1 = Math.Abs(target - entry) / pip;
            signal.RiskReward1 = signal.RewardPips1 / signal.RiskPips;
            signal.Grade = "CONFIRMED";
            signal.Message = signal.BiasNote = signal.Reasons[0];
            signal.StrategyResults.Add(new ForexStrategyResult
            {
                StrategyName = name, Direction = signal.Direction, IsConfirmed = true,
                Reasons = signal.Reasons
            });
            break;
        }
        return signal;
    }

    private static bool TrendBreak(IReadOnlyList<Candle> bars, int side)
    {
        int index = bars.Count - 2;
        // Only use pivots confirmed by two bars before the breakout.
        decimal Edge(int i) => side == 1 ? bars[i].High : -bars[i].Low;
        int recent = -1, prior = -1;
        for (int i = index - 3; i >= index - 50; i--)
        {
            if (Edge(i) <= Edge(i - 1) || Edge(i) <= Edge(i - 2) ||
                Edge(i) <= Edge(i + 1) || Edge(i) <= Edge(i + 2))
                continue;
            if (recent < 0)
                recent = i;
            else
            {
                prior = i;
                break;
            }
        }
        if (prior < 0 || Edge(recent) >= Edge(prior))
            return false;
        var slope = (Edge(recent) - Edge(prior)) / (recent - prior);
        decimal Line(int i) => Edge(recent) + slope * (i - recent);
        for (int i = recent + 1; i < index; i++)
            if (side * bars[i].Close > Line(i))
                return false;
        if (side * bars[index].Open > Line(index) || side * bars[index].Close <= Line(index))
            return false;

        for (int i = index - 1; i >= index - 14; i--)
        {
            var range = Range(bars, i, 14);
            if (range.High == range.Low)
                continue;
            var williams = -100 * (range.High - bars[i].Close) / (range.High - range.Low);
            if (side == 1 ? williams <= -85 : williams >= -15)
                return true;
        }
        return false;
    }

    private static decimal Ema(IReadOnlyList<Candle> bars, int period)
    {
        int start = Math.Max(0, bars.Count - 300);
        var average = bars[start].Close;
        for (int i = start + 1; i < bars.Count; i++)
            average += (bars[i].Close - average) * 2 / (period + 1);
        return average;
    }

    private static (decimal Low, decimal High) Cloud(IReadOnlyList<Candle> bars, int index)
    {
        // The cloud displayed at this candle was calculated 26 periods earlier.
        decimal Mid(int period)
        {
            var range = Range(bars, index - 26, period);
            return (range.Low + range.High) / 2;
        }
        var a = (Mid(9) + Mid(26)) / 2;
        var b = Mid(55);
        return (Math.Min(a, b), Math.Max(a, b));
    }

    private static (decimal Low, decimal High) Range(IReadOnlyList<Candle> bars, int end, int length)
    {
        var low = bars[end].Low;
        var high = bars[end].High;
        for (int i = end - length + 1; i < end; i++)
        {
            low = Math.Min(low, bars[i].Low);
            high = Math.Max(high, bars[i].High);
        }
        return (low, high);
    }
}
