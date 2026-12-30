using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Mail.Template;
using Configuration.DomainService.Mail.Template.Services;
using Configuration.DomainService.Mail.Template.Transfer;
using Configuration.DomainService.Shared.Services;
using FluentAssertions;
using Moq;

namespace Configuration.DomainService.Tests.Services.Transfer;

/// <summary>Mail templates in a transfer file (story #258): export with configuration names, name + language keys, checks, writes.</summary>
public sealed class MailTemplateTransferItemsTests
{
    private readonly Mock<IMailTemplateService> _templates = new();
    private readonly Mock<IConfigurationRepository> _configurations = new();
    private readonly List<EmailTemplate> _here = [];
    private readonly List<SaveMailTemplateRequest> _saved = [];

    public MailTemplateTransferItemsTests()
    {
        _configurations.Setup(c => c.GetAllMailConfigurationsAsync("default")).ReturnsAsync(
        [
            new MailServerConfiguration { ItemId = "c1", Name = "Main SMTP" },
            new MailServerConfiguration { ItemId = "c2", Name = "Inbox", IsInbound = true },
        ]);
        _here.Add(new EmailTemplate
        {
            ItemId = "t1",
            Name = "Welcome",
            Language = "en-US",
            TemplateSubject = "Hello",
            TemplateBody = "<p>Hi</p>",
            JsonContent = "[1]",
            ImageId = "file-1",
            ImageUrl = "https://cdn/x.png",
            MailConfigurationId = "c1",
            CreatedFromDefault = true,
        });
        _here.Add(new EmailTemplate { ItemId = "t2", Name = "Welcome", Language = "de-DE", TemplateSubject = "Hallo", MailConfigurationId = "" });
        _templates.Setup(t => t.GetAllTemplatesAsync(It.IsAny<GetAllMailTemplatesRequest>()))
            .ReturnsAsync((GetAllMailTemplatesRequest r) => new GetAllMailTemplatesResponse
            {
                Templates = [.. _here.Skip((r.PageNumber - 1) * r.PageSize).Take(r.PageSize)],
                TotalCount = _here.Count,
            });
        _templates.Setup(t => t.SaveTemplateAsync(It.IsAny<SaveMailTemplateRequest>()))
            .Callback<SaveMailTemplateRequest>(_saved.Add)
            .ReturnsAsync(new BaseMutationResponse { IsSuccess = true, ItemId = "new-id" });
    }

    private MailTemplateTransferItems Sut() => new(_templates.Object, _configurations.Object);

    [Fact]
    public async Task Export_writes_each_template_with_its_configuration_by_name_and_no_ids()
    {
        var items = await Sut().ExportAsync(null, CancellationToken.None);

        items[0].ToJsonString().Should().Be(
            """{"name":"Welcome","language":"en-US","templateSubject":"Hello","templateBody":"\u003Cp\u003EHi\u003C/p\u003E","jsonContent":"[1]","imageUrl":"https://cdn/x.png","mailConfiguration":"Main SMTP"}""");
        items[1].ToJsonString().Should().Be("""{"name":"Welcome","language":"de-DE","templateSubject":"Hallo"}""");
    }

    [Fact]
    public async Task Export_reads_every_page()
    {
        for (var i = 0; i < 600; i++) _here.Add(new EmailTemplate { ItemId = $"x{i}", Name = $"T{i}", TemplateSubject = "s" });

        (await Sut().ExportAsync(null, CancellationToken.None)).Should().HaveCount(602);
    }

    [Fact]
    public async Task Export_of_an_unknown_id_is_item_not_found()
    {
        var act = () => Sut().ExportAsync(["t1", "nope"], CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ItemNotFound);
    }

    [Fact]
    public async Task Keys_are_the_exact_name_and_language()
    {
        var sut = Sut();
        var english = sut.KeyOf(new JsonObject { ["name"] = "Welcome", ["language"] = "en-US" })!;

        sut.KeyOf(new JsonObject { ["name"] = " " }).Should().BeNull();
        sut.NameOf(new JsonObject { ["name"] = "Welcome", ["language"] = "en-US" }).Should().Be("Welcome (en-US)");
        (await sut.FindAsync([english], CancellationToken.None)).Single().Id.Should().Be("t1");
        (await sut.FindAsync([sut.KeyOf(new JsonObject { ["name"] = "welcome", ["language"] = "en-US" })!], CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_template_naming_a_configuration_not_here_is_blocked()
    {
        var reviews = new[]
        {
            new TransferItemReview(0, new JsonObject { ["name"] = "A", ["mailConfiguration"] = "main smtp" }, "A", null),
            new TransferItemReview(1, new JsonObject { ["name"] = "B", ["mailConfiguration"] = "Inbox" }, "B", null),
        };

        await Sut().CheckAsync(reviews, CancellationToken.None);

        reviews[0].IsBlocked.Should().BeFalse();
        reviews[1].BlockedCode.Should().Be(DataTransferCodes.ReferenceMissing);
        reviews[1].BlockedValues!["kind"]!.GetValue<string>().Should().Be("mailConfiguration");
    }

    [Fact]
    public async Task Create_saves_every_field_with_the_configuration_id_in_the_callers_organization()
    {
        var id = await Sut().CreateAsync(
            new JsonObject { ["name"] = "Reset", ["language"] = "en-US", ["templateSubject"] = "Reset", ["mailConfiguration"] = "Main SMTP" },
            CancellationToken.None);

        id.Should().Be("new-id");
        var saved = _saved.Single();
        saved.ItemId.Should().BeNull();
        saved.OrganizationId.Should().BeNull();
        saved.MailConfigurationId.Should().Be("c1");
        saved.TemplateBody.Should().BeEmpty();
        saved.ImageUrl.Should().BeEmpty();
        saved.ImageId.Should().BeNull();
    }

    [Fact]
    public async Task Update_saves_over_the_found_template_and_clears_the_configuration_the_file_lacks()
    {
        var sut = Sut();
        var found = (await sut.FindAsync([sut.KeyOf(new JsonObject { ["name"] = "Welcome", ["language"] = "en-US" })!], CancellationToken.None)).Single();

        await sut.UpdateAsync(found, new JsonObject { ["name"] = "Welcome", ["language"] = "en-US", ["templateSubject"] = "New" }, CancellationToken.None);

        _saved.Single().ItemId.Should().Be("t1");
        _saved.Single().TemplateSubject.Should().Be("New");
        _saved.Single().MailConfigurationId.Should().BeEmpty();
    }

    [Fact]
    public async Task A_save_the_service_refuses_is_a_validation_failure_naming_the_field()
    {
        _templates.Setup(t => t.SaveTemplateAsync(It.IsAny<SaveMailTemplateRequest>()))
            .ReturnsAsync(new BaseMutationResponse { IsSuccess = false, Errors = new Dictionary<string, string> { ["TemplateSubject"] = "Subject is required." } });

        var act = () => Sut().CreateAsync(new JsonObject { ["name"] = "Reset" }, CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Values!["field"].Should().Be("templateSubject");
    }
}
