namespace Monitor.DomainService.Validators
{
    internal static class MonitorUrlMessages
    {
        /// <summary>One answer for an internal and an unknown host, so a save cannot be used to find internal names.</summary>
        public const string NotPublic =
            "URL must use a public domain name. IP addresses and internal or unknown hosts are not allowed.";
    }
}
