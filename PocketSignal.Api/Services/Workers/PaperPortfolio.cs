using System.Text.Json;
using PocketSignal.Api.Models.Forex;
using PocketSignal.Api.Services.Backtest;
using PocketSignal.Api.Services.MarketData;

namespace PocketSignal.Api.Services.Workers;

// Tracks only V3 alerts. The broker account and manually opened positions are independent.
internal sealed class PaperPortfolio
{
    public PortfolioRiskGuard Risk { get; set; } = new();
    public ForexTradeSignal? Open { get; set; }
    public DateTime LastEntryUtc { get; set; }
    public decimal Cost { get; set; }

    public static PaperPortfolio Load(string path) => File.Exists(path)
        ? JsonSerializer.Deserialize<PaperPortfolio>(File.ReadAllBytes(path))
            ?? throw new InvalidDataException("Invalid paper portfolio")
        : new();

    public void Save(string path)
    {
        File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(this));
        File.Move(path + ".tmp", path, true);
    }

    public async Task UpdateAsync(IMarketDataService market, string path, CancellationToken token)
    {
        var trade = Open;
        if (trade == null) return;

        var interval = TimeSpan.FromMinutes(ScanSchedule.Minutes(trade.Timeframe));
        var data = await market.GetCandlesAsync(trade.Symbol, trade.Timeframe, 301, token);
        if (data?.Values == null) return;
        var bars = StrategyCandles.ClosedCandles(data.Values, trade.Symbol, interval, DateTime.UtcNow);
        var side = trade.Direction == "LONG" ? 1 : -1;
        foreach (var bar in bars.Where(b => b.Time >= LastEntryUtc))
        {
            decimal exit;
            if (side * (bar.Open - trade.StopLoss) <= 0)
                exit = bar.Open;
            else if (side * (bar.Open - trade.TakeProfit1) >= 0)
                exit = trade.TakeProfit1;
            else if (side * ((side == 1 ? bar.Low : bar.High) - trade.StopLoss) <= 0)
                exit = trade.StopLoss;
            else if (side * ((side == 1 ? bar.High : bar.Low) - trade.TakeProfit1) >= 0)
                exit = trade.TakeProfit1;
            else if (bar.Time + interval >= LastEntryUtc.AddHours(4))
                exit = bar.Close;
            else
                continue;

            decimal multiple = (exit - trade.EntryPrice) / (trade.EntryPrice - trade.StopLoss);
            Risk.RecordClose(bar.Time + interval, multiple * Risk.RiskAmount - Cost);
            Open = null;
            Save(path);
            return;
        }
    }

    public ForexTradeSignal? Choose(IEnumerable<ForexTradeSignal> candidates, decimal cost)
    {
        var now = DateTime.UtcNow;
        if (Open != null || !Risk.CanEnter(now) || Risk.Balance < PortfolioRiskGuard.MaxMargin ||
            cost > Risk.RiskAmount * 0.15m)
            return null;

        foreach (var signal in candidates.OrderByDescending(s => s.StrategyResults[0].Score)
                     .ThenBy(s => s.Symbol, StringComparer.Ordinal))
        {
            var period = TimeSpan.FromMinutes(ScanSchedule.Minutes(signal.Timeframe));
            var entry = signal.BarTime + period;
            if (entry <= LastEntryUtc || now >= entry + period ||
                Risk.RequiredMargin(signal.EntryPrice, signal.StopLoss) > PortfolioRiskGuard.MaxMargin)
                continue;
            return signal;
        }
        return null;
    }
}
