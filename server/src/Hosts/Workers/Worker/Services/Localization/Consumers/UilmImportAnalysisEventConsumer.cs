using Blocks.Genesis;
using Localization.DomainService.Services.Import;
using Localization.DomainService.Shared.Events;

namespace Localization.Worker.Consumers
{
    /// <summary>
    /// Analyses the file of a review in the background (spec #305 §6.4), behind its own heavy-job gate
    /// (<c>UilmImportAnalysis</c>). The review carries the outcome; the analysis never throws (A7).
    /// </summary>
    public class UilmImportAnalysisEventConsumer : IConsumer<UilmImportAnalysisEvent>
    {
        private readonly IUilmImportAnalysisService _analysisService;

        public UilmImportAnalysisEventConsumer(IUilmImportAnalysisService analysisService)
        {
            _analysisService = analysisService;
        }

        public Task Consume(UilmImportAnalysisEvent @event)
        {
            ArgumentNullException.ThrowIfNull(@event);
            return _analysisService.AnalyseAsync(@event);
        }
    }
}
