using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.Genesis.Entities.Data;
using Configuration.DomainService.DataGateway.RequestModel;
using Configuration.DomainService.DataGateway.ResponseModel;
using Configuration.DomainService.DataGateway.Services;
using Configuration.DomainService.DataGateway.Transfer;
using FluentAssertions;
using Moq;

namespace Configuration.DomainService.Tests.Services.Transfer;

/// <summary>Platform data access in a transfer file (story #258): schema levels and policies by name, schemas only updated.</summary>
public sealed class PlatformDataAccessTransferItemsTests
{
    private readonly Mock<IPlatformDataAccessService> _service = new();
    private readonly List<(SavePlatformPolicyRequest Request, string? ItemId)> _savedPolicies = [];
    private readonly List<ConfigurePlatformAccessRequest> _configured = [];

    public PlatformDataAccessTransferItemsTests()
    {
        _service.Setup(s => s.GetSchemasAsync(It.IsAny<CancellationToken>())).ReturnsAsync(PlatformDataAccessResult.Ok(new[]
        {
            new { id = "s1", SchemaName = "User", readAccessLevel = (int)SchemaAccessLevel.Custom, writeAccessLevel = 0, editAccessLevel = 0, deleteAccessLevel = 0, fields = Array.Empty<object>() },
            new { id = "s2", SchemaName = "Role", readAccessLevel = 0, writeAccessLevel = 0, editAccessLevel = 0, deleteAccessLevel = 0, fields = Array.Empty<object>() },
        }));
        _service.Setup(s => s.GetPoliciesAsync("s1", It.IsAny<CancellationToken>())).ReturnsAsync(PlatformDataAccessResult.Ok(new[]
        {
            new
            {
                ItemId = "p1", PolicyName = "Own rows", PolicyDescription = "", PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ,
                entityName = "User", SchemaId = "s1", FieldNames = Array.Empty<string>(), RuleGroup = new PolicyRuleGroup(), Priority = 2, IsAllowPolicy = true,
                projectKey = "",
            },
        }));
        _service.Setup(s => s.GetPoliciesAsync("s2", It.IsAny<CancellationToken>())).ReturnsAsync(PlatformDataAccessResult.Ok(Array.Empty<object>()));
        _service.Setup(s => s.SavePolicyAsync(It.IsAny<SavePlatformPolicyRequest>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<SavePlatformPolicyRequest, string?, CancellationToken>((r, id, _) => _savedPolicies.Add((r, id)))
            .ReturnsAsync((SavePlatformPolicyRequest _, string? id, CancellationToken _) => PlatformDataAccessResult.Ok(new { acknowledged = true, itemId = id ?? "new-p" }));
        _service.Setup(s => s.ConfigureAsync(It.IsAny<ConfigurePlatformAccessRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ConfigurePlatformAccessRequest, CancellationToken>((r, _) => _configured.Add(r))
            .ReturnsAsync(PlatformDataAccessResult.Ok(new { acknowledged = true }));
    }

    private PlatformDataAccessTransferItems Sut() => new(_service.Object);

    [Fact]
    public async Task Export_writes_schema_levels_by_name_and_policies_without_ids()
    {
        var items = await Sut().ExportAsync(["s1", "p1"], CancellationToken.None);

        var schema = items[0];
        schema.Select(p => p.Key).Should().Equal("kind", "schemaName", "readAccessLevel", "writeAccessLevel", "editAccessLevel", "deleteAccessLevel");
        schema["schemaName"]!.GetValue<string>().Should().Be("User");
        schema["readAccessLevel"]!.GetValue<string>().Should().Be(nameof(SchemaAccessLevel.Custom));
        schema["writeAccessLevel"]!.GetValue<string>().Should().Be(((SchemaAccessLevel)0).ToString());
        var policy = items[1];
        policy["kind"]!.GetValue<string>().Should().Be("policy");
        policy["schemaName"]!.GetValue<string>().Should().Be("User");
        policy["policyName"]!.GetValue<string>().Should().Be("Own rows");
        policy["operation"]!.GetValue<string>().Should().Be("READ");
        policy["policyType"]!.GetValue<string>().Should().Be("RLS");
        policy["priority"]!.GetValue<int>().Should().Be(2);
        policy.ContainsKey("itemId").Should().BeFalse();
        policy.ContainsKey("schemaId").Should().BeFalse();
        policy.ContainsKey("description").Should().BeFalse();
        policy.ContainsKey("fieldNames").Should().BeFalse();
    }

    [Fact]
    public async Task Export_of_an_unknown_id_is_item_not_found()
    {
        var act = () => Sut().ExportAsync(["nope"], CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ItemNotFound);
    }

    [Fact]
    public async Task Keys_carry_the_kind_and_match_in_any_case()
    {
        var sut = Sut();
        var policyKey = sut.KeyOf(new JsonObject { ["kind"] = "policy", ["schemaName"] = "user", ["policyName"] = "own rows" });
        var schemaKey = sut.KeyOf(new JsonObject { ["kind"] = "schema", ["schemaName"] = "ROLE" });

        var found = await sut.FindAsync([policyKey!, schemaKey!], CancellationToken.None);

        found.Select(f => f.Id).Should().BeEquivalentTo(["p1", "s2"]);
        sut.KeyOf(new JsonObject { ["kind"] = "other", ["schemaName"] = "User" }).Should().BeNull();
    }

    [Fact]
    public async Task A_schema_not_here_or_a_policy_on_one_is_blocked()
    {
        var reviews = new List<TransferItemReview>
        {
            new(0, Schema("Ghost", "Public"), "schema:Ghost", null),
            new(1, Policy("Ghost", "Any"), "policy:Ghost/Any", null),
            new(2, Policy("Role", "New"), "policy:Role/New", null),
        };

        await Sut().CheckAsync(reviews, CancellationToken.None);

        reviews[0].BlockedCode.Should().Be(DataTransferCodes.NotFoundHere);
        reviews[1].BlockedCode.Should().Be(DataTransferCodes.ReferenceMissing);
        reviews[1].BlockedValues!["name"]!.GetValue<string>().Should().Be("Ghost");
        reviews[2].IsBlocked.Should().BeFalse();
    }

    [Fact]
    public void Policies_are_written_before_schemas()
    {
        var sut = Sut();

        sut.OrderOf(Policy("User", "x")).Should().BeLessThan(sut.OrderOf(Schema("User", "Public")));
    }

    [Fact]
    public async Task Create_saves_the_policy_on_the_schema_of_its_name()
    {
        var id = await Sut().CreateAsync(Policy("Role", "New"), CancellationToken.None);

        id.Should().Be("new-p");
        var (request, itemId) = _savedPolicies.Should().ContainSingle().Subject;
        itemId.Should().BeNull();
        request.SchemaId.Should().Be("s2");
        request.PolicyName.Should().Be("New");
        request.Operation.Should().Be(PolicyOperation.EDIT);
        request.PolicyType.Should().Be(PolicyType.RLS);
    }

    [Fact]
    public async Task Update_of_a_policy_keeps_its_id_and_of_a_schema_sets_only_the_changed_levels()
    {
        var sut = Sut();
        var here = await sut.FindAsync(["policy:User/Own rows", "schema:User"], CancellationToken.None);

        await sut.UpdateAsync(here.Single(h => h.Id == "p1"), Policy("User", "Own rows"), CancellationToken.None);
        var schema = (JsonObject)here.Single(h => h.Id == "s1").Item.DeepClone();
        schema["deleteAccessLevel"] = "Custom";
        await sut.UpdateAsync(here.Single(h => h.Id == "s1"), schema, CancellationToken.None);

        _savedPolicies.Should().ContainSingle().Which.ItemId.Should().Be("p1");
        var configured = _configured.Should().ContainSingle(c => c.Operation == PolicyOperation.DELETE).Subject;
        configured.SchemaId.Should().Be("s1");
        configured.PolicyType.Should().Be(PolicyType.RLS);
        configured.AccessLevel.Should().Be(SchemaAccessLevel.Custom);
    }

    [Fact]
    public async Task A_save_the_service_refuses_is_a_validation_failure_naming_the_field()
    {
        _service.Setup(s => s.SavePolicyAsync(It.IsAny<SavePlatformPolicyRequest>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(PlatformDataAccessResult.Refused("ruleGroup", "bad"));

        var act = () => Sut().CreateAsync(Policy("Role", "New"), CancellationToken.None);

        var error = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        error.Code.Should().Be(DataTransferCodes.ValidationFailed);
        error.Values!["field"].Should().Be("ruleGroup");
    }

    [Fact]
    public async Task Saving_a_row_policy_sets_its_schema_level_back_unless_it_was_custom()
    {
        var sut = Sut();

        await sut.CreateAsync(Policy("Role", "New"), CancellationToken.None);
        var read = Policy("User", "Read");
        read["operation"] = "READ";
        await sut.CreateAsync(read, CancellationToken.None);

        var configured = _configured.Should().ContainSingle().Subject;
        configured.SchemaId.Should().Be("s2");
        configured.Operation.Should().Be(PolicyOperation.EDIT);
        configured.PolicyType.Should().Be(PolicyType.RLS);
        configured.AccessLevel.Should().Be((SchemaAccessLevel)0);
    }

    private static JsonObject Schema(string name, string level) => new()
    {
        ["kind"] = "schema",
        ["schemaName"] = name,
        ["readAccessLevel"] = level,
        ["writeAccessLevel"] = level,
        ["editAccessLevel"] = level,
        ["deleteAccessLevel"] = level,
    };

    private static JsonObject Policy(string schema, string name) => new()
    {
        ["kind"] = "policy",
        ["schemaName"] = schema,
        ["policyName"] = name,
        ["operation"] = "EDIT",
        ["policyType"] = "RLS",
        ["ruleGroup"] = new JsonObject(),
        ["priority"] = 1,
        ["isAllowPolicy"] = true,
    };
}
