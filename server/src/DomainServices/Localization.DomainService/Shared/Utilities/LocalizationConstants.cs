namespace Localization.DomainService.Utilities
{
    /// <summary>Names that are part of the public contract and must not change.</summary>
    public static class LocalizationConstants
    {
        /// <summary>The service part of every permission string: <c>blocks-localization::&lt;resource&gt;::&lt;action&gt;</c>.</summary>
        public const string PermissionService = "blocks-localization";

        /// <summary>Builds a permission string from the part after the service, e.g. <c>key::gets</c>.</summary>
        public static string Permission(string resourceAndAction) => $"{PermissionService}::{resourceAndAction}";
    }
}
