using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using PocketSignal.Api.Data;
using PocketSignal.Api.Models.Forex;
using PocketSignal.Api.Services.Telegram;

namespace PocketSignal.Api.Services.Forex;

public class ForexNotificationService : IForexNotificationService
{
    private readonly ITelegramService _telegramService;
    private readonly IForexChartImageService _chartImageService;
    private readonly IMemoryCache _cache;
    private readonly ILogger<ForexNotificationService> _logger;
    private readonly PocketSignalDbContext _dbContext;

    public ForexNotificationService(
        ITelegramService telegramService,
        IForexChartImageService chartImageService,
        IMemoryCache cache,
        ILogger<ForexNotificationService> logger,
        PocketSignalDbContext dbContext)
    {
        _telegramService = telegramService;
        _chartImageService = chartImageService;
        _cache = cache;
        _logger = logger;
        _dbContext = dbContext;
    }

    public async Task<(bool Sent, string Message)> NotifyIfValidSignalAsync(
        ForexTradeSignal signal,
        CancellationToken cancellationToken = default)
    {
        if (signal.Direction is not ("LONG" or "SHORT") ||
            signal.EntryPrice <= 0 || signal.StopLoss <= 0 || signal.TakeProfit1 <= 0)
            return (false, "Aktiv Forex siqnalı yoxdur.");

        var cacheKey = $"forex:{signal.Symbol}:{signal.Timeframe}:{signal.StrategyName}:{signal.BarTime.Ticks}";
        if (_cache.TryGetValue<string>(cacheKey, out var previous) && previous == signal.Direction)
            return (false, $"{signal.StrategyName} üçün cooldown aktivdir.");

        var message = ForexMessageFormatter.Format(signal);
        var chartImagePath = await TryCreateChartImageAsync(signal, cancellationToken);

        var sentAsPhoto = false;

        if (!string.IsNullOrWhiteSpace(chartImagePath) && File.Exists(chartImagePath))
        {
            try
            {
                await _telegramService.SendPhotoAsync(chartImagePath, message, cancellationToken);
                sentAsPhoto = true;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Forex şəkil Telegram-a göndərilmədi. Text fallback istifadə olunacaq.");
            }
        }

        if (!sentAsPhoto)
        {
            await _telegramService.SendMessageAsync(message, cancellationToken);
        }

        _cache.Set(cacheKey, signal.Direction, TimeSpan.FromHours(2));
        return (true, $"{signal.StrategyName} siqnalı göndərildi.");
    }

    private async Task<string?> TryCreateChartImageAsync(
        ForexTradeSignal signal,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _chartImageService.GenerateSignalChartAsync(signal, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Forex şəkil yaradılmadı. Signal yenə text kimi göndəriləcək.");
            return null;
        }
    }
}
