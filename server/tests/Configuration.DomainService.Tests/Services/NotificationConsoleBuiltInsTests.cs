using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using Blocks.TestSupport;
using Configuration.DomainService.Notification.Push;
using Configuration.DomainService.Notification.RequestModel;
using Configuration.DomainService.Notification.ResponseModel;
using Configuration.DomainService.Notification.Services;
using Configuration.DomainService.Shared.Services;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Configuration.DomainService.Tests.Services
{
    /// <summary>
    /// os <c>Notification/Gets</c> with <c>includeConsoleBuiltIns</c> (#113): a console caller gets the root's built-in
    /// Console configs after its own page 0; every other call is answered exactly as before.
    /// </summary>
    public class NotificationConsoleBuiltInsTests
    {
        private const string Root = "root-tenant";
        private const string Project = "project-tenant";
        private const string Warning = "Console notification configs not listed. ErrorType=";

        private readonly Mock<IConfigurationRepository> _repo = new(MockBehavior.Strict);
        private readonly Mock<ITenants> _tenants = new(MockBehavior.Strict);
        private readonly Mock<IConsoleNotificationConfigReader> _reader = new(MockBehavior.Strict);
        private readonly RecordingLogger<ConfigurationService> _logger = new();
        private readonly Tenant _rootTenant = NewTenant(Root, isRoot: true);

        public NotificationConsoleBuiltInsTests()
        {
            _tenants.Setup(t => t.GetTenantByID(Root)).Returns(_rootTenant);
            _tenants.Setup(t => t.GetTenantByID(Project)).Returns(NewTenant(Project, isRoot: false));
        }

        private ConfigurationService Service() => new(
            _repo.Object,
            Mock.Of<IValidator<SaveNotificationConfigurationRequest>>(),
            Mock.Of<IMessageClient>(),
            _tenants.Object,
            Mock.Of<INotificationAudienceGrantGuard>(),
            new NotificationPushOptionsService(
                new NotificationPushOptionsRepository(new InMemoryKeyValueStore()),
                NullLogger<NotificationPushOptionsService>.Instance),
            _reader.Object,
            _logger);

        private static Tenant NewTenant(string id, bool isRoot) => new()
        {
            TenantId = id,
            IsRootTenant = isRoot,
            DBName = id + "-db",
            DbConnectionString = "mongodb://localhost/test",
            JwtTokenParameters = new JwtTokenParameters { IssueDate = DateTime.UtcNow, PrivateCertificatePassword = string.Empty }
        };

        private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static NotificationConfiguration Config(
            string name,
            string? notifyMethod = null,
            NotificationScope scope = NotificationScope.Console,
            bool builtIn = true,
            int day = 0) => new()
        {
            ItemId = "id-" + name,
            Name = name,
            NotifyMethod = notifyMethod ?? name,
            Scope = scope,
            IsBuiltIn = builtIn,
            CreatedDate = T0.AddDays(day)
        };

        /// <summary>Project P's 16 own App/Both rows (example setup).</summary>
        private static List<NotificationConfiguration> ProjectRows() =>
            Enumerable.Range(1, 16)
                .Select(i => Config($"own-{i:00}", scope: i % 2 == 0 ? NotificationScope.App : NotificationScope.Both, day: 100 - i))
                .ToList();

        /// <summary>The root rows of examples 1–3: three built-in Console rows, a built-in App row and a custom Console row.</summary>
        private static List<NotificationConfiguration> RootRows() =>
        [
            Config("schema-import", day: 3),
            Config("schema-export", day: 2),
            Config("user-created", scope: NotificationScope.App, day: 5),
            Config("my-console", builtIn: false, day: 6),
            Config("workflow-import", day: 1),
        ];

        private GetNotificationConfigurationsResponse OwnPage(List<NotificationConfiguration> rows, long? total = null)
        {
            var response = new GetNotificationConfigurationsResponse { Configurations = rows, TotalCount = total ?? rows.Count, IsSuccess = true };
            _repo.Setup(r => r.GetNotificationConfigurationsAsync(It.IsAny<GetNotificationConfigurationsRequest>())).ReturnsAsync(response);
            return response;
        }

        private void RootHolds(params NotificationConfiguration[] rows) =>
            _reader.Setup(r => r.GetAsync(_rootTenant)).ReturnsAsync(rows);

        private static GetNotificationConfigurationsRequest Request(bool flag = true, int page = 0, int pageSize = 100) =>
            new() { Page = page, PageSize = pageSize, IncludeConsoleBuiltIns = flag };

        private static IDisposable ConsoleInProject() =>
            new BlocksTestContext(tenantId: Project, impersonated: true, originalTenantId: Root);

        private static List<string> Names(GetNotificationConfigurationsResponse response) =>
            response.Configurations.Select(c => c.Name).ToList();

        // ---------- happy path ----------

        [Fact]
        public async Task H1_console_caller_in_a_project_gets_its_own_page_first_then_schema_import()
        {
            using var _ = ConsoleInProject();
            var own = ProjectRows();
            OwnPage(own.ToList());
            RootHolds(Config("schema-import"));

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            response.IsSuccess.Should().BeTrue();
            response.Configurations.Take(16).Should().Equal(own);
            response.Configurations.Should().HaveCount(17);
            response.Configurations[16].NotifyMethod.Should().Be("schema-import");
        }

        [Fact]
        public async Task H2_example_1_appends_every_root_built_in_console_row_once_newest_first()
        {
            using var _ = ConsoleInProject();
            var own = ProjectRows();
            OwnPage(own.ToList());
            RootHolds([.. RootRows()]);

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            Names(response).Should().Equal(own.Select(c => c.Name).Concat(["schema-import", "schema-export", "workflow-import"]));
            response.TotalCount.Should().Be(16);
            Names(response).Should().NotContain(["user-created", "my-console"]);
        }

        [Fact]
        public async Task H2_ties_on_created_date_are_ordered_by_name()
        {
            using var _ = ConsoleInProject();
            OwnPage([]);
            RootHolds(Config("b-same", day: 1), Config("a-same", day: 1), Config("c-newer", day: 2));

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            Names(response).Should().Equal("c-newer", "a-same", "b-same");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task H3_C13_without_the_flag_the_answer_is_the_repositorys_and_nothing_else_runs(bool explicitFalse)
        {
            using var _ = ConsoleInProject();
            var expected = OwnPage(ProjectRows());
            var request = explicitFalse ? Request(flag: false) : new GetNotificationConfigurationsRequest { Page = 0, PageSize = 100 };

            var response = await Service().GetNotificationConfigurationsAsync(request);

            response.Should().BeSameAs(expected);
            Names(response).Should().HaveCount(16);
            response.TotalCount.Should().Be(16);
            _tenants.Verify(t => t.GetTenantByID(It.IsAny<string>()), Times.Never);
            _reader.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task H4_total_count_stays_the_own_count_and_appended_rows_are_not_cut_by_page_size()
        {
            using var _ = ConsoleInProject();
            OwnPage([Config("own", scope: NotificationScope.App)], total: 16);
            RootHolds(Config("schema-import", day: 3), Config("schema-export", day: 2), Config("workflow-import", day: 1));

            var response = await Service().GetNotificationConfigurationsAsync(Request(pageSize: 1));

            response.TotalCount.Should().Be(16);
            Names(response).Should().Equal("own", "schema-import", "schema-export", "workflow-import");
        }

        [Theory]
        [InlineData(1)]
        [InlineData(3)]
        public async Task H5_C13_a_later_page_is_todays_page_without_lookup_or_read(int page)
        {
            using var _ = ConsoleInProject();
            var expected = OwnPage(ProjectRows());

            var response = await Service().GetNotificationConfigurationsAsync(Request(page: page));

            response.Should().BeSameAs(expected);
            _tenants.Verify(t => t.GetTenantByID(It.IsAny<string>()), Times.Never);
            _reader.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task H8_root_caller_not_impersonated_gets_its_own_rows_plus_only_unlisted_console_built_ins()
        {
            using var _ = new BlocksTestContext(tenantId: Root);
            OwnPage([Config("schema-import", day: 9), Config("root-custom", builtIn: false, day: 8)]);
            // The reader's answer when the root tenant's database is BlocksRootDb or shadows it: the same rows.
            RootHolds(Config("schema-import", day: 9), Config("root-custom", builtIn: false, day: 8), Config("workflow-import", day: 1));

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            Names(response).Should().Equal("schema-import", "root-custom", "workflow-import");
        }

        [Fact]
        public async Task Example_5_Q3A_only_a_case_insensitive_method_clash_drops_a_root_row()
        {
            // #113 Q3: A: the own schema-import row (method my-import) no longer hides the root schema-import row.
            using var _ = ConsoleInProject();
            OwnPage(
            [
                Config("schema-import", notifyMethod: "my-import", builtIn: false, scope: NotificationScope.App),
                Config("x", notifyMethod: "Schema-Export", builtIn: false, scope: NotificationScope.App),
            ]);
            RootHolds([.. RootRows()]);

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            Names(response).Should().Equal("schema-import", "x", "schema-import", "workflow-import");
            response.Configurations[0].NotifyMethod.Should().Be("my-import");
            response.Configurations[2].NotifyMethod.Should().Be("schema-import");
        }

        [Fact]
        public async Task Appended_rows_are_the_stored_documents_unchanged()
        {
            using var _ = ConsoleInProject();
            OwnPage([]);
            var stored = Config("schema-import");
            stored.Description = "stored";
            RootHolds(stored);

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            response.Configurations.Should().ContainSingle().Which.Should().BeSameAs(stored);
            stored.Description.Should().Be("stored");
        }

        // ---------- critical path ----------

        [Fact]
        public async Task C1_C13_a_project_app_user_gets_todays_answer_with_one_lookup_and_no_read()
        {
            using var _ = new BlocksTestContext(tenantId: Project, originalTenantId: Project);
            var expected = OwnPage(ProjectRows());

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            response.Should().BeSameAs(expected);
            Names(response).Should().HaveCount(16);
            _tenants.Verify(t => t.GetTenantByID(Project), Times.Once);
            _tenants.Verify(t => t.GetTenantByID(Root), Times.Never);
            _reader.VerifyNoOtherCalls();
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public async Task C2_an_empty_original_tenant_falls_back_to_the_tenant(string original)
        {
            using var _ = new BlocksTestContext(tenantId: Root, originalTenantId: original);
            OwnPage([]);
            RootHolds(Config("schema-import"));

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            Names(response).Should().Equal("schema-import");
            _tenants.Verify(t => t.GetTenantByID(Root), Times.Once);
        }

        [Fact]
        public async Task C2_no_tenant_at_all_is_not_a_console_caller()
        {
            using var _ = new BlocksTestContext(tenantId: "", originalTenantId: "");
            var expected = OwnPage(ProjectRows());

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            response.Should().BeSameAs(expected);
            _tenants.Verify(t => t.GetTenantByID(It.IsAny<string>()), Times.Never);
            _reader.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task An_unknown_tenant_is_not_a_console_caller()
        {
            using var _ = new BlocksTestContext(tenantId: "gone", originalTenantId: "gone");
            _tenants.Setup(t => t.GetTenantByID("gone")).Returns((Tenant)null!);
            var expected = OwnPage(ProjectRows());

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            response.Should().BeSameAs(expected);
            _reader.VerifyNoOtherCalls();
            _logger.Entries.Should().BeEmpty();
        }

        [Fact]
        public async Task C3_a_failing_tenant_lookup_answers_todays_response_and_logs_one_warning_with_the_error_type_only()
        {
            using var _ = ConsoleInProject();
            _tenants.Setup(t => t.GetTenantByID(Root)).Throws(new InvalidOperationException("cache down " + Root));
            var own = ProjectRows();
            OwnPage(own.ToList());

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            response.IsSuccess.Should().BeTrue();
            response.Configurations.Should().Equal(own);
            response.TotalCount.Should().Be(16);
            var entry = _logger.Entries.Should().ContainSingle().Subject;
            entry.Level.Should().Be(LogLevel.Warning);
            entry.Message.Should().Be(Warning + "InvalidOperationException");
            entry.Exception.Should().BeNull();
            _reader.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task C4_example_6_a_failing_root_read_answers_todays_response_and_logs_one_warning()
        {
            using var _ = ConsoleInProject();
            var own = ProjectRows();
            OwnPage(own.ToList());
            _reader.Setup(r => r.GetAsync(_rootTenant)).ThrowsAsync(new TimeoutException("server mongodb://secret-host"));

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            response.Configurations.Should().Equal(own);
            response.TotalCount.Should().Be(16);
            var entry = _logger.Entries.Should().ContainSingle().Subject;
            entry.Level.Should().Be(LogLevel.Warning);
            entry.Message.Should().Be(Warning + "TimeoutException");
            entry.Exception.Should().BeNull();
        }

        [Fact]
        public async Task C5_custom_app_both_and_method_less_root_rows_are_never_appended()
        {
            using var _ = ConsoleInProject();
            OwnPage([]);
            RootHolds(
                Config("custom", builtIn: false),
                Config("app", scope: NotificationScope.App),
                Config("both", scope: NotificationScope.Both),
                Config("no-method", notifyMethod: ""),
                Config("blank-method", notifyMethod: "   "),
                WithMethod(Config("null-method"), null),
                Config("kept"));

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            Names(response).Should().Equal("kept");
        }

        private static NotificationConfiguration WithMethod(NotificationConfiguration config, string? method)
        {
            config.NotifyMethod = method!;
            return config;
        }

        [Fact]
        public async Task C6_Q3A_an_own_name_never_hides_a_root_row_only_its_method_does()
        {
            using var _ = ConsoleInProject();
            OwnPage(
            [
                Config(" schema-import ", notifyMethod: "own-method", builtIn: false, scope: NotificationScope.App),
                Config("schema-export", notifyMethod: "schema-export", builtIn: false, scope: NotificationScope.App),
            ]);
            RootHolds(Config("schema-import", day: 2), Config("schema-export", day: 1));

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            // Same name, other method: appended. Same name and method: the own row wins.
            Names(response).Should().Equal(" schema-import ", "schema-export", "schema-import");
        }

        [Fact]
        public async Task Regression_Q3A_a_project_config_named_like_a_root_built_in_with_another_method_keeps_the_root_row()
        {
            // @Anubis308 (comment 7185519375): a project config with the same name as a root built-in hid the root row,
            // so the console never listened for the built-in's method inside that project.
            using var _ = ConsoleInProject();
            var own = ProjectRows();
            own.Add(Config("schema-import", notifyMethod: "project-import", builtIn: false, scope: NotificationScope.App));
            OwnPage(own.ToList());
            RootHolds(Config("schema-import"));

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            response.Configurations.Take(17).Should().Equal(own);
            response.Configurations.Should().HaveCount(18);
            response.Configurations[17].Name.Should().Be("schema-import");
            response.Configurations[17].NotifyMethod.Should().Be("schema-import");
            response.Configurations.Select(c => c.NotifyMethod).Should().OnlyHaveUniqueItems();
            response.TotalCount.Should().Be(17);
        }

        [Fact]
        public async Task C7_a_method_already_listed_is_skipped_against_own_and_appended_rows_trimmed_and_case_insensitive()
        {
            using var _ = ConsoleInProject();
            OwnPage([Config("own", notifyMethod: " SCHEMA-IMPORT ", builtIn: false, scope: NotificationScope.App)]);
            RootHolds(
                Config("schema-import", day: 5),
                Config("first", notifyMethod: "shared", day: 4),
                Config("second", notifyMethod: " Shared", day: 3),
                Config("other", day: 2));

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            Names(response).Should().Equal("own", "first", "other");
        }

        [Fact]
        public async Task C8_C14_gets_never_writes_and_reads_only_the_root_tenant_resolved_from_the_context()
        {
            using var _ = ConsoleInProject();
            OwnPage([]);
            RootHolds(Config("schema-import"));

            await Service().GetNotificationConfigurationsAsync(Request());

            _repo.Verify(r => r.GetNotificationConfigurationsAsync(It.IsAny<GetNotificationConfigurationsRequest>()), Times.Once);
            _repo.VerifyNoOtherCalls();
            _reader.Verify(r => r.GetAsync(It.Is<Tenant>(t => ReferenceEquals(t, _rootTenant))), Times.Once);
            _reader.VerifyNoOtherCalls();
            _tenants.Verify(t => t.GetTenantByID(Root), Times.Once);
            _tenants.Verify(t => t.GetTenantByID(Project), Times.Never);
        }

        [Fact]
        public async Task Nothing_to_append_keeps_the_repositorys_answer()
        {
            using var _ = ConsoleInProject();
            var expected = OwnPage(ProjectRows());
            RootHolds(Config("user-created", scope: NotificationScope.App));

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            response.Should().BeSameAs(expected);
            Names(response).Should().HaveCount(16);
        }

        [Fact]
        public async Task A_null_own_list_still_gets_the_appended_rows()
        {
            using var _ = ConsoleInProject();
            _repo.Setup(r => r.GetNotificationConfigurationsAsync(It.IsAny<GetNotificationConfigurationsRequest>()))
                 .ReturnsAsync(new GetNotificationConfigurationsResponse { Configurations = null!, TotalCount = 0, IsSuccess = true });
            RootHolds(Config("schema-import"));

            var response = await Service().GetNotificationConfigurationsAsync(Request());

            Names(response).Should().Equal("schema-import");
            response.TotalCount.Should().Be(0);
        }
    }
}
