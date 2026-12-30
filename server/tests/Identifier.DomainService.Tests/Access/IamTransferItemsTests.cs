using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using FluentAssertions;
using Identifier.DomainService.Access.Transfer;
using Moq;

namespace Identifier.DomainService.Tests.Access;

/// <summary>IAM roles and permissions in a transfer file (story #258): add only, built-in permissions not out, names resolved.</summary>
public sealed class IamTransferItemsTests
{
    private readonly Mock<IIamTransferClient> _iam = new();
    private readonly List<IamTransferPermission> _permissions =
    [
        Permission("p1", "users.read", builtIn: true),
        Permission("p2", "reports.read", builtIn: false),
    ];

    private readonly Dictionary<string, List<string>> _rolePermissions = new(StringComparer.Ordinal)
    {
        ["admin"] = ["users.read"],
        ["analyst"] = ["reports.read", "users.read"],
    };

    private readonly List<(string Slug, IReadOnlyCollection<string> Ids, string? Org)> _added = [];
    private readonly List<IamTransferPermission> _createdPermissions = [];
    private readonly List<(string Id, string Name, string? Description)> _updatedRoles = [];
    private readonly List<(string Name, string Slug, string? Description)> _createdRoles = [];

    public IamTransferItemsTests()
    {
        _iam.Setup(i => i.GetPermissionsAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(() => [.. _permissions]);
        _iam.Setup(i => i.GetPermissionsAsync(It.IsNotNull<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string slug, CancellationToken _) =>
                [.. _permissions.Where(p => _rolePermissions.TryGetValue(slug, out var names) && names.Contains(p.Name))]);
        _iam.Setup(i => i.GetRolesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new IamTransferRole("r1", "Admin", "admin", "Everything", CreatedFromDefault: true, "default"),
            new IamTransferRole("r2", "Analyst", "analyst", null, CreatedFromDefault: false, "default"),
        ]);
        _iam.Setup(i => i.CreatePermissionAsync(It.IsAny<IamTransferPermission>(), It.IsAny<CancellationToken>()))
            .Callback<IamTransferPermission, CancellationToken>((p, _) =>
            {
                _createdPermissions.Add(p);
                _permissions.Add(p with { ItemId = "p-new" });
            })
            .ReturnsAsync(new IamTransferResult(true, "p-new"));
        _iam.Setup(i => i.CreateRoleAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string?, CancellationToken>((name, slug, description, _) => _createdRoles.Add((name, slug, description)))
            .ReturnsAsync(new IamTransferResult(true, "r-new"));
        _iam.Setup(i => i.UpdateRoleAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string?, CancellationToken>((id, name, description, _) => _updatedRoles.Add((id, name, description)))
            .ReturnsAsync(new IamTransferResult(true, "r2"));
        _iam.Setup(i => i.AddPermissionsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<string, IReadOnlyCollection<string>, string?, CancellationToken>((slug, ids, org, _) => _added.Add((slug, ids, org)))
            .ReturnsAsync(new IamTransferResult(true));
    }

    private static IamTransferPermission Permission(string id, string name, bool builtIn) =>
        new(id, name, $"res::{name}", "Reports", 1, null, ["b", "a"], 0, builtIn);

    private IamTransferItems Sut() => new(_iam.Object);

    [Fact]
    public async Task Export_leaves_out_built_in_permissions_and_writes_roles_with_permission_names()
    {
        var items = await Sut().ExportAsync(null, CancellationToken.None);

        items.Select(i => i.ToJsonString()).Should().Equal(
            """{"kind":"permission","name":"reports.read","resource":"res::reports.read","resourceGroup":"Reports","type":1,"tags":["a","b"],"roles":["analyst"]}""",
            """{"kind":"role","slug":"admin","name":"Admin","description":"Everything","permissions":["users.read"]}""",
            """{"kind":"role","slug":"analyst","name":"Analyst","permissions":["reports.read","users.read"]}""");
    }

    [Fact]
    public async Task A_built_in_permission_here_is_marked_built_in()
    {
        var sut = Sut();

        var found = await sut.FindAsync([sut.KeyOf(new JsonObject { ["kind"] = "permission", ["name"] = "USERS.READ" })!], CancellationToken.None);

        found.Should().ContainSingle().Which.BuiltIn.Should().BeTrue();
    }

    [Fact]
    public async Task A_changed_permission_here_is_not_updated_and_a_role_naming_an_unknown_permission_is_blocked()
    {
        var sut = Sut();
        var reports = (await sut.FindAsync(["permission:reports.read"], CancellationToken.None))[0];
        var changed = (JsonObject)reports.Item.DeepClone();
        changed["description"] = "Other";
        var reviews = new List<TransferItemReview>
        {
            new(0, changed, "permission:reports.read", reports),
            new(1, new JsonObject { ["kind"] = "permission", ["name"] = "orders.read", ["resource"] = "res::orders" }, "permission:orders.read", null),
            new(2, new JsonObject { ["kind"] = "role", ["slug"] = "sales", ["name"] = "Sales", ["permissions"] = new JsonArray("orders.read", "users.read") }, "role:sales", null),
            new(3, new JsonObject { ["kind"] = "role", ["slug"] = "x", ["name"] = "X", ["permissions"] = new JsonArray("ghost") }, "role:x", null),
            new(4, new JsonObject { ["kind"] = "permission", ["name"] = "no.resource" }, "permission:no.resource", null),
        };

        await sut.CheckAsync(reviews, CancellationToken.None);

        reviews[0].BlockedCode.Should().Be(DataTransferCodes.UpdateNotAllowed);
        reviews[1].IsBlocked.Should().BeFalse();
        reviews[2].IsBlocked.Should().BeFalse();
        reviews[3].BlockedCode.Should().Be(DataTransferCodes.ReferenceMissing);
        reviews[3].BlockedValues!["name"]!.GetValue<string>().Should().Be("ghost");
        reviews[4].BlockedCode.Should().Be(DataTransferCodes.ValidationFailed);
    }

    [Fact]
    public void Permissions_are_written_before_roles()
    {
        var sut = Sut();

        sut.OrderOf(new JsonObject { ["kind"] = "permission" }).Should().BeLessThan(sut.OrderOf(new JsonObject { ["kind"] = "role" }));
    }

    [Fact]
    public async Task Create_makes_the_permission_then_a_role_with_it_by_id()
    {
        var sut = Sut();

        await sut.CreateAsync(new JsonObject { ["kind"] = "permission", ["name"] = "orders.read", ["resource"] = "res::orders", ["type"] = 2 }, CancellationToken.None);
        var id = await sut.CreateAsync(new JsonObject { ["kind"] = "role", ["slug"] = "sales", ["name"] = "Sales", ["permissions"] = new JsonArray("orders.read", "users.read") }, CancellationToken.None);

        id.Should().Be("r-new");
        _createdPermissions.Should().ContainSingle().Which.Should().Match<IamTransferPermission>(p => p.Name == "orders.read" && p.Type == 2 && !p.IsBuiltIn);
        var added = _added.Should().ContainSingle().Subject;
        added.Slug.Should().Be("sales");
        added.Ids.Should().BeEquivalentTo(["p-new", "p1"]);
    }

    [Fact]
    public async Task Update_adds_only_the_missing_permissions_and_never_renames_a_built_in_role()
    {
        var sut = Sut();
        var here = await sut.FindAsync(["role:admin", "role:analyst"], CancellationToken.None);

        await sut.UpdateAsync(here.Single(h => h.Id == "r1"), new JsonObject
        {
            ["kind"] = "role", ["slug"] = "admin", ["name"] = "Renamed", ["permissions"] = new JsonArray("reports.read"),
        }, CancellationToken.None);
        await sut.UpdateAsync(here.Single(h => h.Id == "r2"), new JsonObject
        {
            ["kind"] = "role", ["slug"] = "analyst", ["name"] = "Analysts", ["description"] = "Reads", ["permissions"] = new JsonArray("reports.read"),
        }, CancellationToken.None);

        _added.Should().ContainSingle().Which.Should().Match<(string Slug, IReadOnlyCollection<string> Ids, string? Org)>(
            a => a.Slug == "admin" && a.Ids.SequenceEqual(new[] { "p2" }) && a.Org == "default");
        _updatedRoles.Should().ContainSingle().Which.Should().Be(("r2", "Analysts", "Reads"));
        _iam.Verify(i => i.AddPermissionsAsync("analyst", It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_write_iam_refuses_is_a_validation_failure_naming_the_field()
    {
        _iam.Setup(i => i.CreateRoleAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IamTransferResult(false, Errors: new Dictionary<string, string> { ["Slug"] = "taken" }));

        var act = () => Sut().CreateAsync(new JsonObject { ["kind"] = "role", ["slug"] = "s", ["name"] = "S" }, CancellationToken.None);

        var error = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        error.Code.Should().Be(DataTransferCodes.ValidationFailed);
        error.Values!["field"].Should().Be("slug");
    }

    [Fact]
    public async Task A_permission_whose_roles_differ_is_not_blocked_and_one_naming_an_unknown_role_is()
    {
        var sut = Sut();
        var reports = (await sut.FindAsync(["permission:reports.read"], CancellationToken.None))[0];
        var moreRoles = (JsonObject)reports.Item.DeepClone();
        moreRoles["roles"] = new JsonArray("admin", "analyst", "sales");
        var reviews = new List<TransferItemReview>
        {
            new(0, moreRoles, "permission:reports.read", reports),
            new(1, new JsonObject { ["kind"] = "role", ["slug"] = "sales", ["name"] = "Sales", ["permissions"] = new JsonArray() }, "role:sales", null),
            new(2, new JsonObject { ["kind"] = "permission", ["name"] = "orders.read", ["resource"] = "res::orders", ["roles"] = new JsonArray("ghost") }, "permission:orders.read", null),
        };

        await sut.CheckAsync(reviews, CancellationToken.None);

        reviews[0].IsBlocked.Should().BeFalse();
        reviews[1].IsBlocked.Should().BeFalse();
        reviews[2].BlockedCode.Should().Be(DataTransferCodes.ReferenceMissing);
        reviews[2].BlockedValues!["kind"]!.GetValue<string>().Should().Be("role");
        reviews[2].BlockedValues!["name"]!.GetValue<string>().Should().Be("ghost");
    }

    [Fact]
    public async Task Importing_a_permission_creates_its_role_from_the_file_and_adds_it_to_a_role_here()
    {
        var sut = Sut();
        var permission = new JsonObject { ["kind"] = "permission", ["name"] = "orders.read", ["resource"] = "res::orders", ["roles"] = new JsonArray("analyst", "sales") };
        var role = new JsonObject { ["kind"] = "role", ["slug"] = "sales", ["name"] = "Sales", ["description"] = "Sells", ["permissions"] = new JsonArray("orders.read") };
        await sut.CheckAsync([new(0, permission, "permission:orders.read", null), new(1, role, "role:sales", null)], CancellationToken.None);

        await sut.CreateAsync(permission, CancellationToken.None);

        _createdRoles.Should().ContainSingle().Which.Should().Be(("Sales", "sales", "Sells"));
        _added.Select(a => (a.Slug, string.Join(",", a.Ids))).Should().BeEquivalentTo([("analyst", "p-new"), ("sales", "p-new")]);
    }

    [Fact]
    public async Task Importing_a_role_creates_its_permission_from_the_file_when_that_row_was_not_imported()
    {
        var sut = Sut();
        var permission = new JsonObject { ["kind"] = "permission", ["name"] = "orders.read", ["resource"] = "res::orders", ["roles"] = new JsonArray("sales") };
        var role = new JsonObject { ["kind"] = "role", ["slug"] = "sales", ["name"] = "Sales", ["permissions"] = new JsonArray("orders.read", "users.read") };
        await sut.CheckAsync([new(0, permission, "permission:orders.read", null), new(1, role, "role:sales", null)], CancellationToken.None);

        await sut.CreateAsync(role, CancellationToken.None);

        _createdPermissions.Should().ContainSingle().Which.Name.Should().Be("orders.read");
        _createdRoles.Should().ContainSingle();
        _added.Should().ContainSingle().Which.Ids.Should().BeEquivalentTo(["p-new", "p1"]);
    }

    [Fact]
    public async Task A_role_made_by_a_permission_row_is_not_made_again_by_its_own_row()
    {
        var sut = Sut();
        var permission = new JsonObject { ["kind"] = "permission", ["name"] = "orders.read", ["resource"] = "res::orders", ["roles"] = new JsonArray("sales") };
        var role = new JsonObject { ["kind"] = "role", ["slug"] = "sales", ["name"] = "Sales", ["permissions"] = new JsonArray("orders.read", "users.read") };
        await sut.CheckAsync([new(0, permission, "permission:orders.read", null), new(1, role, "role:sales", null)], CancellationToken.None);
        _iam.Setup(i => i.GetPermissionsAsync("sales", It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => [.. _permissions.Where(p => p.Name == "orders.read")]);

        await sut.CreateAsync(permission, CancellationToken.None);
        var id = await sut.CreateAsync(role, CancellationToken.None);

        id.Should().Be("r-new");
        _createdRoles.Should().ContainSingle();
        _createdPermissions.Should().ContainSingle();
        _added.Select(a => string.Join(",", a.Ids)).Should().Equal("p-new", "p1");
    }

    [Fact]
    public async Task Updating_a_permission_here_only_adds_it_to_the_roles_it_is_not_in()
    {
        var sut = Sut();
        var reports = (await sut.FindAsync(["permission:reports.read"], CancellationToken.None))[0];
        var item = (JsonObject)reports.Item.DeepClone();
        item["roles"] = new JsonArray("admin", "analyst");

        await sut.UpdateAsync(reports, item, CancellationToken.None);

        _added.Should().ContainSingle().Which.Should().Match<(string Slug, IReadOnlyCollection<string> Ids, string? Org)>(
            a => a.Slug == "admin" && a.Ids.SequenceEqual(new[] { "p2" }) && a.Org == "default");
        _createdPermissions.Should().BeEmpty();
    }

    [Fact]
    public async Task A_permission_row_reports_the_role_it_made_and_the_role_here_it_changed()
    {
        var sut = Sut();
        var permission = new JsonObject { ["kind"] = "permission", ["name"] = "orders.read", ["resource"] = "res::orders", ["roles"] = new JsonArray("analyst", "sales") };
        var role = new JsonObject { ["kind"] = "role", ["slug"] = "sales", ["name"] = "Sales", ["permissions"] = new JsonArray("orders.read") };
        await sut.CheckAsync([new(0, permission, "permission:orders.read", null), new(1, role, "role:sales", null)], CancellationToken.None);

        await sut.CreateAsync(permission, CancellationToken.None);

        sut.WrittenByOtherRow("role:sales").Should().Be(new TransferWrittenByOtherRow("r-new", Created: true));
        sut.WrittenByOtherRow("role:analyst").Should().Be(new TransferWrittenByOtherRow("r2", Created: false));
        sut.WrittenByOtherRow("permission:orders.read").Should().BeNull();
    }

    [Fact]
    public async Task A_role_made_by_a_role_row_reports_the_permission_it_made()
    {
        var sut = Sut();
        var role = new JsonObject { ["kind"] = "role", ["slug"] = "sales", ["name"] = "Sales", ["permissions"] = new JsonArray("audit.read") };
        var audit = new JsonObject { ["kind"] = "permission", ["name"] = "audit.read", ["resource"] = "res::audit" };
        await sut.CheckAsync([new(0, audit, "permission:audit.read", null), new(1, role, "role:sales", null)], CancellationToken.None);

        await sut.CreateAsync(role, CancellationToken.None);

        sut.WrittenByOtherRow("permission:audit.read").Should().Be(new TransferWrittenByOtherRow("p-new", Created: true));
    }

    [Fact]
    public async Task A_permission_naming_a_role_slug_two_roles_here_have_is_blocked_as_ambiguous()
    {
        _iam.Setup(i => i.GetRolesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new IamTransferRole("r1", "Admin", "admin", null, CreatedFromDefault: true, "org-1"),
            new IamTransferRole("r3", "Admin", "admin", null, CreatedFromDefault: true, "org-2"),
            new IamTransferRole("r2", "Analyst", "analyst", null, CreatedFromDefault: false, "org-1"),
        ]);
        var sut = Sut();
        var permission = new JsonObject { ["kind"] = "permission", ["name"] = "orders.read", ["resource"] = "res::orders", ["roles"] = new JsonArray("analyst", "admin") };
        var review = new TransferItemReview(0, permission, "permission:orders.read", null);

        await sut.CheckAsync([review], CancellationToken.None);
        var act = () => sut.CreateAsync(permission, CancellationToken.None);

        review.BlockedCode.Should().Be(DataTransferCodes.AmbiguousMatch);
        review.BlockedValues!["kind"]!.GetValue<string>().Should().Be("role");
        review.BlockedValues!["name"]!.GetValue<string>().Should().Be("admin");
        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.AmbiguousMatch);
    }
}
