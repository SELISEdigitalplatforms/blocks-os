using System.Reflection;
using Api.Controllers.Data;
using DataGateway.Rest;
using FluentAssertions;

namespace Api.Tests.Data;

/// <summary>
/// The REST transport talks to the gateway engine only. It must not depend on the GraphQL transport (HotChocolate)
/// or on the store (MongoDB): every database detail stays behind the engine.
/// </summary>
public class RestArchitectureTests
{
    [Fact]
    public void Rest_ReferencesNoHotChocolateOrMongo()
    {
        typeof(RestLimits).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name).Should().NotContain(n => n!.StartsWith("HotChocolate") || n.StartsWith("MongoDB"));
    }

    /// <summary>
    /// The controller is a thin shell (spec §3.3): what it is built from and what its actions take come from the REST
    /// project, the BCL, System.Text.Json or ASP.NET Core, never from the domain service or a store.
    /// </summary>
    [Fact]
    public void DataGatewayController_DependsOnlyOnRestAndFramework() =>
        ForeignTypes(typeof(DataGatewayController)).Should().BeEmpty();

    /// <summary>The batch controller is as thin: the REST project (its batch service and answers) and the framework only.</summary>
    [Fact]
    public void DataGatewayBatchController_DependsOnlyOnRestAndFramework() =>
        ForeignTypes(typeof(DataGatewayBatchController)).Should().BeEmpty();

    /// <summary>The batch's types live in the REST project, which references no store: the transaction interface stays in the domain service.</summary>
    [Fact]
    public void BatchService_IsInTheRestProject()
    {
        typeof(DataGateway.Rest.Batch.IGatewayBatchService).Assembly.Should().BeSameAs(typeof(RestLimits).Assembly);
        typeof(DataGateway.Rest.Batch.GatewayBatchService).Assembly.Should().BeSameAs(typeof(RestLimits).Assembly);
    }

    /// <summary>The types a controller is built from and its actions take or return that are neither the REST project's nor the framework's.</summary>
    private static IEnumerable<Type> ForeignTypes(Type controller)
    {
        var restAssembly = typeof(RestLimits).Assembly;
        var allowedAssemblies = new[] { restAssembly, typeof(object).Assembly, typeof(System.Text.Json.JsonElement).Assembly };
        bool Allowed(Type type)
        {
            if (type.IsGenericType && type.GetGenericArguments().Any(argument => !Allowed(argument)))
                return false;
            if (type.HasElementType && !Allowed(type.GetElementType()!))
                return false;
            var name = type.Assembly.GetName().Name ?? string.Empty;
            return allowedAssemblies.Contains(type.Assembly)
                || name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
                || name.StartsWith("Microsoft.Extensions", StringComparison.Ordinal)
                || name.StartsWith("System.", StringComparison.Ordinal);
        }

        var constructorTypes = controller.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType);
        var actionTypes = controller
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType));

        return constructorTypes.Concat(actionTypes).Where(type => !Allowed(type)).ToList();
    }
}
