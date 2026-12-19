using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis.Entities.Os;
using Configuration.DomainService.Integration.Services;
using Configuration.DomainService.Integration.Transfer;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Configuration.DomainService.Tests.Services.Transfer;

/// <summary>Integration connections in a transfer file (story #258): export only, no credential or ids out.</summary>
public sealed class IntegrationTransferItemsTests
{
    private readonly Mock<IIntegrationRepository> _connections = new();

    public IntegrationTransferItemsTests()
    {
        _connections.Setup(c => c.GetConnectionsAsync()).ReturnsAsync(
        [
            new IntegrationSetup
            {
                ItemId = "c1", ConnectionName = "Shop", TemplateKey = "wordpress", TemplateDisplayName = "WordPress", TemplateAccessLevel = "full",
                RoleId = "r1", RoleSlug = "wp", ClientCredentialId = "cred-1", Source = "manual", Status = "active", CreatedBy = "u1",
            },
            new IntegrationSetup { ItemId = "c2", ConnectionName = "", TemplateKey = "old", ClientCredentialId = "cred-2", Status = "revoked" },
        ]);
    }

    private IntegrationTransferItems Sut() => new(_connections.Object);

    [Fact]
    public void The_area_is_export_only_and_registers_no_import()
    {
        new IntegrationTransferArea().Kind.Should().Be(TransferAreaKind.ExportOnly);

        var services = new ServiceCollection().AddNameKeyTransfer<IntegrationTransferArea, IntegrationTransferItems>();

        services.Should().ContainSingle(d => d.ServiceType == typeof(ITransferExportHandler));
        services.Should().NotContain(d => d.ServiceType == typeof(ITransferImportPreviewer) || d.ServiceType == typeof(ITransferImportHandler));
    }

    [Fact]
    public async Task Export_writes_the_connection_without_credential_ids_or_users()
    {
        var items = await Sut().ExportAsync(null, CancellationToken.None);

        items[0].ToJsonString().Should().Be(
            """{"connectionName":"Shop","templateKey":"wordpress","templateDisplayName":"WordPress","templateAccessLevel":"full","roleSlug":"wp","source":"manual","status":"active"}""");
        items[1].ToJsonString().Should().Be("""{"connectionName":"Legacy connection","templateKey":"old","source":"manual","status":"revoked"}""");
        items.Select(i => i.ToJsonString()).Should().NotContain(s => s.Contains("cred-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Export_of_an_unknown_id_is_item_not_found()
    {
        var act = () => Sut().ExportAsync(["nope"], CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ItemNotFound);
    }

    [Fact]
    public async Task Names_match_in_any_case()
    {
        var sut = Sut();

        (await sut.FindAsync([sut.KeyOf(new JsonObject { ["connectionName"] = " shop " })!], CancellationToken.None))
            .Should().ContainSingle().Which.Id.Should().Be("c1");
    }
}
