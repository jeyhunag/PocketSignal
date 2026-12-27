using System.Text;
using PocketSignal.Api.Models.Binary;

namespace PocketSignal.Api.Services.Stats;

public static class SignalMessageFormatter
{
    public static string Format(SmartTradeSignal signal)
    {
        var sb = new StringBuilder();

        sb.AppendLine($"BINARY | {signal.StrategyName} | {signal.Timeframe}");
        if (signal.Direction == "WAIT")
        {
            sb.AppendLine($"{signal.Symbol} WAIT");
            return sb.ToString();
        }

        sb.AppendLine($"🚨 {signal.Symbol} {signal.Direction} | {signal.Grade} | {signal.ExpiryMinutes} dəqiqə");
        if (signal.LastClose > 0)
            sb.AppendLine($"Close: {signal.LastClose:0.#####}");
        sb.AppendLine();

        if (signal.ValidForSeconds > 0)
        {
            sb.AppendLine($"Valid: {signal.ValidForSeconds} saniyə");
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(signal.InvalidIf))
        {
            sb.AppendLine("Invalid if:");
            sb.AppendLine(signal.InvalidIf);
        }

        return sb.ToString();
    }
}
