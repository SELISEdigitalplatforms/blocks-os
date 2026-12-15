using DataGateway.DomainService.GraphQL;
using DataGateway.DomainService.Models.Constants;
using FluentAssertions;
using HotChocolate;
using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace DataGateway.DomainService.Tests.GraphQL;

/// <summary>
/// A request could repeat <c>__typename</c> under a thousand aliases (meta fields escape the root-field cap) or
/// nest selections without end. The caps on fields and depth reject such a request during validation.
/// </summary>
public class MaxSelectionsRuleTests
{
    private const int FieldCap = GraphQlConstant.MaxFieldsPerOperation;
    private const int DepthCap = GraphQlConstant.MaxSelectionDepth;

    [Fact]
    public void TheCapsAre500FieldsAnd15Levels()
    {
        FieldCap.Should().Be(500);
        DepthCap.Should().Be(15);
    }

    [Fact]
    public async Task AThousandTypenameAliases_AreRejected()
    {
        var executor = await BuildExecutorAsync();
        var aliases = string.Join(" ", Enumerable.Range(0, 1000).Select(i => $"a{i}: __typename"));

        var result = await executor.ExecuteAsync($"{{ {aliases} }}");

        var error = Errors(result).Should().ContainSingle().Which;
        error.Code.Should().Be(GraphQlConstant.TooManyFieldsErrorCode);
        error.Message.Should().Be($"The query selects 1000 fields; at most {FieldCap} are allowed per operation.");
    }

    [Fact]
    public async Task UpToTheFieldCap_Resolves()
    {
        var executor = await BuildExecutorAsync();
        var aliases = string.Join(" ", Enumerable.Range(0, FieldCap).Select(i => $"a{i}: __typename"));

        var result = await executor.ExecuteAsync($"{{ {aliases} }}");

        Errors(result).Should().BeEmpty();
    }

    [Fact]
    public async Task NestedFieldsCount()
    {
        var executor = await BuildExecutorAsync();
        var names = string.Join(" ", Enumerable.Range(0, FieldCap).Select(i => $"n{i}: name"));

        // 1 (node) + 500 nested = 501.
        var result = await executor.ExecuteAsync($"{{ node {{ {names} }} }}");

        Errors(result).Should().ContainSingle().Which.Code.Should().Be(GraphQlConstant.TooManyFieldsErrorCode);
    }

    [Fact]
    public async Task EachUseOfAFragmentCounts()
    {
        var executor = await BuildExecutorAsync();
        var fragmentFields = string.Join(" ", Enumerable.Range(0, 100).Select(i => $"n{i}: name"));
        var spreads = string.Join(" ", Enumerable.Range(0, 6).Select(i => $"c{i}: node {{ ...F }}"));

        // 6 × (1 + 100) = 606, though the document itself is short.
        var result = await executor.ExecuteAsync($"{{ {spreads} }} fragment F on Node {{ {fragmentFields} }}");

        Errors(result).Should().ContainSingle().Which.Code.Should().Be(GraphQlConstant.TooManyFieldsErrorCode);
    }

    [Fact]
    public async Task UpToTheDepthCap_Resolves()
    {
        var executor = await BuildExecutorAsync();

        var result = await executor.ExecuteAsync(Nested(DepthCap));

        Errors(result).Should().BeEmpty();
    }

    [Fact]
    public async Task OverTheDepthCap_IsRejected()
    {
        var executor = await BuildExecutorAsync();

        var result = await executor.ExecuteAsync(Nested(DepthCap + 1));

        var error = Errors(result).Should().ContainSingle().Which;
        error.Code.Should().Be(GraphQlConstant.SelectionTooDeepErrorCode);
        error.Message.Should().Be($"The query nests selections {DepthCap + 1} deep; at most {DepthCap} levels are allowed.");
    }

    [Fact]
    public async Task DepthThroughFragmentsCounts()
    {
        var executor = await BuildExecutorAsync();

        // node and child take 2 levels; F adds DepthCap - 1 more, one past the cap.
        var inner = Nested(DepthCap, wrap: false);
        var result = await executor.ExecuteAsync($"{{ node {{ child {{ ...F }} }} }} fragment F on Node {{ {inner} }}");

        Errors(result).Should().ContainSingle().Which.Code.Should().Be(GraphQlConstant.SelectionTooDeepErrorCode);
    }

    [Fact]
    public async Task AFullIntrospectionQuery_StaysInsideTheCaps()
    {
        // Logged-in users may introspect their schema (the console's playground); the caps must not break that.
        var executor = await BuildExecutorAsync();

        var result = await executor.ExecuteAsync(IntrospectionQuery);

        Errors(result).Should().BeEmpty();
    }

    [Fact]
    public void Rule_RejectsCapsBelowOne()
    {
        ((Action)(() => new MaxSelectionsRule(0, 1))).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => new MaxSelectionsRule(1, 0))).Should().Throw<ArgumentOutOfRangeException>();
    }

    /// <summary><c>{ node { child { … name } } }</c> with <paramref name="depth"/> levels, <c>name</c> the deepest.</summary>
    private static string Nested(int depth, bool wrap = true)
    {
        // node is level 1, name is the last level; children fill the levels between.
        var body = "name";
        for (var i = 0; i < depth - 2; i++) body = $"child {{ {body} }}";
        return wrap ? $"{{ node {{ {body} }} }}" : body;
    }

    private static IReadOnlyList<IError> Errors(IExecutionResult result) =>
        (result as IOperationResult)?.Errors ?? [];

    private static async Task<IRequestExecutor> BuildExecutorAsync()
    {
        var services = new ServiceCollection();
        services.AddGraphQLServer()
            .AddQueryType<Query>()
            .AddValidationRule((_, _) => new MaxSelectionsRule(FieldCap, DepthCap));
        var provider = services.BuildServiceProvider();
        return await provider.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
    }

    public sealed class Query
    {
        public Node GetNode() => new();
    }

    public sealed class Node
    {
        public string Name => "n";
        public Node GetChild() => new();
    }

    // GraphiQL's introspection query (fragments FullType, InputValue, TypeRef as GraphiQL sends them).
    private const string IntrospectionQuery = """
        query IntrospectionQuery {
          __schema {
            queryType { name }
            mutationType { name }
            subscriptionType { name }
            types { ...FullType }
            directives { name description locations args { ...InputValue } }
          }
        }
        fragment FullType on __Type {
          kind name description
          fields(includeDeprecated: true) { name description args { ...InputValue } type { ...TypeRef } isDeprecated deprecationReason }
          inputFields { ...InputValue }
          interfaces { ...TypeRef }
          enumValues(includeDeprecated: true) { name description isDeprecated deprecationReason }
          possibleTypes { ...TypeRef }
        }
        fragment InputValue on __InputValue { name description type { ...TypeRef } defaultValue }
        fragment TypeRef on __Type {
          kind name
          ofType { kind name ofType { kind name ofType { kind name ofType { kind name
            ofType { kind name ofType { kind name ofType { kind name ofType { kind name } } } } } } } }
        }
        """;
}
