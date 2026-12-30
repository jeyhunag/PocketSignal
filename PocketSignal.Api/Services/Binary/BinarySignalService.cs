using PocketSignal.Api.Models.Binary;
using PocketSignal.Api.Models.Forex;
using PocketSignal.Api.Services.Forex;
using PocketSignal.Api.Services.MarketData;

namespace PocketSignal.Api.Services.Binary;

public sealed class BinarySignalService : ISmartSignalService
{
    private readonly IForexSignalService _forex;

    public BinarySignalService(IForexSignalService forex)
    {
        _forex = forex;
    }

    public async Task<SmartTradeSignal> AnalyzeAsync(string symbol, string timeframe = "15min",
        CancellationToken cancellationToken = default)
    {
        using var scope = MarketDataApiGroupContext.Use("Binary");
        return Map(await _forex.AnalyzeAsync(symbol, timeframe, cancellationToken));
    }

    public async Task<List<SmartTradeSignal>> AnalyzeAllAsync(string symbol, string timeframe,
        CancellationToken cancellationToken)
    {
        using var scope = MarketDataApiGroupContext.Use("Binary");
        var signals = await _forex.AnalyzeAllAsync(symbol, timeframe, cancellationToken);
        return signals.Select(Map).ToList();
    }

    private static SmartTradeSignal Map(ForexTradeSignal signal)
    {
        var active = signal.Direction is "LONG" or "SHORT";
        var expiry = signal.Timeframe switch
        {
            "1min" => 5,
            "5min" => 15,
            _ => 30
        };
        return new SmartTradeSignal
        {
            StrategyName = signal.StrategyName,
            BarTime = signal.BarTime,
            Symbol = signal.Symbol,
            Timeframe = signal.Timeframe,
            Direction = signal.Direction,
            ExpiryMinutes = active ? expiry : 0,
            ExpiryReason = active ? $"{signal.StrategyName} ({signal.Timeframe})" : signal.Message,
            EntryType = active ? "MARKET" : "WAIT",
            ValidForSeconds = active ? expiry * 60 : 0,
            Confidence = signal.Confidence,
            Grade = signal.Grade,
            LastClose = signal.LastPrice,
            LastPrice = signal.LastPrice,
            CreatedAtUtc = signal.CreatedAtUtc,
            Message = signal.Message,
            InvalidIf = signal.InvalidIf,
            Reasons = signal.Reasons,
            SideAnalyses = signal.SideAnalyses,
            Bias = signal.Bias
        };
    }
}
