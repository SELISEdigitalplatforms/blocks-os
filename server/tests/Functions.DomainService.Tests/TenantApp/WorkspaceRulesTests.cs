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
        [Theory]
        [InlineData(OrdersFile)]
        [InlineData("middleware/auth.ts")]
        [InlineData("lib/util/price.ts")]
        [InlineData("init.ts")]
        [InlineData(PackageJson)]
        [InlineData(".blocks/functions/orders.json")]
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
        public void FunctionEntry_PassesNewFieldsThrough_AndDropsTheOsOnlyActions()
        {
            var entry = WorkspaceSettings.FunctionEntry("orders", OrdersFile,
                """{ "visibility": "public", "triggers": ["http","action"], "tags": ["billing"], "skipMiddleware": ["audit"], "timeoutMs": 5000, "actions": ["order.created"] }""");

            entry["id"]!.GetValue<string>().Should().Be("orders");
            entry["file"]!.GetValue<string>().Should().Be(OrdersFile);
            entry["tags"]!.AsArray().Select(t => t!.GetValue<string>()).Should().Equal("billing");
            entry["skipMiddleware"]!.AsArray().Should().HaveCount(1);
            entry["timeoutMs"]!.GetValue<int>().Should().Be(5000);
            entry.ContainsKey(WorkspaceSettings.ActionsField).Should().BeFalse();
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
            WorkspaceDefaults.Files.Values.Should().OnlyContain(c => c.Contains("console.log", StringComparison.Ordinal));
        }

        [Fact]
        public void MiddlewareOrder_IsAWholeNumber_LikeTheBuildContract()
        {
            WorkspaceSettings.Problem(".blocks/middleware/audit.json", """{ "order": 1.5, "phases": ["before"] }""").Should().NotBeNull();
            WorkspaceSettings.Problem(".blocks/middleware/audit.json", """{ "order": 2, "phases": ["before"] }""").Should().BeNull();
        }

        [Fact]
        public void MiddlewareSettings_NeedPhases_AndNoOldApplyShapeIsBuilt()
        {
            WorkspaceSettings.Problem(".blocks/middleware/audit.json", """{ "order": 1, "apply": { "mode": "all" } }""").Should().NotBeNull();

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
    }
}
