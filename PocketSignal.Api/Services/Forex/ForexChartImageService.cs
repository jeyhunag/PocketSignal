using PocketSignal.Api.Models.Forex;
using PocketSignal.Api.Services.MarketData;

namespace PocketSignal.Api.Services.Forex;

public class ForexChartImageService : IForexChartImageService
{
    private readonly IMarketDataService _marketDataService;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<ForexChartImageService> _logger;

    public ForexChartImageService(
        IMarketDataService marketDataService,
        IWebHostEnvironment environment,
        ILogger<ForexChartImageService> logger)
    {
        _marketDataService = marketDataService;
        _environment = environment;
        _logger = logger;
    }

    public async Task<string?> GenerateSignalChartAsync(
        ForexTradeSignal signal,
        CancellationToken cancellationToken = default)
    {
        if (signal.Direction is not ("LONG" or "SHORT"))
            return null;

        try
        {
            var response = await _marketDataService.GetCandlesAsync(
                signal.Symbol,
                string.IsNullOrWhiteSpace(signal.Timeframe) ? "15min" : signal.Timeframe,
                150,
                cancellationToken);

            var title = $"Forex | {signal.StrategyName} | {signal.Symbol} | {signal.Timeframe} | {signal.Direction}";
            return SignalChart.Render(response, signal.Symbol, title, GetOutputDirectory(),
                ("Entry", signal.EntryPrice), ("SL", signal.StopLoss),
                ("TP1", signal.TakeProfit1), ("TP2", signal.TakeProfit2));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Chart failed for {Symbol} {Strategy}", signal.Symbol, signal.StrategyName);
            return null;
        }
    }

    private string GetOutputDirectory()
    {
        var wwwroot = _environment.WebRootPath;
        if (string.IsNullOrWhiteSpace(wwwroot))
            wwwroot = Path.Combine(_environment.ContentRootPath, "wwwroot");
        return Path.Combine(wwwroot, "forex-charts");
    }
}
