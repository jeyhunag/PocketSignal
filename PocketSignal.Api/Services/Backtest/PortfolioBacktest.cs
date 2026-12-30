using PocketSignal.Api.Models;
using PocketSignal.Api.Services.Forex;
using PocketSignal.Api.Services.MarketData;

namespace PocketSignal.Api.Services.Backtest;

public sealed record PortfolioPosition(string Symbol, string Direction, int Score,
    DateTime EntryTimeUtc, decimal Entry, decimal StopLoss, decimal TakeProfit1,
    decimal Risk, decimal Margin)
{
    public decimal RewardRisk => (TakeProfit1 - Entry) / (Entry - StopLoss);
}

public sealed record PortfolioTrade(PortfolioPosition Position, DateTime ExitTimeUtc,
    decimal ExitPrice, string Outcome, decimal NetPnl, decimal Balance);

public sealed class PortfolioBacktestResult
{
    public DateTime FromUtc { get; init; }
    public DateTime ToUtc { get; init; }
    public decimal InitialBalance { get; init; }
    public decimal FinalBalance { get; internal set; }
    public decimal NetProfit => FinalBalance - InitialBalance;
    public decimal ReturnPercent => NetProfit * 100 / InitialBalance;
    public int TotalTrades => Trades.Count;
    public int Wins => Trades.Count(t => t.NetPnl > 0);
    public int Losses => Trades.Count(t => t.NetPnl < 0);
    public decimal WinRatePercent => TotalTrades == 0 ? 0 : Wins * 100m / TotalTrades;
    public decimal? ProfitFactor => Losses == 0 ? null :
        Trades.Sum(t => Math.Max(0m, t.NetPnl)) / Trades.Sum(t => Math.Max(0m, -t.NetPnl));
    public decimal MaxDrawdown { get; internal set; }
    public decimal MaxDrawdownPercent { get; internal set; }
    public int MaxConsecutiveLosses { get; internal set; }
    public decimal TotalCost { get; internal set; }
    public int SkippedMargin { get; internal set; }
    public List<PortfolioTrade> Trades { get; } = [];
    public PortfolioPosition? OpenTrade { get; internal set; }
}

