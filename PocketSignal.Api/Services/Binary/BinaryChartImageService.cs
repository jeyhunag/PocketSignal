using PocketSignal.Api.Models.Binary;
using PocketSignal.Api.Services.MarketData;

namespace PocketSignal.Api.Services.Binary;

public class BinaryChartImageService : IBinaryChartImageService
{
    private readonly IMarketDataService _marketDataService;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<BinaryChartImageService> _logger;

    public BinaryChartImageService(
        IMarketDataService marketDataService,
        IWebHostEnvironment environment,
        ILogger<BinaryChartImageService> logger)
    {
        _marketDataService = marketDataService;
        _environment = environment;
        _logger = logger;
    }

    public async Task<string?> GenerateSignalChartAsync(
        SmartTradeSignal signal,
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

            var title = $"Binary | {signal.StrategyName} | {signal.Symbol} | {signal.Timeframe} | {signal.Direction} | {signal.ExpiryMinutes} min";
            return SignalChart.Render(response, signal.Symbol, title, GetOutputDirectory(),
                ("Close", signal.LastClose));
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
        return Path.Combine(wwwroot, "binary-charts");
    }
}
