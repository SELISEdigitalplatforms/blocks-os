namespace Scheduler.DomainService.Transfer
{
    /// <summary>The codes only the schedule transfer raises (spec #285 6.7); the shared ones are S1's DataTransferCodes.</summary>
    public static class ScheduleTransferCodes
    {
        // Export request and job.
        /// <summary>The retired file read: import files go to Storage first.</summary>
        public const string PreviewRequired = "PREVIEW_REQUIRED";

        public const string ExportSelectionInvalid = "EXPORT_SELECTION_INVALID";
        public const string ScheduleNotFound = "SCHEDULE_NOT_FOUND";

        // Row reasons, in check order (preview, apply request and apply job).
        public const string ItemInvalid = "ITEM_INVALID";
        public const string NameRequired = "NAME_REQUIRED";
        public const string CronInvalid = "CRON_INVALID";
        public const string TimeZoneInvalid = "TIME_ZONE_INVALID";
        public const string UrlInvalid = "URL_INVALID";
        public const string DateRangeInvalid = "DATE_RANGE_INVALID";

        // Preview warning on organizationId, and apply row reason.
        public const string OrganizationNotFound = "ORGANIZATION_NOT_FOUND";
    }
}
