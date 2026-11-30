using System.Text.Json;
using FluentValidation;

namespace Identifier.DomainService.Preference
{
    public class SaveBlocksUserPreferenceRequestValidator : AbstractValidator<SaveBlocksUserPreferenceRequest>
    {
        public SaveBlocksUserPreferenceRequestValidator()
        {
            RuleFor(x => x.Key)
                .Cascade(CascadeMode.Stop)
                .NotEmpty().WithMessage("Key is required.")
                .Must(BlocksUserPreferenceKeys.IsKnown).WithMessage("Key is not a known preference.");

            RuleFor(x => x.Value)
                .Cascade(CascadeMode.Stop)
                .NotEmpty().WithMessage("Value is required.")
                .MaximumLength(BlocksUserPreferenceKeys.MaxValueLength)
                .WithMessage($"Value cannot exceed {BlocksUserPreferenceKeys.MaxValueLength} characters.")
                .Must(BeJson).WithMessage("Value must be a JSON document.");
        }

        private static bool BeJson(string value)
        {
            try
            {
                using var _ = JsonDocument.Parse(value);
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }
    }
}
