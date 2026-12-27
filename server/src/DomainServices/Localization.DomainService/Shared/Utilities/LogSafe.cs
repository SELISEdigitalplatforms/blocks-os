namespace Localization.DomainService.Shared.Utilities
{
    /// <summary>Makes a request-derived value safe to log.</summary>
    public static class LogSafe
    {
        /// <summary>
        /// The value without carriage returns and line feeds, so an id or name taken from a request
        /// cannot forge log entries. Null stays null.
        /// </summary>
        public static string? Value(string? value) =>
            value?.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal);
    }
}
