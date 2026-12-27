using Microsoft.Extensions.Caching.Memory;
using PocketSignal.Api.Models.Binary;
using PocketSignal.Api.Services.Stats;
using PocketSignal.Api.Services.Telegram;

namespace PocketSignal.Api.Services.Binary;

public class SignalNotificationService : ISignalNotificationService
{

    private readonly ITelegramService _telegramService;
    private readonly IBinaryChartImageService _chartImageService;
    private readonly IMemoryCache _cache;
    private readonly ILogger<SignalNotificationService> _logger;

    public SignalNotificationService(
        ITelegramService telegramService,
        IBinaryChartImageService chartImageService,
        IMemoryCache cache,
        ILogger<SignalNotificationService> logger)
    {
        _telegramService = telegramService;
        _chartImageService = chartImageService;
        _cache = cache;
        _logger = logger;
    }

    public async Task<(bool Sent, string Message)> NotifyIfValidSignalAsync(
        SmartTradeSignal signal,
        CancellationToken cancellationToken = default)
    {
        if (signal.Direction == "WAIT")
        {
            return (false, "WAIT signal Telegram-a gonderilmedi.");
        }

        if (signal.Direction != "LONG" && signal.Direction != "SHORT")
        {
            return (false, "Binary direction LONG/SHORT deyil, Telegram-a gonderilmedi.");
        }

        var cacheKey = $"binary:{Normalize(signal.Symbol)}:{signal.Timeframe}:{signal.StrategyName}";

        if (_cache.TryGetValue(cacheKey, out _))
        {
            return (false, $"Binary cooldown aktivdir. {signal.Symbol} ucun evvelki signalin expiry vaxti bitmeyib.");
        }

        var message = SignalMessageFormatter.Format(signal);

        var chartImagePath = await TryCreateChartImageAsync(
            signal,
            cancellationToken);

        var sentAsPhoto = false;

        if (!string.IsNullOrWhiteSpace(chartImagePath) &&
            File.Exists(chartImagePath))
        {
            try
            {
                await _telegramService.SendPhotoAsync(
                    chartImagePath,
                    message,
                    cancellationToken);

                sentAsPhoto = true;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(
                    ex,
                    "Binary signal chart Telegram-a photo kimi gonderilmedi. Text fallback istifade olunacaq. Symbol: {Symbol}",
                    signal.Symbol);
            }
        }

        if (!sentAsPhoto)
        {
            await _telegramService.SendMessageAsync(
                message,
                cancellationToken);
        }

        var cooldownMinutes = Math.Max(1, signal.ExpiryMinutes);

        _cache.Set(
            cacheKey,
            true,
            new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(cooldownMinutes)
            });

        return sentAsPhoto
            ? (true, $"Binary signal Telegram-a chart sekli ile gonderildi. Cooldown: {cooldownMinutes} deqiqe.")
            : (true, $"Binary signal Telegram-a text kimi gonderildi. Cooldown: {cooldownMinutes} deqiqe.");
    }

    private async Task<string?> TryCreateChartImageAsync(
        SmartTradeSignal signal,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _chartImageService.GenerateSignalChartAsync(
                signal,
                cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                ex,
                "Binary chart yaradilmadi. Signal yenə text kimi gonderilecek. Symbol: {Symbol}",
                signal.Symbol);

            return null;
        }
    }

    private static string Normalize(string symbol)
    {
        return symbol
            .Replace("/", "_")
            .Replace("-", "_")
            .Replace(" ", "")
            .ToUpperInvariant();
    }
}
