using PocketSignal.Api.Models;
using PocketSignal.Api.Models.Forex;

namespace PocketSignal.Api.Services.Forex;

public static class TradingStrategies
{
    public static ForexTradeSignal Evaluate(string strategy, string symbol, string timeframe,
        IReadOnlyList<Candle> candles, int minimumScore = 70)
    {
        var name = strategy switch
        {
            "bahali" => "Bahalı həyat v3",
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

        int? hourlySide = null;
        if (strategy == "bahali" && timeframe == "5min")
        {
            hourlySide = HourlyDirection(candles);
            if (hourlySide == null)
            {
                signal.Message = "H1 trendi üçün 10 tam saat gözlənilir";
                return signal;
            }
        }

        var first = candles[^2];
        var confirmation = candles[^1];
        var entry = confirmation.Close;
        var pip = symbol.ToUpperInvariant() switch
        {
            "XAU/USD" or "XAUUSD" or "GOLD" => 0.1m,
            var pair when pair.EndsWith("JPY") => 0.01m,
            _ => 0.0001m
        };
        foreach (var side in new[] { 1, -1 })
        {
            if (hourlySide is 1 or -1 && hourlySide != side)
                continue;

            var stop = side == 1 ? first.Low : first.High;
            var risk = side * (entry - stop);
            if (risk <= 0 || stop <= 0)
                continue;

            decimal target;
            if (strategy == "bahali")
            {
                var setup = FindSetup(candles, side);
                if (setup.Score < minimumScore || setup.Score == 0)
                    continue;
                risk = Math.Max(risk + setup.Atr * 0.15m, setup.Atr * 1.4m);
                stop = entry - side * risk;
                if (stop <= 0)
                    continue;
                target = entry + side * risk * 1.5m;
                signal.Reasons.Add($"{setup.Name} · {setup.Score}/100 · ATR(14) · 1.5R");
                if (hourlySide.HasValue)
                    signal.Reasons.Add(hourlySide switch
                    {
                        1 => "H1 BUY · 3 saatlıq filtr",
                        -1 => "H1 SELL · 3 saatlıq filtr",
                        _ => "H1 neytral"
                    });
                signal.StrategyResults.Add(new ForexStrategyResult
                {
                    StrategyName = name, Direction = side == 1 ? "LONG" : "SHORT",
                    Score = setup.Score, MaxScore = 100, IsConfirmed = true, Reasons = signal.Reasons
                });
            }
            else
            {
                var trigger = side == 1 ? first.High + 10 * pip : first.Low - 10 * pip;
                if (side * (entry - trigger) < 0)
                    continue;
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
            if (strategy == "bulud") signal.StrategyResults.Add(new ForexStrategyResult
            {
                StrategyName = name, Direction = signal.Direction, IsConfirmed = true,
                Reasons = signal.Reasons
            });
            break;
        }
        return signal;
    }

    // Anchor to UTC rather than worker startup. Only use whole H1 candles
    // known at the last 00:00, 03:00, ... checkpoint, including in replay.
    internal static int? HourlyDirection(IReadOnlyList<Candle> bars)
    {
        var decision = bars[^1].Time.AddMinutes(5);
        var checkpoint = decision.Date.AddHours(decision.Hour / 3 * 3);
        decimal latest = 0;
        int complete = 0;
        for (int i = bars.Count - 1; i >= 11; i--)
        {
            var end = bars[i].Time.AddMinutes(5);
            if (end > checkpoint || end.Minute != 0) continue;

            bool fullHour = true;
            for (int j = 1; j < 12; j++)
            {
                if (bars[i - j].Time == bars[i].Time.AddMinutes(-5 * j)) continue;
                fullHour = false;
                break;
            }
            if (!fullHour) continue;
            if (++complete == 1) latest = bars[i].Close;
            if (complete == 10) return Math.Sign(latest - bars[i].Close);
        }
        return null;
    }

    private static (string Name, int Score, decimal Atr) FindSetup(IReadOnlyList<Candle> bars, int side)
    {
        var first = bars[^2];
        var last = bars[^1];
        if (side * (last.Close - last.Open) <= 0)
            return default;
        decimal atr = 0;
        for (int i = bars.Count - 16; i < bars.Count - 2; i++)
            atr += Math.Max(bars[i].High, bars[i - 1].Close) - Math.Min(bars[i].Low, bars[i - 1].Close);
        atr /= 14;
        if (atr <= 0 || last.High - last.Low > 2.5m * atr)
            return default;

        // Reject bars that faded back into their range or gapped beyond the setup.
        var rejection = side == 1 ? last.High - last.Close : last.Close - last.Low;
        if (rejection > (last.High - last.Low) * 0.4m || Math.Abs(last.Open - first.Close) > atr)
            return default;

        var level = Range(bars, bars.Count - 3, 20);
        decimal boundary = side == 1 ? level.High : level.Low;
        decimal wick = side == 1 ? first.High : first.Low;
        decimal touch = side == 1 ? first.Low : first.High;
        bool confirmed = side * (last.Close - wick) >= atr * 0.05m;
        bool breakout = side * (first.Close - boundary) > 0 && confirmed;
        bool retest = side * (first.Close - boundary) > 0 &&
            Math.Abs((side == 1 ? last.Low : last.High) - boundary) <= atr * 0.25m &&
            side * (last.Close - boundary) > 0;
        var fast = Ema(bars, 50);
        bool pullback = confirmed && Math.Abs(touch - fast) <= atr * 0.6m &&
            side * (last.Close - fast) > 0;
        if (!breakout && !retest && !pullback)
            return default;

        var medium = Ema(bars, 100);
        var slow = Ema(bars, 200);
        // Avoid chasing a breakout far from its base in a single impulse.
        if (!pullback && side * (last.Close - boundary) > 1.8m * atr)
            return default;
        var score = 20;
        if (side * (fast - medium) > 0 && side * (medium - slow) > 0)
            score += 15;
        if (confirmed) score += 15;
        if (Math.Abs(last.Close - last.Open) >= 0.4m * atr) score += 10;
        if (retest || pullback) score += 10;

        // Compare completed hourly closes only. Use native bars for H1 and above.
        var closes = bars.GroupBy(b => b.Time.Ticks / TimeSpan.TicksPerHour)
            .SkipLast(1).TakeLast(10).Select(group => group.Last().Close).ToArray();
        bool trendAligned = closes.Length == 10 && side * (closes[^1] - closes[0]) > 0;
        if (!trendAligned && side * (fast - slow) <= 0)
            return default;
        if (trendAligned) score += 15;
        for (int i = bars.Count - 2; i >= bars.Count - 9; i--)
        {
            var range = Range(bars, i, 14);
            if (range.High == range.Low) continue;
            var wr = -100 * (range.High - bars[i].Close) / (range.High - range.Low);
            if (side == 1 ? wr <= -85 : wr >= -15)
            {
                score += 15;
                break;
            }
        }
        return (retest ? "Retest" : breakout ? "Breakout" : "Pullback", score, atr);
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
