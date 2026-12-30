namespace Storage.DomainService.Enums;

/// <summary>Why a directory operation was refused, so callers can map it to a status code.</summary>
public enum DirectoryOperationStatus
{
    Succeeded = 0,
    NotFound = 1,
    /// <summary>The caller lacks the permission the operation requires.</summary>
    NotPermitted = 2,
    /// <summary>A sibling already uses this name.</summary>
    NameConflict = 3,
    ParentNotFound = 4,
    /// <summary>Permanent deletion refused because the directory still has children.</summary>
    NotEmpty = 5,
    /// <summary>
    /// The directory is a default/system root (seeded from a template). It anchors the
    /// tenant tree and cannot be moved, renamed or deleted.
    /// </summary>
    IsDefault = 6,
    /// <summary>The supplied ObjectAccessLevel does not match a known value.</summary>
    InvalidObjectAccessLevel = 7,
    /// <summary>The storage server did not delete a file's content; the directory is kept so the delete can be repeated.</summary>
    StorageDeleteFailed = 8,
}
