using FluentValidation;
using Localization.DomainService.Services;

namespace Localization.DomainService.Validation
{
    /// <summary>Refuses Key/GetTimelineByOperationId without an operation or with paging outside the D2 limits.</summary>
    public class GetTimelineByOperationIdRequestValidator : AbstractValidator<GetTimelineByOperationIdRequest>
    {
        public const string OperationIdRequired = "OPERATION_ID_REQUIRED";

        public GetTimelineByOperationIdRequestValidator()
        {
            RuleFor(request => request.OperationId)
                .NotEmpty()
                .WithErrorCode(OperationIdRequired)
                .WithMessage("OperationId is required.");
            RuleFor(request => request.PageSize).ValidTimelinePageSize();
            RuleFor(request => request.PageNumber).ValidTimelinePageNumber();
        }
    }
}
