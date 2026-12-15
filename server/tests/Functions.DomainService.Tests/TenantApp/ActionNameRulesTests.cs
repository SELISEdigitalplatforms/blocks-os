using FluentAssertions;
using Functions.DomainService.TenantApp.Actions;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>
    /// One Action name rule for settings save and the Action trigger: Blocks catalog names (with <c>_</c>) and
    /// <c>fn.</c> + a name blocks-functions accepts in <c>.blocks/actions.json</c>.
    /// </summary>
    public sealed class ActionNameRulesTests
    {
        private const string SettingsPath = ".blocks/functions/orders.json";

        [Theory]
        [InlineData("iam.user.created")]
        [InlineData("iam.user.mfa_changed")]
        [InlineData("localization.translation.completed")]
        [InlineData("fn.order.created")]
        [InlineData("fn.invoice.paid-late")]
        [InlineData("fn.ping")]
        public void BlocksAndFunctionActionNames_AreValid(string name) => ActionNameRules.IsValid(name).Should().BeTrue();

        [Theory]
        [InlineData("user-signed-up")] // a Blocks action has at least two words
        [InlineData("Iam.User.Created")]
        [InlineData("fn.")]
        [InlineData("fn.fn.order")] // blocks-functions refuses a declared name starting with fn.
        [InlineData("fn.order_created")] // no _ in a declared name (ACTION_NAME)
        [InlineData("iam..user")]
        [InlineData("a.b.c.d.e.f")]
        public void OtherNames_AreRefused(string name) => ActionNameRules.IsValid(name).Should().BeFalse();

        [Fact]
        public void TheLengthLimit_Is100_AfterFnDot()
        {
            var hundred = "a." + new string('b', 98);
            ActionNameRules.IsValid(hundred).Should().BeTrue();
            ActionNameRules.IsValid(hundred + "b").Should().BeFalse();
            ActionNameRules.IsValid("fn." + hundred).Should().BeTrue();
            ActionNameRules.IsValid("fn." + hundred + "b").Should().BeFalse();
        }

        [Fact]
        public void SettingsSave_RefusesAnInvalidActionName()
        {
            WorkspaceSettings.Problem(SettingsPath, """{ "triggers": ["action"], "actions": ["iam.user.created", "fn.order.created"] }""").Should().BeNull();
            WorkspaceSettings.Problem(SettingsPath, """{ "triggers": ["action"], "actions": ["user-signed-up"] }""").Should().Contain("Action name");
        }

        [Fact]
        public void ActionsFileSave_RefusesADeclaredNameTheBuildWouldRefuse()
        {
            WorkspaceSettings.Problem(WorkspacePathRules.ActionsFile, """[{ "name": "order.created", "payload": {} }]""").Should().BeNull();
            WorkspaceSettings.Problem(WorkspacePathRules.ActionsFile, """[{ "name": "fn.order.created", "payload": {} }]""").Should().Contain("not starting with fn.");
        }
    }
}
