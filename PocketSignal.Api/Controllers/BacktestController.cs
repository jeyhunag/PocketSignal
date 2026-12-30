using Microsoft.AspNetCore.Mvc;
using PocketSignal.Api.Models;
using PocketSignal.Api.Models.Common;
using PocketSignal.Api.Services.Backtest;
using PocketSignal.Api.Services.MarketData;

namespace PocketSignal.Api.Controllers;

[ApiController]
[Route("api/backtest")]
public class BacktestController : ControllerBase
{
    private readonly IMarketDataService _marketData;

    public BacktestController(IMarketDataService marketData)
    {
        _marketData = marketData;
    }

    /// <summary>Controller işləyirmi? GET /api/backtest/ping</summary>
    [HttpGet("ping")]
    public IActionResult Ping()
    {
        return Ok(new { ok = true, time = DateTime.UtcNow });
    }

    /// <summary>
    /// YALNIZ data çəkməni test edir (backtest döngüsü işləmir).
    /// GET /api/backtest/data?symbol=BTC/USD&bars=600
    /// Bununla data çəkmənin işlədiyini ayrıca yoxlayırıq.
    /// </summary>
    [HttpGet("data")]
    public async Task<IActionResult> Data(
        [FromQuery] string symbol = "BTC/USD",
        [FromQuery] int bars = 600,
        CancellationToken cancellationToken = default)
    {
        try
        {
            bars = Math.Clamp(bars, 200, 5000);
            var m5Bars = Math.Clamp(bars / 3, 200, 5000);
            var m15Bars = Math.Clamp(bars / 9, 100, 5000);

            TwelveDataResponse? m15, m5, m1;
            using (MarketDataApiGroupContext.Use("Forex"))
            {
                m15 = await _marketData.GetCandlesAsync(symbol, "15min", m15Bars, cancellationToken);
                m5 = await _marketData.GetCandlesAsync(symbol, "5min", m5Bars, cancellationToken);
                m1 = await _marketData.GetCandlesAsync(symbol, "1min", bars, cancellationToken);
            }

            return Ok(new
            {
                symbol,
                m15Count = m15?.Values?.Count ?? 0,
                m5Count = m5?.Values?.Count ?? 0,
                m1Count = m1?.Values?.Count ?? 0,
                m15Status = m15?.Status,
                m5Status = m5?.Status,
                m1Status = m1?.Status,
                m1Message = m1?.Message
            });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new
            {
                error = "Data çəkmə xətası.",
                message = ex.Message,
                type = ex.GetType().Name
            });
        }
    }

    [HttpGet("portfolio")]
    public async Task<IActionResult> Portfolio(
        [FromQuery] string symbols = "BTC/USD,EUR/USD",
        [FromQuery] string timeframe = "5min",
        [FromQuery, System.ComponentModel.DataAnnotations.Range(60, 90)] int minimumScore = 70,
        [FromQuery] int bars = 3000,
        [FromQuery] decimal cost = 0.20m,
        CancellationToken cancellationToken = default)
    {
        var names = symbols.ToUpperInvariant()
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
        timeframe = timeframe.Trim().ToLowerInvariant();
        var interval = ParseInterval(timeframe);
        if (names.Length == 0 || interval == TimeSpan.Zero || interval > TimeSpan.FromHours(4)
            || bars is < 301 or > 5000 || cost < 0)
            return BadRequest(new { error = "Simvolları, intervalı (maks. 4h), şam sayını (301–5000) və xərci yoxlayın." });

        var cutoff = DateTime.UtcNow;
        var series = new Dictionary<string, List<Candle>>(StringComparer.Ordinal);
        using (MarketDataApiGroupContext.Use("Forex"))
        {
            foreach (var symbol in names)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var data = await _marketData.GetCandlesAsync(symbol, timeframe, bars, cancellationToken);
                if (data?.Values == null || data.Status == "error")
                    return StatusCode(502, new { symbol, error = "Tarixi məlumat alınmadı." });

                var closed = StrategyCandles.ClosedCandles(data.Values, symbol, interval, cutoff);
                if (closed.Count <= StrategyCandles.Count)
                    return BadRequest(new { symbol, error = "Backtest üçün ən azı 301 bağlanmış şam lazımdır." });
                series.Add(symbol, closed);
            }
        }

        var start = series.Values.Max(rows => rows[StrategyCandles.Count].Time);
        return Ok(PortfolioBacktest.Run(series, interval, minimumScore, cost, start, cancellationToken));
    }

    private static TimeSpan ParseInterval(string timeframe) => TimeSpan.FromMinutes(timeframe switch
    {
        "1min" => 1, "5min" => 5, "15min" => 15, "30min" => 30,
        "45min" => 45, "1h" => 60, "2h" => 120, "4h" => 240,
        "8h" => 480, "1day" => 1440, _ => 0
    });

    [HttpGet("forex")]
    public async Task<IActionResult> Forex(
        [FromQuery] string strategy = "bahali",
        [FromQuery] string symbol = "XAU/USD",
        [FromQuery] string timeframe = "30min",
        [FromQuery] int bars = 3000,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(60, 90)] int minimumScore = 70,
        CancellationToken cancellationToken = default)
    {
        strategy = strategy.Trim().ToLowerInvariant();
        timeframe = timeframe.Trim().ToLowerInvariant();
        symbol = symbol.Trim().ToUpperInvariant();
        if (strategy is not ("bahali" or "bulud"))
            return BadRequest(new { error = "Strategiya bahali və ya bulud olmalıdır." });

        var interval = ParseInterval(timeframe);
        if (interval == TimeSpan.Zero || symbol.Length == 0 || bars is < 301 or > 5000)
            return BadRequest(new { error = "Simvol, interval və şam sayını (301–5000) yoxlayın." });

        var cutoff = DateTime.UtcNow;
        TwelveDataResponse? data;
        using (MarketDataApiGroupContext.Use("Forex"))
        {
            data = await _marketData.GetCandlesAsync(symbol, timeframe, bars, cancellationToken);
        }

        if (data?.Values == null || data.Status == "error")
            return StatusCode(502, new { error = "Tarixi məlumat alınmadı." });

        var candles = ForexBacktestEngine.ClosedCandles(data.Values, symbol, interval, cutoff);
        if (candles.Count <= StrategyCandles.Count)
            return BadRequest(new { error = "Backtest üçün ən azı 301 bağlanmış şam lazımdır." });

        var report = ForexBacktestEngine.Run(strategy, symbol, timeframe, candles, interval, cancellationToken, minimumScore);
        return Ok(new
        {
            strategy, symbol, timeframe, closedBars = candles.Count,
            report.FromUtc, report.ToUtc, report.TotalTrades, report.Wins, report.Losses,
            report.WinRatePercent, report.TotalR, report.ProfitFactor, report.MaxDrawdownR,
            report.MaxConsecutiveLosses, report.AverageConfidence, report.Summary,
            report.SkippedEntries, report.OpenTrade, report.MaxHoldMinutes,
            sampleTrades = report.Trades.TakeLast(20)
        });
    }
}
