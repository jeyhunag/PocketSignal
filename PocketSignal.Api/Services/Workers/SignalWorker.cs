using PocketSignal.Api.Services.Admin;
using PocketSignal.Api.Services.Binary;
using PocketSignal.Api.Services.MarketData;
using PocketSignal.Api.Services.Stats;

namespace PocketSignal.Api.Services.Workers;

public class SignalWorker : BackgroundService
{
    private readonly Dictionary<string, DateTime> _processed = new();
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly IAdminRuntimeSettingsService _adminSettingsService;
    private readonly ILogger<SignalWorker> _logger;

    public SignalWorker(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        IAdminRuntimeSettingsService adminSettingsService,
        ILogger<SignalWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _configuration = configuration;
        _adminSettingsService = adminSettingsService;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("SignalWorker basladi.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using (MarketDataApiGroupContext.Use("Binary"))
                {
                    await CheckSignalsAsync(stoppingToken);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SignalWorker xetasi bas verdi.");
            }

            var now = DateTime.UtcNow;
            var nextMinute = now.AddMinutes(1).AddSeconds(-now.Second);
            await Task.Delay(nextMinute - now, stoppingToken);
        }
    }

    private async Task CheckSignalsAsync(CancellationToken cancellationToken)
    {
        var settings = await _adminSettingsService.GetAsync(cancellationToken);

        using var scope = _scopeFactory.CreateScope();
        var services = scope.ServiceProvider;
        var pyramid = services.GetRequiredService<BinaryPyramidService>();
        if (await pyramid.TickAsync(settings, services.GetRequiredService<IMarketDataService>(),
            services.GetRequiredService<PocketSignal.Api.Services.Telegram.ITelegramService>(), cancellationToken))
            return;

        if (!settings.BinaryEnabled)
        {
            _logger.LogInformation("SignalWorker admin panelden deaktiv edilib.");
            return;
        }

        // Çoxlu binary cütü (forex kimi). Seçilmiş cütlərin hamısı analiz olunur.
        var symbols = new List<string>();
        if (settings.BinaryActiveSymbols != null)
        {
            foreach (var s in settings.BinaryActiveSymbols)
            {
                if (!string.IsNullOrWhiteSpace(s) && !symbols.Contains(s))
                    symbols.Add(s);
            }
        }

        // Heç biri seçilməyibsə köhnə tək symbol-a düş.
        if (symbols.Count == 0 && !string.IsNullOrWhiteSpace(settings.BinaryActiveSymbol))
            symbols.Add(settings.BinaryActiveSymbol);

        if (symbols.Count == 0)
            symbols.Add("EUR/USD");

        var smartSignalService =
            scope.ServiceProvider.GetRequiredService<ISmartSignalService>();

        var notificationService =
            scope.ServiceProvider.GetRequiredService<ISignalNotificationService>();

        var dailyStatsService =
            scope.ServiceProvider.GetRequiredService<IDailyStatsService>();


        var binaryTimeframe = string.IsNullOrWhiteSpace(settings.BinaryTimeframe)
            ? "15min"
            : settings.BinaryTimeframe;

        var quota = scope.ServiceProvider.GetRequiredService<TwelveDataQuota>();
        foreach (var symbol in ScanSchedule.Batch(symbols, settings.BahaliEnabled ? "1min" : binaryTimeframe, Math.Min(1, quota.KeyCount), false))
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            try
            {
                var signals = await smartSignalService.AnalyzeAllAsync(
                    symbol,
                    binaryTimeframe,
                    cancellationToken);

                foreach (var signal in signals)
                {
                    var key = $"{symbol}:{binaryTimeframe}:{signal.StrategyName}";
                    if (signal.BarTime != default && _processed.GetValueOrDefault(key) == signal.BarTime)
                        continue;
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var result = await notificationService.NotifyIfValidSignalAsync(
                            signal,
                            cancellationToken);
                        if (signal.Direction is "LONG" or "SHORT")
                            _processed[key] = signal.BarTime;

                        dailyStatsService.RecordCheck(
                            signal,
                            result.Sent,
                            result.Message);

                        _logger.LogInformation(
                            "BINARY | {Strategy} {Symbol} {Direction} | Sent: {Sent} | {Message}",
                            signal.StrategyName, signal.Symbol, signal.Direction,
                            result.Sent, result.Message);
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        _logger.LogError(ex, "Signal processing failed for {Symbol} {Strategy}",
                            symbol, signal.StrategyName);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "BINARY analiz xətası: {Symbol}", symbol);
            }

            // API limitini aşmamaq üçün cütlər arası kiçik fasilə.
            await Task.Delay(700, cancellationToken);
        }
    }
}
