using Blocks.Genesis;

namespace DomainService.Storage
{
    public class DeleteFileRequest
    {
        public string FileId { get; set; }
        /// <summary>
        /// Used only for a file without a stored configuration, or whose configuration no longer exists. Otherwise the
        /// content is deleted from the configuration the file was stored with.
        /// </summary>
        public string? ConfigurationName { get; set; } = null;
        public string? EventQueueName { get; set; }
        /// <summary>
        /// When false, the file is moved to trash and can later be restored or permanently
        /// removed through the object-trash endpoints. Permanent deletion is the default.
        /// </summary>
        public bool Permanent { get; set; } = true;
    }
}
