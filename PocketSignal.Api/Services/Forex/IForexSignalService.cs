using PocketSignal.Api.Models.Forex;

namespace PocketSignal.Api.Services.Forex;

public interface IForexSignalService
{
    Task<List<ForexTradeSignal>> AnalyzeAllAsync(string symbol, string timeframe, CancellationToken cancellationToken);

    Task<ForexTradeSignal> AnalyzeAsync(
        string symbol,
        string timeframe = "15min",
        CancellationToken cancellationToken = default);
}
