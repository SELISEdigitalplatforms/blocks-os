using DataGateway.DomainService.Models.Constants;

namespace DataGateway.DomainService.GraphQL;

/// <summary>
/// Thrown by a validation rule's recursive walk when a document nests selections (through fields, inline
/// fragments and fragment spreads) deeper than <see cref="GraphQlConstant.MaxValidationRecursionDepth"/>.
/// The rule catches it and reports a <see cref="GraphQlConstant.SelectionTooDeepErrorCode"/> validation
/// error instead of letting the walk run on and overflow the stack.
///
/// A fragment chain (<c>F0</c> spreading <c>F1</c> spreading <c>F2</c> …) is flat to the parser, so the
/// parser's recursion limit never fires, yet it recurses once per link here. See finding 1527.
/// </summary>
internal sealed class SelectionDepthExceededException : Exception;
