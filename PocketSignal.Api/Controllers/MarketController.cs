using Microsoft.AspNetCore.Mvc;
using PocketSignal.Api.Services.Binary;
using PocketSignal.Api.Services.MarketData;
using PocketSignal.Api.Services.Stats;
using PocketSignal.Api.Services.Telegram;

namespace PocketSignal.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class MarketController : ControllerBase
{
    private readonly IMarketDataService _marketDataService;
    private readonly ITelegramService _telegramService;
    private readonly IDailyStatsService _dailyStatsService;
    private readonly ISignalResultTracker _signalResultTracker;

    public MarketController(
        IMarketDataService marketDataService,
        ITelegramService telegramService,
        IDailyStatsService dailyStatsService,
        ISignalResultTracker signalResultTracker)
    {
        _marketDataService = marketDataService;
        _telegramService = telegramService;
        _dailyStatsService = dailyStatsService;
        _signalResultTracker = signalResultTracker;
    }

    [HttpGet("candles")]
    public async Task<IActionResult> GetCandles(
        [FromQuery] string symbol = "EUR/USD",
        [FromQuery] string interval = "1min",
        [FromQuery] int outputSize = 100,
        CancellationToken cancellationToken = default)
    {
        using (MarketDataApiGroupContext.Use("Binary"))
        {
            var result = await _marketDataService.GetCandlesAsync(
                symbol,
                interval,
                outputSize,
                cancellationToken);

            if (result is null)
                return StatusCode(500, "Data gelmedi.");

            if (result.Status == "error")
                return BadRequest(result);

            return Ok(result);
        }
    }

    [HttpGet("test-telegram")]
    public async Task<IActionResult> TestTelegram(
        CancellationToken cancellationToken = default)
    {
        var message =
            "✅ PocketSignal Telegram test mesajı uğurla göndərildi.\n\n" +
            $"Time UTC: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}";

        await _telegramService.SendMessageAsync(
            message,
            cancellationToken);

        return Ok(new
        {
            sent = true,
            message = "Telegram test mesaji gonderildi."
        });
    }

    [HttpGet("stats")]
    public IActionResult GetStats()
    {
        var stats = _dailyStatsService.GetToday();

        return Ok(stats);
    }

    [HttpGet("stats-status")]
    public IActionResult GetStatsStatus()
    {
        var stats = _dailyStatsService.GetToday();

        var message = StatsMessageFormatter.Format(stats);

        return Content(message, "text/plain; charset=utf-8");
    }

    [HttpGet("signal-results")]
    public IActionResult GetSignalResults()
    {
        var trades = _signalResultTracker.GetTodayTrades();

        return Ok(trades);
    }

    [HttpGet("signal-results-status")]
    public async Task<IActionResult> GetSignalResultsStatus(
        CancellationToken cancellationToken = default)
    {
        using (MarketDataApiGroupContext.Use("Binary"))
        {
            await _signalResultTracker.EvaluateDueSignalsAsync(
                cancellationToken);

            var message = _signalResultTracker.GetTodayStatus();

            return Content(message, "text/plain; charset=utf-8");
        }
    }
}