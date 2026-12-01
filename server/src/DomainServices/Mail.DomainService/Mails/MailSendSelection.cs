using Mail.DomainService.Entities;
using EmailTemplate = Blocks.Genesis.Entities.Os.EmailTemplate;

namespace Mail.DomainService.Mails
{
    /// <summary>
    /// The template chosen for a send. <see cref="TiedTemplateIds"/> lists every template that shared the winning
    /// rank (same Name and Language in the same organization; nothing enforces uniqueness), lowest ItemId first;
    /// it is empty when the choice was unambiguous. The lookup reads at most 3 templates, so it lists at most 3.
    /// </summary>
    public sealed record EmailTemplateChoice(EmailTemplate? Template, IReadOnlyList<string> TiedTemplateIds)
    {
        public static readonly EmailTemplateChoice None = new(null, []);
    }

    /// <summary>Which step of the configuration chain chose the configuration.</summary>
    public enum MailConfigurationSource
    {
        None,
        Template,
        OrganizationDefault,

        /// <summary>
        /// A Default organization configuration whose <see cref="MailServerConfiguration.DefaultForOrganizationIds"/> lists
        /// the sending organization, which has no default of its own.
        /// </summary>
        OrganizationSharedDefault,

        /// <summary>The project default (<see cref="MailServerConfiguration.IsProjectFallback"/>).</summary>
        ProjectFallback,

        /// <summary>The platform record (<see cref="MailServerConfiguration.IsDefault"/>); logged as <c>project-default</c> as before.</summary>
        ProjectDefault
    }

    /// <summary>
    /// The outbound configuration chosen for a send, and the step that chose it. <see cref="TiedConfigurationIds"/> lists
    /// every shared configuration that listed the organization when several did (only while two assignments race),
    /// lowest ItemId first; it is empty otherwise.
    /// </summary>
    public sealed record MailServerConfigurationChoice(MailServerConfiguration? Configuration, MailConfigurationSource Source)
    {
        public static readonly MailServerConfigurationChoice None = new(null, MailConfigurationSource.None);

        public IReadOnlyList<string> TiedConfigurationIds { get; init; } = [];

        /// <summary>The value logged as <c>configurationSource</c>.</summary>
        public string SourceName => Source switch
        {
            MailConfigurationSource.Template => "template",
            MailConfigurationSource.OrganizationDefault => "organization-default",
            MailConfigurationSource.OrganizationSharedDefault => "organization-shared-default",
            MailConfigurationSource.ProjectFallback => "project-fallback",
            MailConfigurationSource.ProjectDefault => "project-default",
            _ => "none"
        };
    }
}
