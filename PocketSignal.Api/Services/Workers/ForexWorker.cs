using PocketSignal.Api.Models.Admin;
using PocketSignal.Api.Models.Forex;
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

        var market = scope.ServiceProvider.GetRequiredService<IMarketDataService>();
        var quota = scope.ServiceProvider.GetRequiredService<TwelveDataQuota>();
        var environment = scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>();
        var path = Path.Combine(environment.ContentRootPath, "bahali-paper.json");
        var portfolio = PaperPortfolio.Load(path);
        var cost = Math.Max(0m, _configuration.GetValue("Portfolio:CostUsd", 0.20m));
        if (portfolio.Open != null)
            await portfolio.UpdateAsync(market, path, cancellationToken);
        if (!settings.BuludEnabled && (!settings.BahaliEnabled || portfolio.Open != null ||
            !portfolio.Risk.CanEnter(DateTime.UtcNow)))
            return;

        var candidates = new List<ForexTradeSignal>();
        foreach (var symbol in ScanSchedule.Batch(symbols, settings.BahaliEnabled ? "1min" : timeframe, quota.KeyCount, settings.BinaryEnabled))
        {
            try
            {
                var signals = await forexSignalService.AnalyzeAllAsync(symbol, timeframe, cancellationToken);
                foreach (var signal in signals)
                {
                    if (signal.BarTime == default)
                        _logger.LogWarning("{Symbol}: {Reason}", symbol, signal.Message);
                    if (signal.Direction is not ("LONG" or "SHORT")) continue;
                    if (signal.StrategyName == "Bulud")
                        await Publish(signal);
                    else
                    {
                        // Optional broker estimate in price units, e.g. 0.00010 for EUR/USD.
                        var spread = _configuration.GetValue<decimal>(
                            $"Portfolio:Spread:{symbol.Replace('/', '_')}");
                        if (spread <= 0.15m * Math.Abs(signal.EntryPrice - signal.StopLoss))
                            candidates.Add(signal);
                    }
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Forex analysis failed for {Symbol}", symbol);
            }
        }

        var selected = portfolio.Choose(candidates, cost);
        if (selected != null)
        {
            selected.Reasons.Add($"Demo risk: {portfolio.Risk.RiskAmount:F2} USD");
            await Publish(selected);
        }

        async Task Publish(ForexTradeSignal signal)
        {
            var key = $"{signal.Symbol}:{timeframe}:{signal.StrategyName}";
            if (_processed.GetValueOrDefault(key) == signal.BarTime) return;
            var result = await forexNotificationService.NotifyIfValidSignalAsync(signal, cancellationToken);
            if (result.Sent && signal.StrategyName != "Bulud")
            {
                portfolio.Open = signal;
                portfolio.LastEntryUtc = signal.BarTime.AddMinutes(ScanSchedule.Minutes(timeframe));
                portfolio.Cost = cost;
                portfolio.Save(path);
            }
            _processed[key] = signal.BarTime;
            await forexSignalDatabaseService.SaveSignalAsync(signal, result.Sent, result.Message, cancellationToken);
            _logger.LogInformation("FOREX {Strategy} {Symbol} {Direction}: {Message}",
                signal.StrategyName, signal.Symbol, signal.Direction, result.Message);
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
