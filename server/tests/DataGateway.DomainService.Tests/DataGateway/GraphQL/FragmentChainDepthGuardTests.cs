using System.Text;
using DataGateway.DomainService.GraphQL;
using DataGateway.DomainService.Models.Constants;
using FluentAssertions;
using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;

namespace DataGateway.DomainService.Tests.GraphQL;

/// <summary>
/// Finding 1527. A chain of distinct fragments, each spreading the next, is flat to the parser — so the
/// parser's own recursion limit never fires — yet it makes every recursive document walk descend once per
/// link. Three of our walkers (<see cref="GraphQLIntrospectionHelper"/>, <see cref="MaxSelectionsRule"/>,
/// <see cref="MaxRootFieldsRule"/>) used to recurse to a stack overflow and kill the worker on such a chain.
/// Each now caps its recursion at <see cref="GraphQlConstant.MaxValidationRecursionDepth"/> and rejects the
/// document instead of crashing. These tests would fail by crashing the test process, not by assertion, if a
/// guard were removed.
/// </summary>
public class FragmentChainDepthGuardTests
{
    /// <summary>
    /// A flat fragment chain <c>{ ...F0 } fragment F0 on Query { ...F1 } … fragment F(n-1) on Query { __typename }</c>:
    /// shallow to the parser, but recurses <paramref name="links"/> deep when any walk follows the spreads.
    /// </summary>
    private static string FragmentChain(int links)
    {
        var sb = new StringBuilder("{ ...F0 }");
        for (var i = 0; i < links; i++)
        {
            sb.Append(" fragment F").Append(i).Append(" on Query { ")
              .Append(i == links - 1 ? "__typename" : "...F" + (i + 1))
              .Append(" }");
        }

        return sb.ToString();
    }

    // Past the recursion cap, yet below HotChocolate's own selection-set-depth limit (200), so the guard
    // under test — not HotChocolate — is what rejects the document.
    private const int PastGuardBelowHotChocolate = GraphQlConstant.MaxValidationRecursionDepth + 32;

    // Far past any limit: proves the whole pipeline rejects rather than crashes, whoever catches it first.
    private const int FarPastEveryLimit = 20_000;

    // --- #3: GraphQLIntrospectionHelper (pre-auth, runs before HotChocolate) ---

    [Fact]
    public void IntrospectionHelper_DeepFragmentChain_IsRefusedNotCrashed()
    {
        var document = Utf8GraphQLParser.Parse(FragmentChain(FarPastEveryLimit));

        var containsIntrospection = GraphQLIntrospectionHelper.ContainsIntrospectionQuery(document);

        containsIntrospection.Should().BeTrue(
            "a document too deep to walk safely is refused at the anonymous-introspection gate, not walked to a stack overflow");
    }

    [Fact]
    public void IntrospectionHelper_RealIntrospection_StillDetected()
    {
        var document = Utf8GraphQLParser.Parse("{ __schema { types { name } } }");
        GraphQLIntrospectionHelper.ContainsIntrospectionQuery(document).Should().BeTrue();
    }

    [Fact]
    public void IntrospectionHelper_ShallowNonIntrospection_NotFlagged()
    {
        var document = Utf8GraphQLParser.Parse("{ alpha beta gamma }");
        GraphQLIntrospectionHelper.ContainsIntrospectionQuery(document).Should().BeFalse();
    }

    // --- #2: MaxSelectionsRule ---

    [Fact]
    public async Task MaxSelectionsRule_DeepFragmentChain_RejectedByGuard()
    {
        var executor = await BuildExecutorAsync(b => b.AddValidationRule((_, _) => new MaxSelectionsRule(500, 15)));

        var result = await executor.ExecuteAsync(FragmentChain(PastGuardBelowHotChocolate));

        Errors(result).Should().Contain(e => e.Code == GraphQlConstant.SelectionTooDeepErrorCode);
    }

    // --- MaxRootFieldsRule (same bug class, found while sweeping) ---

    [Fact]
    public async Task MaxRootFieldsRule_DeepFragmentChain_RejectedByGuard()
    {
        var executor = await BuildExecutorAsync(b => b.AddValidationRule((_, _) => new MaxRootFieldsRule(10)));

        var result = await executor.ExecuteAsync(FragmentChain(PastGuardBelowHotChocolate));

        Errors(result).Should().Contain(e => e.Code == GraphQlConstant.SelectionTooDeepErrorCode);
    }

    // --- End to end: both rules plus HotChocolate's own limits, huge chain ---

    [Fact]
    public async Task AllRules_HugeFragmentChain_RejectedNotCrashed()
    {
        var executor = await BuildExecutorAsync(b => b
            .AddValidationRule((_, _) => new MaxSelectionsRule(500, 15))
            .AddValidationRule((_, _) => new MaxRootFieldsRule(10)));

        var result = await executor.ExecuteAsync(FragmentChain(FarPastEveryLimit));

        Errors(result).Should().NotBeEmpty("the chain must be rejected during validation, never executed or crashed");
    }

    private static IReadOnlyList<IError> Errors(IExecutionResult result) =>
        (result as IOperationResult)?.Errors ?? [];

    private static async Task<IRequestExecutor> BuildExecutorAsync(Action<IRequestExecutorBuilder> configure)
    {
        var services = new ServiceCollection();
        var builder = services.AddGraphQLServer().AddQueryType<Query>();
        configure(builder);
        var provider = services.BuildServiceProvider();
        return await provider.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();
    }

    public sealed class Query
    {
        public string Hello => "world";
    }
}
