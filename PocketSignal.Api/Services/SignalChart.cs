using PocketSignal.Api.Models;
using PocketSignal.Api.Models.Common;
using SkiaSharp;

namespace PocketSignal.Api.Services;

internal static class SignalChart
{
    public static string? Render(TwelveDataResponse? response, string symbol, string title,
        string directory, params (string Label, decimal Price)[] levels)
    {
        var candles = MapCandles(response, symbol).TakeLast(100).ToList();
        if (candles.Count < 20)
            return null;

        var visible = levels.Where(level => level.Price > 0).ToList();
        var low = visible.Select(level => level.Price).Append(candles.Min(c => c.Low)).Min();
        var high = visible.Select(level => level.Price).Append(candles.Max(c => c.High)).Max();
        var padding = (high - low) * 0.08m;
        low -= padding;
        high += padding;

        using var bitmap = new SKBitmap(1100, 650);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var font = new SKFont(SKTypeface.Default, 25);
        canvas.DrawText(title, 28, 44, SKTextAlign.Left, font, paint);
        var rect = new SKRect(100, 80, 1060, 550);
        DrawGrid(canvas, rect, SKColors.LightGray);
        DrawPriceAxis(canvas, rect, low, high, SKColors.Black, symbol);
        DrawCandles(canvas, candles, rect, low, high, SKColors.SeaGreen, SKColors.Crimson);

        font.Size = 18;
        var x = 30f;
        foreach (var (label, price) in visible)
        {
            paint.Color = label switch
            {
                "SL" => SKColors.Crimson,
                "TP1" => SKColors.SeaGreen,
                "TP2" => SKColors.Teal,
                _ => SKColors.RoyalBlue
            };
            var y = PriceToY(price, rect, low, high);
            paint.StrokeWidth = 2;
            canvas.DrawLine(rect.Left, y, rect.Right, y, paint);
            var caption = $"{label} {FormatPrice(price, symbol)}";
            canvas.DrawText(caption, x, 610, SKTextAlign.Left, font, paint);
            x += font.MeasureText(caption, paint) + 40;
        }

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{Guid.NewGuid():N}.png");
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(path);
        data.SaveTo(file);
        return path;
    }

    private static void DrawGrid(SKCanvas canvas, SKRect chartRect, SKColor gridColor)
    {
        using var gridPaint = new SKPaint { Color = gridColor, StrokeWidth = 1, IsAntialias = true };
        for (var i = 1; i < 6; i++)
        {
            var yy = chartRect.Top + chartRect.Height / 6 * i;
            canvas.DrawLine(chartRect.Left, yy, chartRect.Right, yy, gridPaint);
        }
        for (var i = 1; i < 10; i++)
        {
            var xx = chartRect.Left + chartRect.Width / 10 * i;
            canvas.DrawLine(xx, chartRect.Top, xx, chartRect.Bottom, gridPaint);
        }
    }

    private static void DrawPriceAxis(
        SKCanvas canvas, SKRect chartRect, decimal minPrice, decimal maxPrice, SKColor color, string symbol)
    {
        using var txtPaint = new SKPaint { Color = color, IsAntialias = true };
        using var font = new SKFont(SKTypeface.Default, 12);
        for (var i = 0; i <= 6; i++)
        {
            var price = maxPrice - (maxPrice - minPrice) / 6 * i;
            var yy = chartRect.Top + chartRect.Height / 6 * i;
            canvas.DrawText(FormatPrice(price, symbol), chartRect.Left - 8, yy + 4, SKTextAlign.Right, font, txtPaint);
        }
    }

    private static void DrawCandles(
        SKCanvas canvas, List<Candle> candles, SKRect chartRect,
        decimal minPrice, decimal maxPrice, SKColor bullColor, SKColor bearColor)
    {
        var candleCount = candles.Count;
        var slotWidth = chartRect.Width / candleCount;
        var candleBodyWidth = Math.Max(2, slotWidth * 0.6f);

        using var wickPaint = new SKPaint { StrokeWidth = 1, IsAntialias = true };
        using var bodyPaint = new SKPaint { IsAntialias = true };

        for (var i = 0; i < candleCount; i++)
        {
            var candle = candles[i];
            var x = chartRect.Left + slotWidth * i + slotWidth / 2;

            var openY = PriceToY(candle.Open, chartRect, minPrice, maxPrice);
            var closeY = PriceToY(candle.Close, chartRect, minPrice, maxPrice);
            var highY = PriceToY(candle.High, chartRect, minPrice, maxPrice);
            var lowY = PriceToY(candle.Low, chartRect, minPrice, maxPrice);

            var isBull = candle.Close >= candle.Open;
            var color = isBull ? bullColor : bearColor;
            wickPaint.Color = color;
            bodyPaint.Color = color;

            canvas.DrawLine(x, highY, x, lowY, wickPaint);

            var bodyTop = Math.Min(openY, closeY);
            var bodyBottom = Math.Max(openY, closeY);
            if (Math.Abs(bodyBottom - bodyTop) < 1) bodyBottom = bodyTop + 1;

            canvas.DrawRect(
                new SKRect(x - candleBodyWidth / 2, bodyTop, x + candleBodyWidth / 2, bodyBottom),
                bodyPaint);
        }
    }

    private static float PriceToY(decimal price, SKRect chartRect, decimal minPrice, decimal maxPrice)
    {
        var range = maxPrice - minPrice;
        if (range <= 0) return chartRect.MidY;
        var percentage = (price - minPrice) / range;
        return chartRect.Bottom - (float)percentage * chartRect.Height;
    }

    private static List<Candle> MapCandles(TwelveDataResponse? response, string symbol)
    {
        if (response?.Values == null)
            return new List<Candle>();

        var formats = new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd" };
        var candles = new List<Candle>();

        foreach (var item in response.Values)
        {
            if (!DateTime.TryParseExact(
                    item.DateTime, formats,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var time))
            {
                continue;
            }

            candles.Add(new Candle
            {
                Time = time,
                Symbol = symbol,
                Open = (decimal)item.Open,
                High = (decimal)item.High,
                Low = (decimal)item.Low,
                Close = (decimal)item.Close
            });
        }

        return candles.OrderBy(x => x.Time).ToList();
    }

    private static int GetDigits(string symbol)
    {
        var s = symbol.ToUpperInvariant();
        if (s.Contains("JPY")) return 3;
        if (s.Contains("XAU")) return 2;
        if (s.Contains("BTC") || s.Contains("ETH")) return 2;
        if (s.Contains("USOIL")) return 2;
        return 5;
    }

    private static string FormatPrice(decimal price, string symbol)
    {
        var digits = GetDigits(symbol);
        var fmt = "0." + new string('0', digits);
        return price.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture);
    }
}
