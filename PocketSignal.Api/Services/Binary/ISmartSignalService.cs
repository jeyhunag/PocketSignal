using PocketSignal.Api.Models.Binary;

namespace PocketSignal.Api.Services.Binary;

public interface ISmartSignalService
{
    Task<List<SmartTradeSignal>> AnalyzeAllAsync(string symbol, string timeframe, CancellationToken cancellationToken);

    Task<SmartTradeSignal> AnalyzeAsync(
        string symbol,
        string timeframe = "15min",
        CancellationToken cancellationToken = default);
}
