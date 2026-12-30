using System.Text.Json.Serialization;

namespace PocketSignal.Api.Services.Backtest;

/// <summary>One instance per account. Apply closes in UTC order, net of costs.</summary>
public sealed class PortfolioRiskGuard(decimal initialBalance = 300m)
{
    [JsonConstructor]
    public PortfolioRiskGuard() : this(300m) { }

    [JsonInclude] private DateTime? _day;
    [JsonInclude] private int _lossesSinceCooldown;
    [JsonInclude] public decimal Balance { get; private set; } = initialBalance;
    [JsonInclude] public decimal DayStartBalance { get; private set; } = initialBalance;
    [JsonInclude] public decimal ClosedLosses { get; private set; }
    [JsonInclude] public DateTime CooldownUntilUtc { get; private set; }
    public decimal RiskAmount => Math.Clamp(Balance * 0.02m, 0m, 5m);

    public bool CanEnter(DateTime utc)
    {
        RollDay(utc);
        return Balance > 0 && ClosedLosses < DayStartBalance * 0.06m && utc >= CooldownUntilUtc;
    }

    public void RecordClose(DateTime utc, decimal netPnl)
    {
        RollDay(utc);
        Balance += netPnl;
        if (netPnl >= 0)
        {
            _lossesSinceCooldown = 0;
            return;
        }

        ClosedLosses -= netPnl;
        if (++_lossesSinceCooldown == 3)
        {
            CooldownUntilUtc = utc.AddHours(2);
            _lossesSinceCooldown = 0;
        }
    }

    public decimal RequiredMargin(decimal entry, decimal stop) =>
        entry * RiskAmount / Math.Abs(entry - stop) / 500m;

    public const decimal MaxMargin = 15m;

    private void RollDay(DateTime utc)
    {
        if (_day == utc.Date) return;
        _day = utc.Date;
        DayStartBalance = Balance;
        ClosedLosses = 0;
    }
}
