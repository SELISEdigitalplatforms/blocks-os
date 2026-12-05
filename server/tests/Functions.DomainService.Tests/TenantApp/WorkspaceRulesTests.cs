using System.Text.Json.Nodes;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Migration;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>Layout (TypeScript only), settings files passed through to the build, package versions and the migration plan.</summary>
    public sealed class WorkspaceRulesTests
    {
        private const string PackageJson = "package.json";
        private const string OrdersFile = "functions/orders.ts";
        private const string OrdersSettings = ".blocks/functions/orders.json";
        private const string AuditSettings = ".blocks/middleware/audit.json";
        [Theory]
        [InlineData(OrdersFile)]
        [InlineData("middleware/auth.ts")]
        [InlineData("lib/util/price.ts")]
        [InlineData("init.ts")]
        [InlineData(PackageJson)]
        [InlineData(".blocks/functions/orders.json")]
        [InlineData(".blocks/actions.json")]
        public void LayoutPaths_AreAccepted(string path) => WorkspacePathRules.Problem(path).Should().BeNull();

        [Theory]
        [InlineData("functions/orders.js")]
        [InlineData("init.js")]
        [InlineData("lib/data.json")]
        [InlineData("functions/../secrets.ts")]
        [InlineData("/functions/a.ts")]
        [InlineData("functions/Upper.ts")]
        [InlineData("other/a.ts")]
        public void JavaScriptTraversalAndOtherPaths_AreRefused(string path) => WorkspacePathRules.Problem(path).Should().NotBeNull();

        [Fact]
        public void FunctionEntry_KeepsTheContractFields_AndDropsTheOsOnlyActions()
        {
            const string settings = """{ "visibility": "public", "triggers": ["http","action"], "tags": ["billing"], "skipMiddleware": ["audit"], "rateLimitPerMinute": 60, "actions": ["order.created"] }""";
            WorkspaceSettings.Problem(OrdersSettings, settings).Should().BeNull();

            var entry = WorkspaceSettings.FunctionEntry("orders", OrdersFile, settings);

            entry["id"]!.GetValue<string>().Should().Be("orders");
            entry["file"]!.GetValue<string>().Should().Be(OrdersFile);
            entry["tags"]!.AsArray().Select(t => t!.GetValue<string>()).Should().Equal("billing");
            entry["skipMiddleware"]!.AsArray().Should().HaveCount(1);
            entry["rateLimitPerMinute"]!.GetValue<int>().Should().Be(60);
            entry.ContainsKey(WorkspaceSettings.ActionsField).Should().BeFalse();
        }

        [Fact]
        public void FullFunctionSettings_LikeTheBuildContract_AreAccepted()
            => WorkspaceSettings.Problem(OrdersSettings, """
                { "name": "Orders", "visibility": "private", "triggers": ["http","schedule","websocket"],
                  "routes": [{ "method": "POST", "path": "/orders" }], "schedules": [{ "cron": "*/5 * * * MON-FRI", "payload": { "a": 1 } }],
                  "bodyLimitBytes": 1048576, "schema": { "type": "object" } }
                """).Should().BeNull();

        [Theory]
        [InlineData("""{ "timeoutMs": 5000 }""", "timeoutMs")]
        [InlineData("""{ "access": "public" }""", "access")]
        [InlineData("""{ "triggers": ["cron"] }""", "triggers")]
        [InlineData("""{ "routes": [{ "method": "GET", "path": "/a", "auth": true }] }""", "routes")]
        [InlineData("""{ "routes": [{ "method": "TRACE", "path": "/a" }] }""", "routes")]
        [InlineData("""{ "schedules": [{ "cron": "* * * *" }] }""", "schedules")]
        [InlineData("""{ "tags": ["a-tag-that-is-much-longer-than-sixty-four-characters-so-the-builder-would-refuse-it"] }""", "tags")]
        [InlineData("""{ "bodyLimitBytes": 0 }""", "bodyLimitBytes")]
        [InlineData("""{ "rateLimitPerMinute": 1.5 }""", "rateLimitPerMinute")]
        public void FunctionSettings_UnknownFieldsAndBadValues_AreRefusedAtSave(string settings, string field)
            => WorkspaceSettings.Problem(OrdersSettings, settings).Should().Contain(field);

        [Fact]
        public void FunctionSettings_TooManyTagsOrSchedules_AreRefused()
        {
            var tags = string.Join(",", Enumerable.Range(0, 21).Select(i => $"\"t{i}\""));
            WorkspaceSettings.Problem(OrdersSettings, $$"""{ "tags": [{{tags}}] }""").Should().NotBeNull();
            var schedules = string.Join(",", Enumerable.Range(0, 6).Select(_ => """{ "cron": "0 * * * *" }"""));
            WorkspaceSettings.Problem(OrdersSettings, $$"""{ "schedules": [{{schedules}}] }""").Should().NotBeNull();
        }

        [Theory]
        [InlineData("triggers")]
        [InlineData("access")]
        [InlineData("environments")]
        [InlineData("roles")]
        [InlineData("routes")]
        [InlineData("methods")]
        public void MiddlewareMatch_LegacyKeys_AreRefusedWithAFix(string key)
        {
            var problem = WorkspaceSettings.Problem(AuditSettings, $$"""{ "order": 1, "phases": ["before"], "match": { "{{key}}": ["x"] } }""");

            problem.Should().Contain("match." + key).And.Contain("Fix:").And.Contain("tags");
        }

        [Fact]
        public void MiddlewareMatch_TakesOnlyFunctionsAndTags()
        {
            WorkspaceSettings.Problem(AuditSettings, """{ "order": 1, "phases": ["before"], "match": { "functions": { "include": ["orders"], "exclude": [] }, "tags": { "any": ["billing"], "all": [], "none": ["public"] } } }""").Should().BeNull();
            WorkspaceSettings.Problem(AuditSettings, """{ "order": 1, "phases": ["before"], "match": { "functions": { "only": ["orders"] } } }""").Should().NotBeNull();
            WorkspaceSettings.Problem(AuditSettings, """{ "order": 1, "phases": ["before"], "match": { "tags": { "any": "billing" } } }""").Should().NotBeNull();
            WorkspaceSettings.Problem(AuditSettings, """{ "order": 1, "phases": ["before"], "roles": ["admin"] }""").Should().Contain("Fix:");
        }

        [Theory]
        [InlineData("functions/orders/create-order.ts", "create-order")]
        [InlineData("functions/a/b/c/d/get-order.ts", "get-order")]
        public void NestedFunctionFiles_UpToFourFolders_KeepTheFileNameAsId(string path, string id)
        {
            WorkspacePathRules.Problem(path).Should().BeNull();
            WorkspacePathRules.FunctionIdOf(path).Should().Be(id);
        }

        [Theory]
        [InlineData("functions/a/b/c/d/e/get-order.ts")]
        [InlineData("lib/a/b/c/d/e/x.ts")]
        [InlineData("middleware/a/b/c/d/e/check.ts")]
        public void FiveFolders_AreRefused(string path) => WorkspacePathRules.Problem(path).Should().NotBeNull();

        [Fact]
        public void SameIdInTwoFolders_IsADuplicate()
        {
            WorkspacePathRules.DuplicateId(["functions/a/x.ts", "functions/b/x.ts"]).Should().NotBeNull();
            WorkspacePathRules.DuplicateId(["middleware/auth/check.ts", "middleware/check.ts"]).Should().NotBeNull();
            WorkspacePathRules.DuplicateId(["functions/x.ts", "middleware/x.ts", "lib/x.ts"]).Should().BeNull();
        }

        [Fact]
        public void DefaultFiles_AreValidWorkspaceFiles_ThatOnlyLog()
        {
            WorkspaceDefaults.Files.Keys.Should().BeEquivalentTo("middleware/default.ts", "lib/index.ts", "init.ts");
            WorkspaceDefaults.Files.Keys.Should().OnlyContain(p => WorkspacePathRules.Problem(p) == null);
            WorkspaceDefaults.Files.Values.Should().OnlyContain(c => c.Contains("log.info(", StringComparison.Ordinal));
        }

        [Fact]
        public void MiddlewareOrder_IsAWholeNumber_LikeTheBuildContract()
        {
            WorkspaceSettings.Problem(AuditSettings, """{ "order": 1.5, "phases": ["before"] }""").Should().NotBeNull();
            WorkspaceSettings.Problem(AuditSettings, """{ "order": 2, "phases": ["before"] }""").Should().BeNull();
        }

        [Fact]
        public void MiddlewareSettings_NeedPhases_AndNoOldApplyShapeIsBuilt()
        {
            WorkspaceSettings.Problem(AuditSettings, """{ "order": 1, "apply": { "mode": "all" } }""").Should().NotBeNull();

            var entry = WorkspaceSettings.MiddlewareEntry("audit", "middleware/audit.ts",
                """{ "order": 1, "phases": ["before","error"], "match": { "tags": { "any": ["billing"] } } }""");
            entry["match"]!["tags"]!["any"]!.AsArray().Should().HaveCount(1);
            entry.ContainsKey("apply").Should().BeFalse();
        }

        [Fact]
        public void Actions_CountOnlyWithTheActionTrigger()
        {
            WorkspaceSettings.ActionsOf("""{ "triggers": ["http"], "actions": ["a.b"] }""").Should().BeEmpty();
            WorkspaceSettings.ActionsOf("""{ "triggers": ["action"], "actions": ["a.b"] }""").Should().Equal("a.b");
        }

        [Fact]
        public void PackageRanges_AreRefusedForTheBuild()
        {
            var act = () => BuildRequestComposer.PackagesOf("""{ "dependencies": { "zod": "^3.0.0", "dayjs": "1.11.10" } }""");

            act.Should().Throw<FunctionAppException>().Where(e => e.StatusCode == 400 && e.Message.Contains("zod@^3.0.0"));
            BuildRequestComposer.PackagesOf("""{ "dependencies": { "dayjs": "1.11.10" } }""")["dayjs"]!.GetValue<string>().Should().Be("1.11.10");
        }

        [Fact]
        public void AccessRules_ForSignedInCallers_AreAccepted_AndPassedToTheBuild()
        {
            const string settings = """{ "visibility": "private", "access": { "roles": ["admin"], "permissions": ["orders::write"], "roleMatch": "all", "permissionMatch": "any", "combine": "and" } }""";
            WorkspaceSettings.Problem(OrdersSettings, settings).Should().BeNull();
            WorkspaceSettings.Problem(OrdersSettings, """{ "access": { "roles": ["admin"] } }""").Should().BeNull("visibility defaults to private");

            WorkspaceSettings.FunctionEntry("orders", OrdersFile, settings)["access"]!["combine"]!.GetValue<string>().Should().Be("and");
        }

        [Fact]
        public void AccessRules_OnAPublicFunction_AreRefusedWithTheFix()
            => WorkspaceSettings.Problem(OrdersSettings, """{ "visibility": "public", "access": { "roles": ["admin"] } }""")
                .Should().Be(WorkspaceAccessRules.PublicProblem);

        [Theory]
        [InlineData("""{ "access": ["admin"] }""", "access is {")]
        [InlineData("""{ "access": { "groups": ["a"] } }""", "access.groups is not known")]
        [InlineData("""{ "access": { "roles": [""] } }""", "access.roles is a list")]
        [InlineData("""{ "access": { "permissions": [1] } }""", "access.permissions is a list")]
        [InlineData("""{ "access": { "roleMatch": "most" } }""", "access.roleMatch is any or all")]
        [InlineData("""{ "access": { "combine": "xor" } }""", "access.combine is or or and")]
        public void BadAccessRules_AreRefused(string settings, string problem)
            => WorkspaceSettings.Problem(OrdersSettings, settings).Should().StartWith(problem);

        [Fact]
        public void AccessLists_OverTheLimits_AreRefused()
        {
            var tooMany = new JsonArray([.. Enumerable.Range(0, WorkspaceAccessRules.MaxItems + 1).Select(i => (JsonNode)$"role-{i}")]);
            var tooLong = new JsonArray(new string('r', WorkspaceAccessRules.MaxChars + 1));
            WorkspaceAccessRules.Problem(new JsonObject { ["roles"] = tooMany }).Should().NotBeNull();
            WorkspaceAccessRules.Problem(new JsonObject { ["permissions"] = tooLong }).Should().NotBeNull();
        }

        [Fact]
        public void Migration_MapsOldRolesAndPermissions_ToAccess_ForSignedInFunctionsOnly()
        {
            var old = new OldAccess(["admin", " admin ", "editor"], ["orders::write"], AllRoles: true, AllPermissions: false, And: true);
            var plan = MigrationPlanner.Plan(
            [
                new OldFunction("f1", "Orders", "export default async () => 1;", "", false, true, [], old),
                new OldFunction("f2", "Open", "export default async () => 2;", "", true, true, [], old),
                new OldFunction("f3", "Plain", "export default async () => 3;", "", false, true, [], new OldAccess([], [], false, false, false)),
            ]);

            var access = JsonNode.Parse(plan.Files[".blocks/functions/orders.json"])!["access"]!;
            access["roles"]!.AsArray().Select(r => r!.GetValue<string>()).Should().Equal("admin", "editor");
            access["roleMatch"]!.GetValue<string>().Should().Be("all");
            access["permissionMatch"]!.GetValue<string>().Should().Be("any");
            access["combine"]!.GetValue<string>().Should().Be("and");
            JsonNode.Parse(plan.Files[".blocks/functions/open.json"])!.AsObject().ContainsKey("access").Should().BeFalse();
            JsonNode.Parse(plan.Files[".blocks/functions/plain.json"])!.AsObject().ContainsKey("access").Should().BeFalse();
            plan.Files.Where(f => f.Key.StartsWith(".blocks/functions/", StringComparison.Ordinal)).Should().OnlyContain(f => WorkspaceSettings.Problem(f.Key, f.Value) == null);
        }

        [Fact]
        public void Migration_WritesTypeScriptWithNoCheck_MergesPackages_AndReportsVersionConflicts()
        {
            var plan = MigrationPlanner.Plan(
            [
                new OldFunction("f1", "Send Mail", "module.exports = async () => 1;", """{ "dependencies": { "dayjs": "1.11.9" } }""", false, true, []),
                new OldFunction("f2", "send mail", "export default async () => 2;", """{ "dependencies": { "dayjs": "1.11.10", "zod": "3.22.4" } }""", true, true, ["order.created"]),
            ]);

            plan.Files.Keys.Should().Contain(["functions/send-mail.ts", "functions/send-mail-2.ts", PackageJson, ".blocks/functions/send-mail-2.json"]);
            plan.Files.Where(f => f.Key.StartsWith("functions/", StringComparison.Ordinal)).Should().OnlyContain(f => f.Value.StartsWith(MigrationPlanner.NoCheckLine + "\n", StringComparison.Ordinal));
            plan.Report.Conflicts.Should().ContainSingle(c => c.Package == "dayjs" && c.Chosen == "1.11.10");
            plan.Report.Functions.Single(f => f.OldId == "f1").Warnings.Should().NotBeEmpty();
            WorkspaceSettings.ActionsOf(plan.Files[".blocks/functions/send-mail-2.json"]).Should().Equal("order.created");
            JsonNode.Parse(plan.Files[PackageJson])!["dependencies"]!["zod"]!.GetValue<string>().Should().Be("3.22.4");
            plan.Files.Keys.Should().OnlyContain(p => WorkspacePathRules.Problem(p) == null);
        }
    
        [Fact]
        public void ActionsFile_MustBeAnArrayOfNamedActionsWithPayload()
        {
            WorkspaceSettings.Problem(WorkspacePathRules.ActionsFile, """[{ "name": "order.created", "payload": { "orderId": "string" } }]""").Should().BeNull();
            WorkspaceSettings.Problem(WorkspacePathRules.ActionsFile, """{ "name": "order.created" }""").Should().Contain("JSON array");
            WorkspaceSettings.Problem(WorkspacePathRules.ActionsFile, """[{ "name": "order.created" }]""").Should().Contain("payload");
        }

        [Fact]
        public void Actions_GoIntoTheDeployBody_OnlyAsAJsonArray()
        {
            BuildRequestComposer.ActionsOf(null).Should().BeNull();
            BuildRequestComposer.ActionsOf("""[{ "name": "a", "payload": {} }]""")!.Count.Should().Be(1);
            var act = () => BuildRequestComposer.ActionsOf("{}");
            act.Should().Throw<FunctionAppException>();
        }
    }
}
