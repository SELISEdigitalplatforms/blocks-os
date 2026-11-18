using System.Reflection;
using Blocks.DataAccess;
using FluentAssertions;

namespace Shared.Tests.DataAccess;

/// <summary>The Genesis system-entity schema names that logic owns (= entity class names; Genesis keys its policies on them).</summary>
public class LogicSchemasTests
{
    private static IEnumerable<FieldInfo> ConstantsOf(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral);

    [Fact]
    public void ThereAreTwentyConstants_EachNamedLikeItsValue()
    {
        var constants = ConstantsOf(typeof(LogicSchemas)).ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!);

        constants.Should().HaveCount(20);
        constants.Should().OnlyContain(c => c.Key == c.Value);
    }

    [Theory]
    [InlineData(LogicSchemas.WorkflowEntity, "WorkflowEntity")]
    [InlineData(LogicSchemas.WorkflowVersionEntity, "WorkflowVersionEntity")]
    [InlineData(LogicSchemas.WorkflowExecutionEntity, "WorkflowExecutionEntity")]
    [InlineData(LogicSchemas.WorkflowItemExecutionEntity, "WorkflowItemExecutionEntity")]
    [InlineData(LogicSchemas.FunctionEntity, "FunctionEntity")]
    [InlineData(LogicSchemas.FunctionVersionEntity, "FunctionVersionEntity")]
    [InlineData(LogicSchemas.FunctionRunEntity, "FunctionRunEntity")]
    [InlineData(LogicSchemas.FunctionRunLogEntity, "FunctionRunLogEntity")]
    [InlineData(LogicSchemas.FunctionBuildEntity, "FunctionBuildEntity")]
    [InlineData(LogicSchemas.FunctionAuditEventEntity, "FunctionAuditEventEntity")]
    [InlineData(LogicSchemas.ProxyDetailEntity, "ProxyDetailEntity")]
    [InlineData(LogicSchemas.ProxyVersionEntity, "ProxyVersionEntity")]
    [InlineData(LogicSchemas.ProxyExecutionEntity, "ProxyExecutionEntity")]
    [InlineData(LogicSchemas.Schedule, "Schedule")]
    [InlineData(LogicSchemas.ScheduleExecution, "ScheduleExecution")]
    [InlineData(LogicSchemas.MailBoxEntity, "MailBoxEntity")]
    [InlineData(LogicSchemas.MailBoxSyncCursor, "MailBoxSyncCursor")]
    [InlineData(LogicSchemas.NotificationConnection, "NotificationConnection")]
    [InlineData(LogicSchemas.NotificationSubscription, "NotificationSubscription")]
    [InlineData(LogicSchemas.OfflineNotification, "OfflineNotification")]
    public void Constant_HasTheGenesisSchemaName(string constant, string expected) => constant.Should().Be(expected);

    [Fact]
    public void LogicAndOsSchemas_DoNotShareAName()
    {
        var logic = ConstantsOf(typeof(LogicSchemas)).Select(f => (string)f.GetRawConstantValue()!);
        var os = ConstantsOf(typeof(OsSchemas)).Select(f => (string)f.GetRawConstantValue()!);

        logic.Intersect(os).Should().BeEmpty();
    }
}
