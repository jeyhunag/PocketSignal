using PocketSignal.Api.Models.Admin;
using PocketSignal.Api.Services.Admin;
using PocketSignal.Api.Services.Forex;
using PocketSignal.Api.Services.MarketData;

namespace PocketSignal.Api.Services.Workers;

public class ForexWorker : BackgroundService
{
    private readonly Dictionary<string, DateTime> _processed = new();
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly IAdminRuntimeSettingsService _adminSettingsService;
    private readonly ILogger<ForexWorker> _logger;

    public ForexWorker(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        IAdminRuntimeSettingsService adminSettingsService,
        ILogger<ForexWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _configuration = configuration;
        _adminSettingsService = adminSettingsService;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("ForexWorker basladi.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using (MarketDataApiGroupContext.Use("Forex"))
                {
                    await CheckForexSignalsAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ForexWorker xetasi bas verdi.");
            }

            var now = DateTime.UtcNow;
            var nextMinute = now.AddMinutes(1).AddSeconds(-now.Second);
            await Task.Delay(nextMinute - now, stoppingToken);
        }
    }

    private async Task CheckForexSignalsAsync(CancellationToken cancellationToken)
    {
        var settings = await _adminSettingsService.GetAsync(cancellationToken);

        if (!settings.ForexEnabled)
        {
            _logger.LogInformation("ForexWorker admin panelden deaktiv edilib.");
            return;
        }

        var symbols = GetActiveForexSymbols(settings);

        if (symbols.Count == 0)
        {
            _logger.LogInformation("ForexWorker ucun aktiv symbol yoxdur.");
            return;
        }

        using var scope = _scopeFactory.CreateScope();

        var forexSignalService =
            scope.ServiceProvider.GetRequiredService<IForexSignalService>();

        var forexNotificationService =
            scope.ServiceProvider.GetRequiredService<IForexNotificationService>();

        var forexSignalDatabaseService =
            scope.ServiceProvider.GetRequiredService<IForexSignalDatabaseService>();


        // Admin paneldən seçilmiş timeframe (1min/5min/15min/30min).
        var timeframe = string.IsNullOrWhiteSpace(settings.ForexTimeframe)
            ? "15min"
            : settings.ForexTimeframe;

        foreach (var symbol in symbols)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            try
            {
                var signals = await forexSignalService.AnalyzeAllAsync(
                    symbol,
                    timeframe,
                    cancellationToken);

                foreach (var signal in signals)
                {
                    var key = $"{symbol}:{timeframe}:{signal.StrategyName}:{settings.BahaliScore}";
                    if (signal.BarTime != default && _processed.GetValueOrDefault(key) == signal.BarTime)
                        continue;
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var result = await forexNotificationService.NotifyIfValidSignalAsync(
                            signal,
                            cancellationToken);

                        var savedSignalId = await forexSignalDatabaseService.SaveSignalAsync(
                            signal,
                            result.Sent,
                            result.Message,
                            cancellationToken);
                        _processed[key] = signal.BarTime;

                        _logger.LogInformation(
                            "FOREX {Id} | {Strategy} {Symbol} {Direction} | Sent: {Sent} | {Message}",
                            savedSignalId, signal.StrategyName, signal.Symbol, signal.Direction,
                            result.Sent, result.Message);
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        _logger.LogError(ex, "Signal processing failed for {Symbol} {Strategy}",
                            symbol, signal.StrategyName);
                    }
                }

                // TwelveData limiti: 8 sorğu/dəqiqə. Hər cüt bir neçə sorğu edir.
                // 429-un qarşısını almaq üçün cütlər arası kifayət qədər fasilə.
                await Task.Delay(
                    TimeSpan.FromSeconds(8),
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Forex symbol analizinde xeta oldu. Symbol: {Symbol}",
                    symbol);
            }
        }
    }

    private static List<string> GetActiveForexSymbols(
        AdminRuntimeSettings settings)
    {
        var result = new List<string>();

        // Seçilmiş cütləri əlavə et (checkbox).
        if (settings.ForexActiveSymbols != null)
        {
            foreach (var symbol in settings.ForexActiveSymbols)
            {
                if (string.IsNullOrWhiteSpace(symbol))
                    continue;

                if (!result.Contains(symbol))
                    result.Add(symbol);
            }
        }

        if (result.Count == 0 &&
            !string.IsNullOrWhiteSpace(settings.ForexActiveSymbol))
        {
            result.Add(settings.ForexActiveSymbol);
        }

        // Qızıl (XAU/USD) da digər cütlər kimi — yalnız seçiləndə işləyir.
        // (Əvvəlki "həmişə işlə" məcburiyyəti götürüldü.)

        return result;
    }
}
