namespace Localization.DomainService.Services
{
    /// <summary>
    /// The rules a key's <see cref="Key.Resources"/> must meet to be stored: publishing reads every entry and its
    /// <c>Culture</c>. An empty array is allowed, and so is a null or empty <c>Value</c> (an untranslated culture).
    /// </summary>
    public static class ResourcesValidator
    {
        public const string RequiredMessage = "Resources is required.";
        public const string EmptyEntryMessage = "Resources must not contain empty entries.";
        public const string CultureRequiredMessage = "Each resource needs a Culture.";
        public const string RepeatedCultureMessage = "Resources must not repeat a culture.";

        /// <summary>The messages of the rules <paramref name="resources"/> breaks, in rule order; empty when it is valid.</summary>
        public static IReadOnlyList<string> Errors(Resource[]? resources)
        {
            if (resources == null) return [RequiredMessage];

            var errors = new List<string>();
            if (resources.Any(resource => resource == null)) errors.Add(EmptyEntryMessage);

            var entries = resources.Where(resource => resource != null).ToList();
            if (entries.Any(resource => string.IsNullOrWhiteSpace(resource.Culture))) errors.Add(CultureRequiredMessage);

            var cultures = entries
                .Where(resource => !string.IsNullOrWhiteSpace(resource.Culture))
                .Select(resource => resource.Culture.Trim());
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (cultures.Any(culture => !seen.Add(culture))) errors.Add(RepeatedCultureMessage);

            return errors;
        }
    }
}
