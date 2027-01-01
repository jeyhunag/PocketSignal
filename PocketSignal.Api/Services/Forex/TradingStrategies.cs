using PocketSignal.Api.Models;
using PocketSignal.Api.Models.Forex;

namespace PocketSignal.Api.Services.Forex;

public static class TradingStrategies
{
    public static ForexTradeSignal Evaluate(string strategy, string symbol, string timeframe,
        IReadOnlyList<Candle> candles, Candle? current, bool live = false)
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
        foreach (var side in new[] { 1, -1 })
        {
            decimal stop, risk, target;
            if (strategy == "bahali")
            {
                if (current == null || !TryBahali(candles, current, live, side, pip == 0.1m ? 1m : 0m,
                        out entry, out risk, out target, out var withTrend))
                    continue;
                stop = entry - side * risk;
                if (stop <= 0) continue;
                var level = withTrend ? (side == 1 ? "əvvəlki təpənin Low" : "əvvəlki dibin High") : "EMA50";
                signal.Reasons.Add($"Williams %R(14) · trend xəttinin qırılması · fitil təsdiqi · SL 2 ATR(14) · TP {level}");
            }
            else
            {
                stop = side == 1 ? first.Low : first.High;
                risk = side * (entry - stop);
                if (risk <= 0 || stop <= 0) continue;
                var trigger = side == 1 ? first.High + 10 * pip : first.Low - 10 * pip;
                if (side * (entry - trigger) < 0)
                    continue;
                var previous = Cloud(candles, candles.Count - 3);
                var cloudNow = Cloud(candles, candles.Count - 2);
                var outside = side == 1 ? candles[^3].Close < previous.Low : candles[^3].Close > previous.High;
                if (!outside || first.Close <= cloudNow.Low || first.Close >= cloudNow.High ||
                    side * (first.Close - first.Open) <= 0)
                    continue;
                target = side == 1 ? cloudNow.High : cloudNow.Low;
                if (side * (target - entry) <= 0)
                    continue;
                signal.Reasons.Add("Ichimoku (9,26,55) buluduna giriş və ikinci şam təsdiqi");
            }
            if (target <= 0)
                continue;

            signal.Direction = side == 1 ? "LONG" : "SHORT";
            signal.Bias = side == 1 ? "BUY" : "SELL";
            signal.EntryPrice = entry;
            if (strategy == "bahali") signal.LastPrice = entry;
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

    // Only the trigger may use the forming bar. Indicators use completed bars.
    private static bool TryBahali(IReadOnlyList<Candle> bars, Candle current, bool live,
        int side, decimal buffer, out decimal entry, out decimal risk, out decimal target, out bool withTrend)
    {
        entry = risk = target = 0;
        withTrend = false;
        if (BahaliTrigger(bars, current, live, side, buffer) is not { } trigger)
            return false;
        var (wick, recent) = trigger;
        // Stop order fills at the trigger or at a worse opening gap.
        entry = live ? current.Close : side * Math.Max(side * current.Open, wick + buffer);
        var ema = Ema(bars, 50);
        withTrend = side * (bars[^1].Close - ema) >= 0;
        target = !withTrend ? ema : side == 1 ? bars[recent].Low : bars[recent].High;
        if (side * (target - entry) <= 0) return false;
        decimal sum = 0;
        for (int j = bars.Count - 14; j < bars.Count; j++)
            sum += Math.Max(bars[j].High, bars[j-1].Close) - Math.Min(bars[j].Low, bars[j-1].Close);
        risk = 2 * (sum / 14);
        return risk > 0;
    }

    public static string BinaryDirection(string symbol, IReadOnlyList<Candle> bars, Candle confirmation)
    {
        if (bars.Count < 200) return "WAIT";
        var buffer = symbol.ToUpperInvariant() is "XAU/USD" or "XAUUSD" or "GOLD" ? 1m : 0m;
        if (BahaliTrigger(bars, confirmation, false, 1, buffer) != null) return "LONG";
        if (BahaliTrigger(bars, confirmation, false, -1, buffer) != null) return "SHORT";
        return "WAIT";
    }

    private static (decimal Wick, int Recent)? BahaliTrigger(IReadOnlyList<Candle> bars,
        Candle current, bool live, int side, decimal buffer)
    {
        decimal Edge(int i) => side == 1 ? bars[i].High : -bars[i].Low;
        bool Crossed(decimal price, decimal wick) =>
            buffer == 0 ? price > wick : price >= wick + buffer;
        var observed = live ? side * current.Close : side == 1 ? current.High : -current.Low;
        decimal? intervening = null;
        for (int i = bars.Count - 1; i >= 14; i--)
        {
            var b = bars[i];
            var wick = Edge(i);
            var alreadyTriggered = intervening.HasValue && Crossed(intervening.Value, wick);
            intervening = Math.Max(intervening ?? wick, wick);
            if (alreadyTriggered || !Crossed(observed, wick)) continue;
            var body = side * (b.Close - b.Open);
            if (body <= 0 || body * 2 < b.High - b.Low) continue;

            // Two confirmed swing points define descending resistance or ascending support.
            int recent = -1, prior = -1;
            for (int j = i - 3; j >= 2; j--)
            {
                if (Edge(j) <= Edge(j-1) || Edge(j) <= Edge(j-2) ||
                    Edge(j) <= Edge(j+1) || Edge(j) <= Edge(j+2)) continue;
                if (recent < 0) recent = j;
                else { prior = j; break; }
            }
            if (prior < 0 || Edge(recent) >= Edge(prior)) continue;
            var slope = (Edge(recent) - Edge(prior)) / (recent - prior);
            decimal Line(int j) => Edge(recent) + slope * (j - recent);
            if (side * b.Open > Line(i) || side * b.Close <= Line(i)) continue;
            bool broken = false;
            for (int j = prior + 1; j < i; j++)
                if (side * bars[j].Close > Line(j)) { broken = true; break; }
            if (broken || !WilliamsTurn(bars, side, Math.Max(14, prior), i)) continue;

            return (wick, recent);
        }
        return null;
    }

    private static bool WilliamsTurn(IReadOnlyList<Candle> bars, int side, int start, int end)
    {
        decimal? previous = null;
        for (int i = start - 1; i <= end; i++)
        {
            var (low, high) = Range(bars, i, 14);
            if (high == low) { previous = null; continue; }
            var wr = -100 * (high - bars[i].Close) / (high - low);
            if (side == 1 ? previous <= -85 && wr > -85 : previous >= -15 && wr < -15)
                return true;
            previous = wr;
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
