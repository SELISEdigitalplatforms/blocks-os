using Blocks.Genesis;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using Blocks.TestSupport;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Middlewares;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using FluentAssertions;
using HotChocolate;
using HotChocolate.Execution.Processing;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests;

/// <summary>
/// The GraphQL side of the Data Gateway action check (SPEC36 §6.7): read fields need <c>read-records</c>; write, edit
/// and delete fields need <c>change-records</c>. A refusal is a GraphQL error with code <c>FORBIDDEN</c> and message
/// <c>Feature_Access_Denied</c>, and the field never runs.
/// </summary>
[Collection("ContextSerial")]
public class SchemaAccessMiddlewareMemberAccessTests : IDisposable
{
    public SchemaAccessMiddlewareMemberAccessTests() => SetContext(tenantId: "tenant-1", impersonated: true);

    public void Dispose()
    {
        ClearContext();
        GC.SuppressFinalize(this);
    }

    private static Mock<IMiddlewareContext> MiddlewareContext(MemberAccess access)
    {
        var http = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection()
                .AddSingleton(new MemberAccessSettings(MemberAccessMode.Enforce, "test"))
                .BuildServiceProvider(),
        };
        http.Request.Headers[GraphQlConstant.BlocksKeyHeaderKey] = "tenant-1";
        http.WithMemberAccess(access);

        var services = new ServiceCollection();
        services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = http });

        var field = new Mock<IObjectField>();
        field.Setup(f => f.Name).Returns("testField");
        var selection = new Mock<ISelection>();
        selection.Setup(s => s.Field).Returns(field.Object);

        var context = new Mock<IMiddlewareContext>();
        context.SetupGet(c => c.Services).Returns(services.BuildServiceProvider());
        context.SetupGet(c => c.Selection).Returns(selection.Object);
        return context;
    }

    private static SchemaDefinitionExtended PublicSchema() => Schema(
        read: SchemaAccessLevel.Public, write: SchemaAccessLevel.Public, edit: SchemaAccessLevel.Public, delete: SchemaAccessLevel.Public);

    private static Func<FieldDelegate, Func<IMiddlewareContext, Task>> Middleware(string kind) => next => kind switch
    {
        "read" => new ReadSchemaAccessMiddleware(next, PublicSchema()).InvokeAsync,
        "write" => new WriteSchemaAccessMiddleware(next, PublicSchema()).InvokeAsync,
        "edit" => new EditSchemaAccessMiddleware(next, PublicSchema()).InvokeAsync,
        _ => new DeleteSchemaAccessMiddleware(next, PublicSchema()).InvokeAsync,
    };

    [Theory]
    [InlineData("read", SchemaAccessGate.ReadRecordsOperation)]
    [InlineData("write", SchemaAccessGate.ChangeRecordsOperation)]
    [InlineData("edit", SchemaAccessGate.ChangeRecordsOperation)]
    [InlineData("delete", SchemaAccessGate.ChangeRecordsOperation)]
    public async Task TheMatchingAction_LetsTheFieldRun(string kind, string operation)
    {
        // H10, H11
        var calls = 0;
        var invoke = Middleware(kind)(_ => { calls++; return default; });

        await invoke(MiddlewareContext(MemberAccessTestSupport.Member(operation)).Object);

        calls.Should().Be(1);
    }

    [Theory]
    [InlineData("read", SchemaAccessGate.ChangeRecordsOperation)]
    [InlineData("write", SchemaAccessGate.ReadRecordsOperation)]
    [InlineData("edit", SchemaAccessGate.ReadRecordsOperation)]
    [InlineData("delete", SchemaAccessGate.ReadRecordsOperation)]
    public async Task TheOtherAction_IsRefusedWithForbidden_EvenOnAPublicSchema(string kind, string operation)
    {
        // C9, C10 / example 7
        var calls = 0;
        var invoke = Middleware(kind)(_ => { calls++; return default; });

        var act = () => invoke(MiddlewareContext(MemberAccessTestSupport.Member(operation)).Object);

        var error = (await act.Should().ThrowAsync<GraphQLException>()).Which.Errors[0];
        error.Code.Should().Be(GraphQlConstant.ForbiddenErrorCode);
        error.Message.Should().Be(SchemaAccessGate.FeatureAccessDenied);
        calls.Should().Be(0);
    }
}
