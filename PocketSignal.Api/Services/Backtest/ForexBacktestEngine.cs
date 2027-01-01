using PocketSignal.Api.Services.MarketData;
using PocketSignal.Api.Models;
using PocketSignal.Api.Models.Common;
using PocketSignal.Api.Services.Forex;

namespace PocketSignal.Api.Services.Backtest;

public static class ForexBacktestEngine
{
    public static List<Candle> ClosedCandles(IEnumerable<CandleDto> rows, string symbol,
        TimeSpan interval, DateTime cutoffUtc) =>
        StrategyCandles.ClosedCandles(rows, symbol, interval, cutoffUtc);

    public static BacktestReport Run(string strategy, string symbol, string timeframe,
        IReadOnlyList<Candle> candles, TimeSpan interval, CancellationToken cancellationToken)
    {
        var report = new BacktestReport
        {
            Symbol = symbol, FromUtc = candles[0].Time, ToUtc = candles[^1].Time + interval,
            MaxHoldMinutes = Math.Max(240, (int)interval.TotalMinutes)
        };
        BacktestTrade? position = null;
        for (int i = StrategyCandles.Count; i < candles.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bar = candles[i];
            if (position == null)
            {
                var closed = StrategyCandles.Window(candles, i);
                var signal = TradingStrategies.Evaluate(strategy, symbol, timeframe, closed, bar);
                if (signal.Direction is not ("LONG" or "SHORT"))
                    continue;

                // The signal is known only after the previous close. Reprice risk at the fill.
                var side = signal.Direction == "LONG" ? 1 : -1;
                var fill = strategy == "bahali" ? signal.EntryPrice : bar.Open;
                var risk = side * (fill - signal.StopLoss);
                var reward = side * (signal.TakeProfit1 - fill);
                if (signal.StopLoss <= 0 || signal.TakeProfit1 <= 0 || risk <= 0 || reward <= 0)
                {
                    report.SkippedEntries++;
                    continue;
                }

                position = new BacktestTrade
                {
                    Direction = signal.Direction, EntryTimeUtc = bar.Time, Entry = fill,
                    StopLoss = signal.StopLoss, TakeProfit1 = signal.TakeProfit1,
                    TakeProfit2 = signal.TakeProfit2, Confidence = signal.Confidence,
                    Grade = signal.Grade, RiskReward1 = reward / risk
                };
            }

            if (TryExit(position, bar, interval, report.MaxHoldMinutes))
            {
                report.Trades.Add(position);
                position = null;
            }
        }
        report.OpenTrade = position;
        report.Compute();
        return report;
    }

    private static bool TryExit(BacktestTrade trade, Candle bar, TimeSpan interval, int maxMinutes)
    {
        var buy = trade.Direction == "LONG";
        var stop = trade.StopLoss;
        var target = trade.TakeProfit1;
        var gapStop = bar.Time > trade.EntryTimeUtc && (buy ? bar.Open <= stop : bar.Open >= stop);
        var gapTarget = buy ? bar.Open >= target : bar.Open <= target;
        var hitStop = buy ? bar.Low <= stop : bar.High >= stop;
        var hitTarget = buy ? bar.High >= target : bar.Low <= target;

        // Opening gaps are known first. Otherwise resolve ambiguous OHLC bars stop-first.
        if (gapStop || (hitStop && !gapTarget))
        {
            trade.ExitPrice = gapStop ? bar.Open : stop;
            trade.Outcome = "SL";
        }
        else if (gapTarget || hitTarget)
        {
            trade.ExitPrice = target;
            trade.Outcome = "TP1";
        }
        else if (bar.Time + interval >= trade.EntryTimeUtc.AddMinutes(maxMinutes))
        {
            trade.ExitPrice = bar.Close;
            trade.Outcome = "TIMEOUT";
        }
        else
        {
            return false;
        }

        trade.ExitBarOpenUtc = bar.Time;
        trade.RMultiple = (double)((trade.ExitPrice - trade.Entry) / (trade.Entry - stop));
        return true;
    }
}
