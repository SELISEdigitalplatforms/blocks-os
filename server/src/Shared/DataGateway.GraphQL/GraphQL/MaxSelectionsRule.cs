using DataGateway.DomainService.Models.Constants;
using HotChocolate;
using HotChocolate.Language;
using HotChocolate.Validation;

namespace DataGateway.DomainService.GraphQL;

/// <summary>
/// Validation rule: an operation may make at most <see cref="GraphQlConstant.MaxFieldsPerOperation"/> field
/// selections and nest them at most <see cref="GraphQlConstant.MaxSelectionDepth"/> deep.
///
/// <see cref="MaxRootFieldsRule"/> bounds database calls but leaves meta fields alone, so a request could repeat
/// <c>__typename</c> under a thousand aliases, or nest selections without end, and every one would be resolved and
/// written out. Here every selection counts: aliases, meta fields, and each use of a fragment (a fragment spread
/// ten times counts ten times). Validation runs before execution, so a rejected request resolves nothing.
/// </summary>
public sealed class MaxSelectionsRule : IDocumentValidatorRule
{
    private readonly int _maxFields;
    private readonly int _maxDepth;

    public MaxSelectionsRule(int maxFields, int maxDepth)
    {
        if (maxFields < 1) throw new ArgumentOutOfRangeException(nameof(maxFields), "At least one field must be allowed.");
        if (maxDepth < 1) throw new ArgumentOutOfRangeException(nameof(maxDepth), "A depth of at least one must be allowed.");
        _maxFields = maxFields;
        _maxDepth = maxDepth;
    }

    public ushort Priority => 0;

    // The verdict depends only on the document, so HotChocolate may cache it per document.
    public bool IsCacheable => true;

    public void Validate(IDocumentValidatorContext context, DocumentNode document)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(document);

        var fragments = document.Definitions
            .OfType<FragmentDefinitionNode>()
            .GroupBy(fragment => fragment.Name.Value, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var measured = new Dictionary<string, Shape>(StringComparer.Ordinal);

        foreach (var operation in document.Definitions.OfType<OperationDefinitionNode>())
        {
            var shape = Measure(operation.SelectionSet, fragments, measured, new HashSet<string>(StringComparer.Ordinal));
            var kind = operation.Operation.ToString().ToLowerInvariant();

            if (shape.Fields > _maxFields)
            {
                context.ReportError(ErrorBuilder.New()
                    .SetMessage("The {0} selects {1} fields; at most {2} are allowed per operation.", kind, shape.Fields, _maxFields)
                    .SetCode(GraphQlConstant.TooManyFieldsErrorCode)
                    .AddLocation(operation)
                    .Build());
            }

            if (shape.Depth > _maxDepth)
            {
                context.ReportError(ErrorBuilder.New()
                    .SetMessage("The {0} nests selections {1} deep; at most {2} levels are allowed.", kind, shape.Depth, _maxDepth)
                    .SetCode(GraphQlConstant.SelectionTooDeepErrorCode)
                    .AddLocation(operation)
                    .Build());
            }
        }
    }

    /// <summary>Fields in a selection set (fragments expanded) and its depth. Each fragment is measured once.</summary>
    private static Shape Measure(
        SelectionSetNode selectionSet,
        IReadOnlyDictionary<string, FragmentDefinitionNode> fragments,
        Dictionary<string, Shape> measured,
        HashSet<string> inProgress)
    {
        long fields = 0;
        var depth = 0;

        foreach (var selection in selectionSet.Selections)
        {
            Shape inner;
            switch (selection)
            {
                case FieldNode field:
                    inner = field.SelectionSet is null
                        ? new Shape(0, 0)
                        : Measure(field.SelectionSet, fragments, measured, inProgress);
                    fields = Add(fields, Add(1, inner.Fields));
                    depth = Math.Max(depth, inner.Depth + 1);
                    break;

                case InlineFragmentNode inlineFragment:
                    inner = Measure(inlineFragment.SelectionSet, fragments, measured, inProgress);
                    fields = Add(fields, inner.Fields);
                    depth = Math.Max(depth, inner.Depth);
                    break;

                case FragmentSpreadNode spread:
                    var name = spread.Name.Value;
                    if (!measured.TryGetValue(name, out inner))
                    {
                        // An unknown fragment or a cycle is reported by HotChocolate's own rules; count nothing for it.
                        if (!fragments.TryGetValue(name, out var fragment) || !inProgress.Add(name))
                            break;
                        inner = Measure(fragment.SelectionSet, fragments, measured, inProgress);
                        inProgress.Remove(name);
                        measured[name] = inner;
                    }

                    fields = Add(fields, inner.Fields);
                    depth = Math.Max(depth, inner.Depth);
                    break;
            }
        }

        return new Shape(fields, depth);
    }

    // Fragments used many times multiply; saturate rather than overflow.
    private static long Add(long a, long b) => a > long.MaxValue - b ? long.MaxValue : a + b;

    private readonly record struct Shape(long Fields, int Depth);
}
