namespace PocketSignal.Api.Services.Binary;

public record BinaryEntry(string Symbol, string Direction, DateTime StartUtc, decimal Price,
    int Step, decimal Stake)
{
    public DateTime DueUtc => StartUtc.AddHours(3);
}

public record BinaryResult(BinaryEntry Entry, decimal Exit, decimal Profit, decimal Balance);

public sealed class BinaryPyramid
{
    private static readonly decimal[] Stakes = [1m, 2.20m, 4.70m, 10m, 21.50m, 46.50m, 94.50m, 197.20m, 411.60m];
    public decimal Balance { get; set; } = Stakes.Sum();
    public int Losses { get; set; }
    public int MaximumLosses { get; set; }
    public BinaryEntry? Open { get; set; }
    public BinaryResult? Last { get; set; }
    public decimal? NextStake => Losses < Stakes.Length && Balance >= Stakes[Losses] ? Stakes[Losses] : null;

    public BinaryEntry? Enter(string symbol, string direction, DateTime time, decimal price)
    {
        if (Open != null || NextStake is not decimal stake || time < Last?.Entry.DueUtc ||
            direction is not ("LONG" or "SHORT") || price <= 0) return null;
        return Open = new(symbol, direction, time, price, Losses + 1, stake);
    }

    public BinaryResult Settle(DateTime time, decimal exit)
    {
        if (Open is not { } trade || time != trade.DueUtc || exit <= 0)
            throw new InvalidOperationException("Exact expiry price required.");
        var change = (exit - trade.Price) * (trade.Direction == "LONG" ? 1 : -1);
        var profit = change switch
        {
            > 0 => Math.Round(trade.Stake * 0.92m, 2, MidpointRounding.AwayFromZero),
            < 0 => -trade.Stake,
            _ => 0m
        };
        if (profit != 0) Losses = profit < 0 ? Losses + 1 : 0;
        MaximumLosses = Math.Max(MaximumLosses, Losses);
        Balance += profit;
        Open = null;
        return Last = new(trade, exit, profit, Balance);
    }
}
