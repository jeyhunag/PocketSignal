using PocketSignal.Api.Models.Forex;
using PocketSignal.Api.Services.Admin;
using PocketSignal.Api.Services.MarketData;

namespace PocketSignal.Api.Services.Forex;

public sealed class StrategySignalService : IForexSignalService
{
    private readonly IMarketDataService _market;
    private readonly IAdminRuntimeSettingsService _settings;

    public StrategySignalService(IMarketDataService market, IAdminRuntimeSettingsService settings)
    {
        _market = market;
        _settings = settings;
    }

    public async Task<ForexTradeSignal> AnalyzeAsync(string symbol, string timeframe = "15min",
        CancellationToken cancellationToken = default)
    {
        var signals = await AnalyzeAllAsync(symbol, timeframe, cancellationToken);
        return signals.FirstOrDefault(s => s.Direction is "LONG" or "SHORT")
            ?? signals.FirstOrDefault()
            ?? new ForexTradeSignal { Symbol = symbol, Timeframe = timeframe, Message = "Aktiv strategiya yoxdur." };
    }

    public async Task<List<ForexTradeSignal>> AnalyzeAllAsync(string symbol, string timeframe,
        CancellationToken cancellationToken)
    {
        var settings = await _settings.GetAsync(cancellationToken);
        var enabled = new List<string>();
        if (settings.BahaliEnabled) enabled.Add("bahali");
        if (settings.BuludEnabled) enabled.Add("bulud");
        if (enabled.Count == 0) return new List<ForexTradeSignal>();

        symbol = symbol.Trim().ToUpperInvariant();
        timeframe = timeframe.Trim().ToLowerInvariant();
        List<ForexTradeSignal> Wait(string reason) => enabled.Select(name => new ForexTradeSignal
        {
            Symbol = symbol, Timeframe = timeframe,
            StrategyName = name == "bahali" ? "Bahalı həyat" : "Bulud",
            Direction = "WAIT", Message = reason, Reasons = new List<string> { reason }
        }).ToList();

        var minutes = timeframe switch
        {
            "1min" => 1, "5min" => 5, "15min" => 15, "30min" => 30,
            "45min" => 45, "1h" => 60, "2h" => 120, "4h" => 240,
            "8h" => 480, "1day" => 1440, _ => 0
        };
        if (minutes == 0 || symbol.Length == 0)
            return Wait("Simvol və ya timeframe yanlışdır.");

        var interval = TimeSpan.FromMinutes(minutes);
        var cutoff = DateTime.UtcNow;
        var group = MarketDataApiGroupContext.Group;
        using var scope = MarketDataApiGroupContext.Use(group == "Default" ? "Forex" : group);
        var data = await _market.GetCandlesAsync(symbol, timeframe, StrategyCandles.Count + 1, cancellationToken, intrabar: settings.BahaliEnabled);
        cancellationToken.ThrowIfCancellationRequested();
        if (data?.Values == null || data.Status == "error")
            return Wait("Bazar məlumatı alınmadı.");

        var candles = StrategyCandles.ClosedCandles(data.Values, symbol, interval, cutoff);
        if (candles.Count < StrategyCandles.Count)
            return Wait("300 bağlanmış şam tələb olunur.");

        var last = candles[^1];
        if (DateTime.UtcNow - (last.Time + interval) >= interval)
            return Wait("Son bağlanmış şam köhnədir.");

        var window = StrategyCandles.Window(candles, candles.Count);
        var current = StrategyCandles.ClosedCandles(data.Values, symbol, interval, cutoff + interval)
            .LastOrDefault(b => b.Time == last.Time + interval);
        var signals = new List<ForexTradeSignal>();
        foreach (var name in enabled)
        {
            var signal = TradingStrategies.Evaluate(name, symbol, timeframe, window, current, live: true);
            signal.BarTime = last.Time;
            signals.Add(signal);
        }
        return signals;
    }
}
