using FluentAssertions;
using Localization.DomainService.Services.Import;
using Localization.DomainService.Shared.Events;
using Localization.Worker.Consumers;
using Moq;
using Xunit;

namespace Workers.Tests.LocalizationHost
{
    /// <summary>#305 §6.4: the consumer hands each review analysis to the analysis service, which carries its outcome.</summary>
    public class UilmImportAnalysisEventConsumerTests
    {
        [Fact]
        public async Task The_event_is_analysed_once()
        {
            var service = new Mock<IUilmImportAnalysisService>();
            var evt = new UilmImportAnalysisEvent { ReviewId = "r1", FileId = "f1", ProjectKey = "p1", CreatedBy = "u1" };

            await new UilmImportAnalysisEventConsumer(service.Object).Consume(evt);

            service.Verify(s => s.AnalyseAsync(evt, It.IsAny<CancellationToken>()), Times.Once);
            service.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task A_missing_event_is_refused()
        {
            var consume = () => new UilmImportAnalysisEventConsumer(new Mock<IUilmImportAnalysisService>().Object).Consume(null!);

            await consume.Should().ThrowAsync<ArgumentNullException>();
        }
    }
}
