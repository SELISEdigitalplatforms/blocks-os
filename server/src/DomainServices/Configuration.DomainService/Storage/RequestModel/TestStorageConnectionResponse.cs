using Blocks.Genesis;

namespace Configuration.DomainService.Storage.RequestModel
{
    /// <summary>
    /// The result of a connection test. <see cref="BaseResponse.IsSuccess"/> is true only for <c>connected</c>;
    /// <see cref="BaseResponse.Errors"/> has the invalid fields when no connection was tried.
    /// </summary>
    public class TestStorageConnectionResponse : BaseResponse
    {
        /// <summary>One of <see cref="StorageConnectionTestStatus"/>; null when a field is invalid.</summary>
        public string? Status { get; set; }

        /// <summary>The host key the server presented (<c>SHA256:...</c>), to compare with the one from the provider.</summary>
        public string? HostKeyFingerprint { get; set; }
    }

    /// <summary>The values of <see cref="TestStorageConnectionResponse.Status"/>.</summary>
    public static class StorageConnectionTestStatus
    {
        public const string Connected = "connected";
        public const string ServerNotReached = "server_not_reached";
        public const string HostKeyRefused = "host_key_refused";
        public const string LoginRefused = "login_refused";
        public const string FolderNotWritable = "folder_not_writable";
    }
}
