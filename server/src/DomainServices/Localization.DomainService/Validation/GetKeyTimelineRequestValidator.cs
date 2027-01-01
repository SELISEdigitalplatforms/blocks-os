using FluentValidation;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;

namespace Localization.DomainService.Validation
{
    /// <summary>
    /// Refuses Key/GetTimeline paging and sorting that would read without limit, fail in MongoDB or sort by an arbitrary
    /// field (D2). Each rule's error code is the API error code the client branches on.
    /// </summary>
    public class GetKeyTimelineRequestValidator : AbstractValidator<GetKeyTimelineRequest>
    {
        public GetKeyTimelineRequestValidator()
        {
            RuleFor(request => request.PageSize).ValidTimelinePageSize();
            RuleFor(request => request.PageNumber).ValidTimelinePageNumber();
            RuleFor(request => request.SortProperty).ValidTimelineSortProperty();
        }
    }

    /// <summary>The paging and sort rules shared by the key timeline validators.</summary>
    public static class TimelineRequestRules
    {
        public static IRuleBuilderOptions<T, int> ValidTimelinePageSize<T>(this IRuleBuilder<T, int> rule) =>
            rule.InclusiveBetween(1, KeyTimelineRepository.MaxTimelinePageSize)
                .WithErrorCode(KeyListErrorCodes.InvalidPageSize)
                .WithMessage($"PageSize must be between 1 and {KeyTimelineRepository.MaxTimelinePageSize}.");

        public static IRuleBuilderOptions<T, int> ValidTimelinePageNumber<T>(this IRuleBuilder<T, int> rule) =>
            rule.GreaterThanOrEqualTo(1)
                .WithErrorCode(KeyListErrorCodes.InvalidPageNumber)
                .WithMessage("PageNumber must be 1 or more.");

        public static IRuleBuilderOptions<T, string?> ValidTimelineSortProperty<T>(this IRuleBuilder<T, string?> rule) =>
            rule.Must(sort => KeyTimelineRepository.ResolveTimelineSortField(sort) != null)
                .WithErrorCode(KeyListErrorCodes.InvalidSortProperty)
                .WithMessage($"SortProperty must be one of: {string.Join(", ", KeyTimelineRepository.TimelineSortFields)}.");
    }
}
