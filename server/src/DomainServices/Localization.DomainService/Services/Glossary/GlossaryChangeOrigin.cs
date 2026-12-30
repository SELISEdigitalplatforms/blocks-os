using Localization.DomainService.Repositories;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// Where a glossary save comes from, for its history entry: the <see cref="GlossaryHistorySources"/> value and the
    /// operation id shared by every entry of one request, import job or tagging call.
    /// </summary>
    public sealed record GlossaryChangeOrigin(string Source, string OperationId)
    {
        /// <summary>A save through <c>Glossary/Save</c> (or any caller that names no origin), with a new operation id.</summary>
        public static GlossaryChangeOrigin NewSave() => new(GlossaryHistorySources.Save, Guid.NewGuid().ToString());

        /// <summary>A restore through <c>Glossary/Restore</c>, with a new operation id.</summary>
        public static GlossaryChangeOrigin NewRestore() => new(GlossaryHistorySources.Restore, Guid.NewGuid().ToString());

        /// <summary>One origin for a whole glossary import job, with a new operation id.</summary>
        public static GlossaryChangeOrigin NewImport() => new(GlossaryHistorySources.Import, Guid.NewGuid().ToString());
    }
}
