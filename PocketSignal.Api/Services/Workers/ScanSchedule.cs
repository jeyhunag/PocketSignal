namespace PocketSignal.Api.Services.Workers;

internal static class ScanSchedule
{
    public static int Minutes(string timeframe) => timeframe switch
    {
        "1min" => 1, "5min" => 5, "30min" => 30, _ => 15
    };

    // Leave 10% for manual requests, retries, reports and charts.
    public static IEnumerable<string> Batch(List<string> symbols, string timeframe, int keys, bool shared)
    {
        if (symbols.Count == 0 || keys == 0) yield break;
        int minutes = Minutes(timeframe);
        long slot = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / (60 * minutes);
        int workers = shared ? 2 : 1;
        int numerator = Math.Min(2, keys) * minutes;
        int denominator = 2 * workers;
        long start = slot * numerator / denominator;
        int count = (int)((slot + 1) * numerator / denominator - start);
        if (count >= symbols.Count) start = 0;
        for (int i = 0; i < Math.Min(count, symbols.Count); i++)
            yield return symbols[(int)((start + i) % symbols.Count)];
    }
}
