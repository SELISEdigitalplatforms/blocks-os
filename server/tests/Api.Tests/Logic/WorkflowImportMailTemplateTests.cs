using Api.Composition.Logic;
using Blocks.Genesis.Entities.Os;
using FluentAssertions;
using Mail.DomainService.Mails;
using Mail.DomainService.Template;
using Mail.DomainService.Template.Services;
using Moq;

namespace Api.Tests.Logic;

/// <summary>
/// The import's mail template check sends the name as it is: the template search escapes it, and a name escaped twice
/// (any name with a space) would be reported as missing.
/// </summary>
public class WorkflowImportMailTemplateTests
{
    [Fact]
    public async Task The_name_is_sent_as_plain_text_and_only_the_exact_name_counts()
    {
        string[] stored = ["Welcome Mail", "Sales (Q3) copy"];
        var searches = new List<string?>();
        var templates = new Mock<ITemplateService>();
        templates.Setup(t => t.GetAllTemplatesAsync(It.IsAny<GetAllTemplates>()))
            .Callback((GetAllTemplates request) => searches.Add(request.SearchKey))
            .ReturnsAsync((GetAllTemplates request) => new GetAllTemplatesResponse
            {
                Templates = [.. stored.Where(n => n.Contains(request.SearchKey!, StringComparison.OrdinalIgnoreCase)).Select(n => new EmailTemplate { Name = n })],
            });
        var reader = new WorkflowImportTargetReader(null!, null!, null!, null!, null!, null!, templates.Object, null!, null!, null!, null!);

        var existing = await reader.ExistingMailTemplatesAsync(["Welcome Mail", "Sales (Q3)"], CancellationToken.None);

        existing.Should().BeEquivalentTo("Welcome Mail");
        searches.Should().BeEquivalentTo("Welcome Mail", "Sales (Q3)");
    }
}
