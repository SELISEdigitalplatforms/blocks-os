namespace Localization.DomainService.Services.Import
{
    /// <summary>The limits every Localization key import applies: the review, the apply re-check and the worker.</summary>
    public static class UilmImportLimits
    {
        /// <summary>The largest import file: 10 MB.</summary>
        public const long MaxFileBytes = 10 * 1024 * 1024;

        /// <summary>The most key rows one file may hold.</summary>
        public const int MaxKeyRows = 20_000;

        /// <summary>
        /// The most an XLSX may expand to (the sum of its uncompressed parts) before ClosedXML loads it: ten times
        /// <see cref="MaxFileBytes"/>, far above a real 20,000-key sheet. Guards against a decompression bomb.
        /// </summary>
        public const long MaxXlsxUncompressedBytes = 100L * 1024 * 1024;

        /// <summary>The most structure problems one error lists.</summary>
        public const int MaxProblems = 20;

        /// <summary>The most sample names one warning lists.</summary>
        public const int MaxWarningSamples = 5;

        /// <summary>A file id is 1 to 128 characters after trimming.</summary>
        public const int MaxFileIdLength = 128;

        /// <summary>How long a review can be applied or paged.</summary>
        public static readonly TimeSpan ReviewLifetime = TimeSpan.FromMinutes(60);

        public const int DefaultReviewPageSize = 50;
        public const int MaxReviewPageSize = 100;
        public const int MaxReviewSearchLength = 200;

        /// <summary>Review rows are inserted this many at a time.</summary>
        public const int ReviewRowInsertBatch = 1000;

        /// <summary>The import writes key updates, key inserts and their timeline rows this many at a time.</summary>
        public const int WriteChunkSize = 1000;

        /// <summary>The stored keys of an import are looked up this many (module id, key name) pairs at a time.</summary>
        public const int LookupChunkSize = 1000;

        /// <summary>How long the download of an import file may take (a 50 MB file at about 0.7 Mbit/s).</summary>
        public static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);
    }
}
