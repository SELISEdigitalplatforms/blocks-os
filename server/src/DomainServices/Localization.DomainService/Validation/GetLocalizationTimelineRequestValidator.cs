using FluentValidation;
using Localization.DomainService.Services;

namespace Localization.DomainService.Validation
{
    /// <summary>Refuses Key/GetLocalizationTimeline paging and sorting outside the D2 limits.</summary>
    public class GetLocalizationTimelineRequestValidator : AbstractValidator<GetLocalizationTimelineRequest>
    {
        public GetLocalizationTimelineRequestValidator()
        {
            RuleFor(request => request.PageSize).ValidTimelinePageSize();
            RuleFor(request => request.PageNumber).ValidTimelinePageNumber();
            RuleFor(request => request.SortProperty).ValidTimelineSortProperty();
        }
    }
}