public static class PortfolioBacktest
{
    public static PortfolioBacktestResult Run(Dictionary<string, List<Candle>> series,
        TimeSpan interval, int minimumScore, decimal cost, DateTime start, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(cost);
        var timeframe = Timeframe(interval);
        var guard = new PortfolioRiskGuard();
        var peak = guard.Balance;
        var streak = 0;
        var history = series.ToDictionary(p => p.Key,
            p => p.Value.OrderBy(b => b.Time).DistinctBy(b => b.Time).ToList(), StringComparer.Ordinal);
        var opens = history.SelectMany(p => p.Value.Select((bar, index) =>
            (Symbol: p.Key, Bar: bar, Index: index))).Where(x => x.Bar.Time >= start)
            .ToLookup(x => x.Bar.Time);
        var end = opens.Select(g => g.Key + interval).DefaultIfEmpty(start).Max();
        var times = opens.SelectMany(g => new[] { g.Key, g.Key + interval, g.Key.AddHours(4) })
            .Where(t => t <= end).Distinct().Order().ToArray();
        decimal lastClose = 0;
        var result = new PortfolioBacktestResult
        {
            FromUtc = times.FirstOrDefault(start), ToUtc = times.LastOrDefault(start),
            InitialBalance = peak, FinalBalance = peak
        };

        void Close(PortfolioPosition position, DateTime utc, decimal price, string outcome)
        {
            var pnl = position.Risk * (price - position.Entry) / (position.Entry - position.StopLoss) - cost;
            guard.RecordClose(utc, pnl);
            result.Trades.Add(new(position, utc, price, outcome, pnl, guard.Balance));
            result.OpenTrade = null;
            result.FinalBalance = guard.Balance;
            result.TotalCost += cost;
            peak = Math.Max(peak, guard.Balance);
            var drawdown = peak - guard.Balance;
            result.MaxDrawdown = Math.Max(result.MaxDrawdown, drawdown);
            result.MaxDrawdownPercent = Math.Max(result.MaxDrawdownPercent, drawdown * 100 / peak);
            streak = pnl < 0 ? streak + 1 : 0;
            result.MaxConsecutiveLosses = Math.Max(result.MaxConsecutiveLosses, streak);
        }

        foreach (var now in times)
        {
            token.ThrowIfCancellationRequested();
            // Only a completed bar of the held symbol may supply high, low or close.
            if (result.OpenTrade is { } held)
            {
                var closed = opens[now - interval].FirstOrDefault(x => x.Symbol == held.Symbol).Bar;
                if (closed != null && closed.Time >= held.EntryTimeUtc)
                {
                    lastClose = closed.Close;
                    var buy = held.Direction == "LONG";
                    if (buy ? closed.Low <= held.StopLoss : closed.High >= held.StopLoss)
                        Close(held, now, held.StopLoss, "SL");
                    else if (buy ? closed.High >= held.TakeProfit1 : closed.Low <= held.TakeProfit1)
                        Close(held, now, held.TakeProfit1, "TP1");
                    else if (now + interval > held.EntryTimeUtc.AddHours(4))
                        Close(held, now, closed.Close, "TIMEOUT");
                }
                // During a market closure mark the timeout at the last observable price.
                else if (now >= held.EntryTimeUtc.AddHours(4) && !opens[now].Any(x => x.Symbol == held.Symbol))
                    Close(held, now, lastClose, "TIMEOUT");
            }

            if (result.OpenTrade == null && guard.CanEnter(now) && guard.Balance >= PortfolioRiskGuard.MaxMargin &&
                cost <= guard.RiskAmount * 0.15m)
            {
                PortfolioPosition? best = null;
                foreach (var (symbol, bar, index) in opens[now].OrderBy(x => x.Symbol, StringComparer.Ordinal))
                {
                    var bars = history[symbol];
                    if (index < StrategyCandles.Count || bars[index - 1].Time + interval != now)
                        continue;
                    var window = StrategyCandles.Window(bars, index);
                    var signal = TradingStrategies.Evaluate("bahali", symbol, timeframe, window, minimumScore);
                    if (signal.Direction is not ("LONG" or "SHORT") || signal.StrategyResults.Count == 0)
                        continue;
                    var score = signal.StrategyResults[0].Score;
                    if (score < minimumScore || (best != null && score <= best.Score)) continue;
                    var entry = bar.Open;
                    var side = signal.Direction == "LONG" ? 1 : -1;
                    if (side * (entry - signal.StopLoss) <= 0 || side * (signal.TakeProfit1 - entry) <= 0)
                        continue;
                    if (guard.RequiredMargin(entry, signal.StopLoss) > PortfolioRiskGuard.MaxMargin)
                    {
                        result.SkippedMargin++;
                        continue;
                    }
                    best = new(symbol, signal.Direction, score, now, entry, signal.StopLoss,
                        signal.TakeProfit1, guard.RiskAmount, guard.RequiredMargin(entry, signal.StopLoss));
                }
                result.OpenTrade = best;
            }

            // At the opening timestamp only the open is observable, including after data gaps.
            if (result.OpenTrade is { } active)
            {
                var bar = opens[now].FirstOrDefault(x => x.Symbol == active.Symbol).Bar;
                if (bar == null) continue;
                var buy = active.Direction == "LONG";
                if (buy ? bar.Open <= active.StopLoss : bar.Open >= active.StopLoss)
                    Close(active, now, bar.Open, "SL");
                else if (buy ? bar.Open >= active.TakeProfit1 : bar.Open <= active.TakeProfit1)
                    Close(active, now, active.TakeProfit1, "TP1");
                else if (now + interval > active.EntryTimeUtc.AddHours(4))
                    Close(active, now, bar.Open, "TIMEOUT");
            }
        }
        return result;
    }

    internal static string Timeframe(TimeSpan interval) => interval.TotalMinutes switch
    {
        1 => "1min", 5 => "5min", 15 => "15min", 30 => "30min", 45 => "45min",
        60 => "1h", 120 => "2h", 240 => "4h",
        _ => throw new ArgumentOutOfRangeException(nameof(interval))
    };
}
