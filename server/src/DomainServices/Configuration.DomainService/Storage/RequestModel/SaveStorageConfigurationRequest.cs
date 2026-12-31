namespace Configuration.DomainService.Storage.RequestModel
{
    public class SaveStorageConfigurationRequest
    {
        // Nullable, not just optional in FluentValidation: with <Nullable>enable</Nullable> and
        // [ApiController] (see StorageController), ASP.NET Core treats a non-nullable reference-type
        // property as implicitly [Required] during model binding, which runs - and can 400 - before
        // the controller action or FluentValidation ever executes. An update legitimately omits both
        // (StorageConfigurationValidator only requires them when !UpdateRequest), so they must be
        // nullable here or every update would be rejected before validation gets a chance to allow it.
        public string? Name { get; set; }
        public string? ConnectionString { get; set; }
        public string? SecretKey { get; set; }
        public string? AccessKey { get; set; }
        public string? StorageStrategy { get; set; }
        public string? CloudStorageRegionEndPoint { get; set; }
        public bool UpdateRequest { get; set; }
        public string? ItemId { get; set; }

        #region LocalStorage

        public string? Host { get; set; }
        public string? Port { get; set; }
        public string? UserName { get; set; }
        public string? Password { get; set; }
        public string? RemoteBasePath { get; set; }

        /// <summary>
        /// SFTP only, optional: the SHA-256 fingerprints (<c>SHA256:...</c>, comma-separated) of the host keys the server
        /// may present. Can be changed later, for when the server gets a new key: on an update null keeps the stored
        /// value and an empty text removes it, which turns the check off.
        /// </summary>
        public string? HostKeyFingerprint { get; set; }

        #endregion

        #region Phase1UploadSecurity

        /// <summary>Lifetime of a generated upload URL, in seconds. Omit/null to keep blocks-data's default (600).</summary>
        public int? UploadUrlExpirySeconds { get; set; }

        /// <summary>Lifetime of a generated download URL, in seconds. Omit/null to keep blocks-data's default (300).</summary>
        public int? DownloadUrlExpirySeconds { get; set; }

        /// <summary>Maximum accepted upload size, in bytes. Omit/null to keep blocks-data's default (5 MiB).</summary>
        public long? MaxFileSizeInBytes { get; set; }

        /// <summary>Access modifiers ("Public"/"Private") for which upload completion is required. Omit/empty for none.</summary>
        public List<string>? UploadCompletionRequiredFor { get; set; }

        #endregion
    }
}

