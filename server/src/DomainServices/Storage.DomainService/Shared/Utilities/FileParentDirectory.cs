namespace Storage.DomainService.Utilities
{
    /// <summary>
    /// The parent directory a file read reports as <c>ParentDirectoryID</c>. Every write path (upload, move, copy)
    /// stores it in the <c>DirectoryId</c> element; documents written before that element replaced
    /// <c>ParentDirectoryID</c> may still carry only the legacy one. Read-only: nothing is migrated or written back.
    /// </summary>
    internal static class FileParentDirectory
    {
        /// <summary>
        /// <paramref name="directoryId"/> when it is not blank (null, empty or whitespace), otherwise the legacy
        /// value when that is not blank, otherwise null. Values are returned unchanged (not trimmed).
        /// </summary>
        internal static string? Resolve(string? directoryId, string? legacyParentDirectoryId)
        {
            if (!string.IsNullOrWhiteSpace(directoryId)) return directoryId;
            if (!string.IsNullOrWhiteSpace(legacyParentDirectoryId)) return legacyParentDirectoryId;
            return null;
        }
    }
}
