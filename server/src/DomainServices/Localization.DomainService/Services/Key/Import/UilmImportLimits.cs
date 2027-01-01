namespace Localization.DomainService.Services.Import
{
    /// <summary>The limits every Localization key import applies: the review, the apply re-check and the worker.</summary>
    public static class UilmImportLimits
    {
        // Benchmark (UilmImportBenchmarkTests, BLOCKS_UILM_IMPORT_PERF=1; bot host, Release, MongoIntegrationFixture,
        // median of 3 warm runs; 2026-12-07). 20,000 keys at today's limits. Worker step, before (dev ec90233d) -> after
        // (e50dede3, chunked writes that skip unchanged keys):
        //   first import, all new (a):   JSON 5 lang 17468 -> 1582 ms, 10 lang 11910 -> 2304 ms,
        //                                CSV  5 lang 12658 -> 1147 ms, 10 lang 13477 -> 1345 ms,
        //                                XLSX 5 lang 13399 -> 1849 ms, 10 lang 15223 -> 2206 ms.
        //   re-import, 50 changed (b):   JSON 5 lang 17516 -> 2482 ms, 10 lang 27709 -> 3049 ms,
        //                                CSV  5 lang 19913 -> 1825 ms, 10 lang 26412 -> 2121 ms,
        //                                XLSX 5 lang 21887 -> 2551 ms, 10 lang 24472 -> 3003 ms,
        //                                keys written and timeline rows 20,000 -> 50; update commands 20,043 -> 5.
        //   2 concurrent (b), JSON 10 lang: both imports 32745 -> 13874 ms; worker alloc 3068 -> 905 MB.
        // Analysis and apply are unchanged in this phase (about 1-4 s each); peak working set at most 1.6 GB.
        //
        // #305 limits (D3, D16; 2026-12-08, bot host 16 cores, load 1.8-3.1, Release, 2 imports at once, median of 3,
        // tenant key indexes in place). Thresholds: preview <= 2 s, status <= 1 s, apply <= 10 s, analysis and worker
        // <= 10 min, peak working set <= 2048 MiB. Worst workload per size (preview / status / analysis / apply / worker
        // ms, peak MiB; the worse of 2 runs where rerun; file sizes in MiB):
        //   20,000 keys, 12 workloads:  all pass; max 550 / 2 / 2998 / 498 / 3611, 622 MiB.
        //   50,000 keys, 12 workloads:  all pass; max 1136 / 6 / 8359 / 1191 / 8330, 1109 MiB.
        //   50,000 keys near 50 MB:     M-J 49.0 1121 / 1 / 7527 / 795 / 9655, 1272 MiB; M-C 49.5 951 / 1 / 5165 /
        //                               792 / 8778, 1385 MiB; M-X 48.8 1385 / 2 / 12247 / 1017 / 14345, 1984 MiB. Pass.
        //   100,000 keys:               fails: J10b 2130 ms preview and 2120 MiB (rerun 2057 MiB), N-X 2252 ms and
        //                               2117 MiB (rerun 2392 MiB); preview 1771-2252 ms across the 15 workloads.
        // So MaxKeyRows = 50,000 (largest passing count) and MaxFileBytes = 49 MB (the largest passing file, M-C, 49.5 MiB,
        // rounded down to whole MB; the 100,000-key near-50 MB workloads do not all pass).
        //
        // XLF (#416 §5; 2026-12-22, bot host, Release, 2 imports at once, median of 3, the same thresholds). A translation
        // file (source and one target) into one module; preview / status / analysis / apply / worker ms, peak MiB:
        //   L-20k  (2.1 MiB):  353 / 2 / 1051 / 213 / 1972, 384 MiB.     L-50k (5.2 MiB):  895 / 1 / 2434 / 537 / 4456, 562 MiB.
        //   L-M    (48.7 MiB, 50,000 long units): 898 / 1 / 3531 / 477 / 5788, 898 MiB.
        //   L-I-20k (inline elements in 10% of the units): 349 / 1 / 952 / 197 / 1604, 367 MiB.
        //   L-R-20k (the unchanged file again; nothing to write): 328 / 1 / 1251 / 324 / -, 415 MiB. All pass.
        // The generated XLF export, 20,000 keys x 5 languages (UilmXlfExportBenchmarkTests, median of 3 warm runs):
        // 581 ms before #416 (dev d6ea36db), 431-499 ms after; the budget is 120% of before.
        /// <summary>The largest import file: 49 MB.</summary>
        public const long MaxFileBytes = 49 * 1024 * 1024;

        /// <summary>The most key rows one file may hold.</summary>
        public const int MaxKeyRows = 50_000;

        /// <summary>
        /// The most an XLSX may expand to (the sum of its uncompressed parts) before its cells are read: ten times
        /// <see cref="MaxFileBytes"/>. Guards against a decompression bomb.
        /// </summary>
        public const long MaxXlsxUncompressedBytes = 10 * MaxFileBytes;

        /// <summary>
        /// The most distinct cultures one file may name: CSV/XLSX culture columns, or JSON <c>Culture</c> values (A1). Above
        /// the number of ISO 639-1 languages (184), so no real project reaches it.
        /// </summary>
        public const int MaxCultureColumns = 200;

        /// <summary>The most header columns a CSV or XLSX may have: every culture, its length column and the 5 system columns.</summary>
        public const int MaxHeaderColumns = (2 * MaxCultureColumns) + 5;

        /// <summary>The most structure problems one error lists.</summary>
        public const int MaxProblems = 20;

        /// <summary>The most sample names one warning lists.</summary>
        public const int MaxWarningSamples = 5;

        /// <summary>A file id is 1 to 128 characters after trimming.</summary>
        public const int MaxFileIdLength = 128;

        /// <summary>The longest new module name an XLF import takes after trimming, as the New module dialog (spec #416 §6.1).</summary>
        public const int MaxModuleNameLength = 50;

        /// <summary>How long a review can be applied or paged: counted from when it became ready (or failed, or was applied).</summary>
        public static readonly TimeSpan ReviewLifetime = TimeSpan.FromMinutes(60);

        /// <summary>A review still analysing this long after it was created has failed with <c>ANALYSIS_TIMED_OUT</c>.</summary>
        public static readonly TimeSpan AnalysisTimeout = TimeSpan.FromMinutes(30);

        /// <summary>How long the rows of an applied review outlive it, so a queued import can still read them.</summary>
        public static readonly TimeSpan AppliedRowsGrace = ReviewLifetime;

        public const int DefaultReviewPageSize = 50;
        public const int MaxReviewPageSize = 100;
        public const int MaxReviewSearchLength = 200;

        /// <summary>Review rows are inserted this many at a time.</summary>
        public const int ReviewRowInsertBatch = 1000;

        /// <summary>The import writes key updates, key inserts and their timeline rows this many at a time.</summary>
        public const int WriteChunkSize = 1000;

        /// <summary>The stored keys of an import are looked up this many (module id, key name) pairs at a time.</summary>
        public const int LookupChunkSize = 1000;

        /// <summary>How long the download of an import file may take (a 49 MB file at about 0.7 Mbit/s).</summary>
        public static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);
    }
}
