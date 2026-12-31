using FluentValidation;
using Storage.DomainService.Services;
using Storage.DomainService.Storage.Validators;
using Storage.DomainService.Utilities;

namespace DomainService.Storage.Validators
{
    public class LocalStorageUploadRequestValidator : AbstractValidator<LocalStorageUploadRequest>
    {
        public LocalStorageUploadRequestValidator(IFileDirectoryRepository directoryRepository)
        {

            // One message per property: a blank name reports only "Name is required.".
            RuleFor(x => x.Name)
                .Cascade(CascadeMode.Stop)
                .NotEmpty()
                .WithMessage("Name is required.")
                .Must(name => Path.HasExtension(name))
                .WithMessage("File name must have an extension.")
                .Must(name =>
                {
                    var ext = Path.GetExtension(name).ToLower();
                    return !UnsupportedFile.Extensions.Contains(ext);
                })
                .WithMessage(x => $"File extension {Path.GetExtension(x.Name).ToLower()} is not supported.")
                // Also for a new version: the name is the last part of the stored path.
                .Must(name => StorageKeySanitizer.IsPathSegment(name.TrimStart('/')))
                .WithMessage(DmsValidationRules.UnusableNameMessage);

            // The caller may choose the id of a new file; it is a folder in the stored path.
            RuleFor(x => x.ItemId)
                .Must(StorageKeySanitizer.IsPathSegment)
                .WithMessage("ItemId must not contain a path separator or be a relative path.")
                .When(x => !string.IsNullOrEmpty(x.ItemId));

            RuleFor(x => x.File)
                .NotEmpty()
                .WithMessage("File is required.");

            RuleFor(x => x.ConfigurationName)
                .NotEmpty()
                .WithMessage("Configuration Name should not be empty. Remove this field only if you wish to use the default configuration.")
                .When(x => x.ConfigurationName != null);

            RuleFor(x => x.ObjectAccessLevel)
                .Must(DmsValidationRules.BeAValidObjectAccessLevel)
                .WithMessage("ObjectAccessLevel must be 'Creator' or 'Organization'.");
        }
    }
}
