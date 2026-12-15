using System.Text.Json.Nodes;
using FluentAssertions;
using Functions.DomainService.TenantApp;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>Layout (TypeScript only), settings files passed through to the build and package versions.</summary>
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
        [InlineData("""{ "visibility": "public", "invalidToken": "ignore" }""", "invalidToken")]
        [InlineData("""{ "allowImpersonatedToken": "yes" }""", "allowImpersonatedToken")]
        [InlineData("""{ "actionGrantAttempts": 3 }""", "actionGrantAttempts")]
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
        [InlineData("functions/a/b/c/get-order.ts", "get-order")]
        public void NestedFunctionFiles_UpToThreeFolders_KeepTheFileNameAsId(string path, string id)
        {
            WorkspacePathRules.Problem(path).Should().BeNull();
            WorkspacePathRules.FunctionIdOf(path).Should().Be(id);
        }

        [Theory]
        [InlineData("functions/a/b/c/d/get-order.ts")]
        [InlineData("middleware/a/b/c/d/check.ts")]
        public void FourFolders_AreRefusedForNewWrites(string path) => WorkspacePathRules.Problem(path).Should().Contain("At most 3 folders");

        [Theory]
        [InlineData("functions/a/b/c/d/get-order.ts", "get-order")]
        [InlineData("functions/a/b/c/d/e/get-order.ts", null)]
        public void FilesSavedAtTheOldDepth_StillReadAndKeepTheirId(string path, string? id)
        {
            if (id is not null)
            {
                WorkspacePathRules.ProblemExisting(path).Should().BeNull();
                WorkspacePathRules.FunctionIdOf(path).Should().Be(id);
            }
            else WorkspacePathRules.ProblemExisting(path).Should().NotBeNull();
        }

        [Fact]
        public void BatchPut_AtFourFolders_IsRefused_ButDeleteAndMoveFromThereWork()
        {
            const string deep = "functions/a/b/c/d/x.ts";
            WorkspaceBatchService.OpProblem(new WorkspaceChangeOp(WorkspaceBatchService.PutOp, deep, "x")).Should().Contain("At most 3 folders");
            WorkspaceBatchService.OpProblem(new WorkspaceChangeOp(WorkspaceBatchService.DeleteOp, deep, null)).Should().BeNull();
            WorkspaceBatchService.OpProblem(new WorkspaceChangeOp(WorkspaceBatchService.MoveOp, deep, null, "functions/a/x.ts")).Should().BeNull();
            WorkspaceBatchService.OpProblem(new WorkspaceChangeOp(WorkspaceBatchService.MoveOp, "functions/x.ts", null, deep)).Should().StartWith("to:");
        }

        [Fact]
        public void LibFolders_HaveNoDepthLimit_AsInTheBuild() => WorkspacePathRules.Problem("lib/a/b/c/d/e/x.ts").Should().BeNull();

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
        public void AccessRules_ForSignedInCallers_AreAccepted_AndPassedToTheBuild()
        {
            const string settings = """{ "visibility": "private", "access": { "roles": ["admin"], "permissions": ["orders::write"], "roleMatch": "all", "permissionMatch": "any", "combine": "and" } }""";
            WorkspaceSettings.Problem(OrdersSettings, settings).Should().BeNull();
            WorkspaceSettings.Problem(OrdersSettings, """{ "access": { "roles": ["admin"] } }""").Should().BeNull("visibility defaults to private");

            WorkspaceSettings.FunctionEntry("orders", OrdersFile, settings)["access"]!["combine"]!.GetValue<string>().Should().Be("and");
        }

        [Fact]
        public void AllowImpersonatedToken_IsAccepted_AndPassedToTheBuild()
        {
            const string settings = """{ "allowImpersonatedToken": true }""";
            WorkspaceSettings.Problem(OrdersSettings, settings).Should().BeNull();
            WorkspaceSettings.FunctionEntry("orders", OrdersFile, settings)["allowImpersonatedToken"]!.GetValue<bool>().Should().BeTrue();
        }

        [Fact]
        public void InvalidTokenAnonymous_IsAcceptedOnAPublicFunction_AndPassedToTheBuild()
        {
            const string settings = """{ "visibility": "public", "invalidToken": "anonymous" }""";
            WorkspaceSettings.Problem(OrdersSettings, settings).Should().BeNull();
            WorkspaceSettings.FunctionEntry("orders", OrdersFile, settings)["invalidToken"]!.GetValue<string>().Should().Be("anonymous");
        }

        [Theory]
        [InlineData("""{ "visibility": "private", "invalidToken": "anonymous" }""")]
        [InlineData("""{ "invalidToken": "anonymous" }""")]
        public void InvalidTokenAnonymous_OnAPrivateFunction_IsRefusedWithTheFix(string settings)
            => WorkspaceSettings.Problem(OrdersSettings, settings).Should().Be(WorkspaceSettingsRules.AnonymousNeedsPublicProblem);

        [Fact]
        public void SignedInVisibility_IsAccepted_KeepsOnlyAResource_AndNeedsNoPermission()
        {
            WorkspaceSettings.Problem(OrdersSettings, """{ "visibility": "signed-in" }""").Should().BeNull();
            WorkspaceSettings.Problem(OrdersSettings, """{ "visibility": "signed-in", "access": { "resource": "fn::orders::k3f9x2ab" } }""").Should().BeNull();
            WorkspaceSettings.Problem(OrdersSettings, """{ "visibility": "signed-in", "access": { "roles": ["admin"] } }""").Should().Be(WorkspaceAccessRules.PublicProblem);
            WorkspaceSettings.Problem(OrdersSettings, """{ "visibility": "signed-in", "invalidToken": "anonymous" }""").Should().Be(WorkspaceSettingsRules.AnonymousNeedsPublicProblem);
            WorkspaceSettings.Problem(OrdersSettings, """{ "visibility": "friends" }""").Should().Be("visibility is public, signed-in or private.");
            WorkspaceAccessRules.ResourceOf("""{ "visibility": "signed-in", "access": { "resource": "fn::orders::k3f9x2ab" } }""").Should().BeNull();
            Functions.DomainService.TenantApp.Catalog.DeployedFunctionReader.Of("orders", OrdersFile, """{ "visibility": "signed-in" }""").NeedsSignedInCaller.Should().BeTrue();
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
        public void ActionsFile_MustBeAnArrayOfNamedActionsWithPayload()
        {
            WorkspaceSettings.Problem(WorkspacePathRules.ActionsFile, """[{ "name": "order.created", "payload": { "orderId": "string" } }]""").Should().BeNull();
            WorkspaceSettings.Problem(WorkspacePathRules.ActionsFile, """{ "name": "order.created" }""").Should().Contain("JSON array");
            WorkspaceSettings.Problem(WorkspacePathRules.ActionsFile, """[{ "name": "order.created" }]""").Should().Contain("payload");
        }
    }
}
