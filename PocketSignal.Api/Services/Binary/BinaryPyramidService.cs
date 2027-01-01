using System.Text.Json;
using PocketSignal.Api.Models;
using PocketSignal.Api.Models.Admin;
using PocketSignal.Api.Services.Forex;
using PocketSignal.Api.Services.MarketData;
using PocketSignal.Api.Services.Telegram;

namespace PocketSignal.Api.Services.Binary;

public sealed class BinaryPyramidService(IWebHostEnvironment environment)
{
    private readonly string _path = Path.Combine(environment.ContentRootPath, "binary-pyramid.json");

    public BinaryPyramid Read() => File.Exists(_path)
        ? JsonSerializer.Deserialize<BinaryPyramid>(File.ReadAllBytes(_path))
            ?? throw new InvalidDataException("Invalid binary state")
        : new();

    private void Save(BinaryPyramid state)
    {
        File.WriteAllBytes(_path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(state));
        File.Move(_path + ".tmp", _path, true);
    }

    public async Task<bool> TickAsync(AdminRuntimeSettings settings, IMarketDataService market,
        ITelegramService telegram, CancellationToken token)
    {
        var state = Read();
        var now = DateTime.UtcNow;
        var time = now.Date.AddMinutes(5 * (int)(now.TimeOfDay.TotalMinutes / 5));
        if (state.Open is { } trade)
        {
            if (time < trade.DueUtc) return true;
            var size = (int)Math.Clamp((time - trade.DueUtc).TotalMinutes / 30 + 3, 3, 5000);
            var price = await PriceAsync(market, trade.Symbol, trade.DueUtc, size, token);
            if (price == null)
            {
                // A market closure can leave no candle at the exact expiry.
                if (time < trade.DueUtc.AddHours(1)) return true;
                state.Open = null;
                Save(state);
                await telegram.SendMessageAsync(
                    $"Binary demo · {trade.Symbol} · Bitmə qiyməti yoxdur. Əməliyyat ləğv edildi. Pillə {trade.Step}.", token);
                return true;
            }
            var result = state.Settle(trade.DueUtc, price.Value);
            Save(state);
            await telegram.SendMessageAsync(
                $"Binary demo · {trade.Symbol} · {result.Profit:+0.00;-0.00;0.00} USD · Balans {state.Balance:F2} USD · Ardıcıl itki {state.Losses}", token);
        }
        if (!settings.BinaryPyramidEnabled) return false;
        if (!settings.BinaryEnabled || state.NextStake == null || now.Minute % 30 != 0) return true;

        var symbols = settings.BinaryActiveSymbols;
        if (symbols.Count == 0) symbols = [settings.BinaryActiveSymbol];
        var slot = time.Ticks / TimeSpan.FromMinutes(30).Ticks;
        var symbol = symbols[(int)(slot % symbols.Count)];
        var data = await market.GetCandlesAsync(symbol, "30min", 302, token);
        if (data?.Values == null || data.Status != "ok") return true;
        var interval = TimeSpan.FromMinutes(30);
        var bars = StrategyCandles.ClosedCandles(data.Values, symbol, interval, time + interval);
        if (bars.Count < StrategyCandles.Count + 2 || bars[^1].Time != time ||
            bars[^2].Time + interval != time) return true;
        var entry = bars[^1].Open;
        var direction = TradingStrategies.BinaryDirection(symbol,
            StrategyCandles.Window(bars, bars.Count - 2), bars[^2]);
        var opened = state.Enter(symbol, direction, time, entry);
        if (opened == null) return true;
        Save(state);
        await telegram.SendMessageAsync(
            $"Binary demo · {symbol} M30 · {opened.Direction} · {entry} · Pillə {opened.Step}/9 · {opened.Stake:F2} USD · Bitmə {opened.DueUtc:yyyy-MM-dd HH:mm} UTC", token);
        return true;
    }

    private static async Task<decimal?> PriceAsync(IMarketDataService market, string symbol,
        DateTime time, int size, CancellationToken token)
    {
        var interval = time.Minute % 30 == 0 ? 30 : 5;
        // Existing five-minute entries retain their original settlement timestamp.
        var count = interval == 30 ? size : Math.Min(5000, size * 6);
        var data = await market.GetCandlesAsync(symbol, $"{interval}min", count, token, intrabar: true);
        if (data?.Values == null || data.Status != "ok") return null;
        return StrategyCandles.ClosedCandles(data.Values, symbol, TimeSpan.FromMinutes(interval), time)
            .LastOrDefault(b => b.Time == time.AddMinutes(-interval))?.Close;
    }
}
