using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using FluentAssertions;
using Identifier.DomainService.Access.History;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Entities;
using Identifier.DomainService.People;
using Identifier.DomainService.Projects;
using Identifier.DomainService.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Os.Worker.Consumers.Identifier;

namespace Workers.Tests.OsHost;

/// <summary>
/// SPEC38 §6.2: rows the Worker creates for a person who had no account write one "Invited" entry with the one who asked
/// for the invitation, and none when no row is created.
/// </summary>
public sealed class AccessHistoryWorkerTests
{
    private readonly Mock<IPeopleRepository> _people = new();
    private readonly Mock<IProjectRepository> _projects = new();
    private readonly Mock<ICacheClient> _cache = new();
    private readonly List<ProjectAccessAudit> _written = [];

    public AccessHistoryWorkerTests()
    {
        var tenant = new Tenant
        {
            TenantId = "t1",
            TenantGroupId = "grp",
            Name = "Proj",
            DbConnectionString = "mongodb://x",
            JwtTokenParameters = new JwtTokenParameters { IssueDate = DateTime.UtcNow, PrivateCertificatePassword = "p" },
            Applications = [],
        };
        _people.Setup(p => p.GetProjectByIdAsync("t1")).ReturnsAsync(tenant);
        _people.Setup(p => p.GetUserByIdAsync("u1")).ReturnsAsync(new User { ItemId = "u1", Email = "leo@x.com" });
        _people.Setup(p => p.InsertPeoplesAsync(It.IsAny<List<ProjectPeople>>())).ReturnsAsync(true);
        _people.Setup(p => p.InsertAccessAuditsAsync(It.IsAny<IReadOnlyCollection<ProjectAccessAudit>>()))
            .Callback((IReadOnlyCollection<ProjectAccessAudit> entries) => _written.AddRange(entries))
            .Returns(Task.CompletedTask);
        _people.Setup(p => p.GetRootUsersByIdsAsync(It.IsAny<IReadOnlyCollection<string>>())).ReturnsAsync([]);
        _projects.Setup(p => p.GetProjectIdsByGroupId("grp")).ReturnsAsync(["t1"]);
        _cache.Setup(c => c.AddStringValueAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>())).ReturnsAsync(true);
    }

    private CreateUserByEmailPostConsumer Consumer()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FrontendRuntime:BLOCKS_OS_URL"] = "https://console.blocks.dev",
        }).Build();
        var service = new PeopleService(
            Mock.Of<ILogger<PeopleService>>(), _people.Object,
            new PeopleInvitationMessenger(Mock.Of<ILogger<PeopleInvitationMessenger>>(), Mock.Of<IMessageClient>(), configuration),
            _cache.Object, _projects.Object, Mock.Of<ITenants>(), TestTenantDbKeys.NoKey(),
            accessHistory: new ProjectAccessHistory(_people.Object));
        return new CreateUserByEmailPostConsumer(service);
    }

    private static CreateUserByEmailPostEvent Event() => new()
    {
        UserId = "u1",
        TenantId = "t1",
        Key = "k1",
        RequestedByUserId = "mira",
        EventType = IdentifierConstants.ProjectPeopleInvitationMailPurpose,
    };

    [Fact]
    public async Task The_event_for_a_new_account_writes_one_entry_with_the_inviter()
    {
        _people.Setup(p => p.GetProjectPeoplesAsync("u1", It.IsAny<List<string>>())).ReturnsAsync([]);

        await Consumer().Consume(Event());

        var entry = _written.Should().ContainSingle().Subject;
        entry.Kind.Should().Be(ProjectAccessChangeKinds.Invited);
        entry.TenantGroupId.Should().Be("grp");
        entry.ChangedBy!.UserId.Should().Be("mira");
        entry.Environments.Single().TenantId.Should().Be("t1");
    }

    [Fact]
    public async Task No_row_created_writes_no_entry()
    {
        _people.Setup(p => p.GetProjectPeoplesAsync("u1", It.IsAny<List<string>>()))
            .ReturnsAsync([new ProjectPeople { ItemId = "r1", UserId = "u1", TenantId = "t1" }]);

        await Consumer().Consume(Event());

        _written.Should().BeEmpty();
    }

    [Fact]
    public void The_worker_host_gives_the_people_service_the_history()
    {
        using var host = WorkerHostFactory.BuildFor<global::Worker.Program>();

        // Resolving needs the database handles Genesis registers when the worker starts; the registration is what counts.
        // The Worker runs the shared registrations more than once, as for every other identifier service.
        host.Services.Where(d => d.ServiceType == typeof(IProjectAccessHistory)).Should().NotBeEmpty()
            .And.OnlyContain(d => d.ImplementationType == typeof(ProjectAccessHistory) && d.Lifetime == ServiceLifetime.Singleton);
        host.Services.Should().Contain(d => d.ServiceType == typeof(IPeopleService));
    }
}
