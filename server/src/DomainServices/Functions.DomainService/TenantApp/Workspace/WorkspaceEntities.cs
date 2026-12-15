using MongoDB.Bson.Serialization.Attributes;

namespace Functions.DomainService.TenantApp.Workspace
{
    // The tenant workspace, git-like in Mongo (no git server). Files are stored once by content hash (blobs); a
    // commit and a working copy are lists of (path, hash). Function and middleware settings are OS-managed files
    // under .blocks/ (merged, diffed and restored like code; left out of the build files).

    /// <summary>One file of a snapshot.</summary>
    public sealed class WorkspaceFileRef
    {
        public string Path { get; set; } = string.Empty;
        public string Hash { get; set; } = string.Empty;
        public int Size { get; set; }
    }

    /// <summary>The content hashes of one conflicting path: base (common ancestor), theirs (the head), yours (the working copy). Null = absent on that side.</summary>
    public sealed class WorkspaceConflictSide
    {
        public string Path { get; set; } = string.Empty;
        public string? BaseHash { get; set; }
        public string? TheirsHash { get; set; }
        public string? YoursHash { get; set; }
    }

    /// <summary>A file's content, stored once per tenant and hash.</summary>
    [BsonIgnoreExtraElements]
    public sealed class WorkspaceBlobEntity
    {
        /// <summary><c>&lt;tenantId&gt;:&lt;sha256&gt;</c>.</summary>
        [BsonId] public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string Hash { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
    }

    /// <summary>A commit: author, message, parent and the full file list.</summary>
    [BsonIgnoreExtraElements]
    public sealed class WorkspaceCommitEntity
    {
        [BsonId] public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string? ParentId { get; set; }
        /// <summary>The base of the working copy when the commit merged a newer head (null for a plain commit).</summary>
        public string? MergeBaseId { get; set; }
        public string AuthorId { get; set; } = string.Empty;
        public string? AuthorEmail { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public List<WorkspaceFileRef> Files { get; set; } = [];
        /// <summary>Not stored (null is left out): the size of <see cref="Files"/>, set by the history query, which leaves the file list out.</summary>
        [BsonIgnoreIfNull] public int? FileCount { get; set; }
    }

    /// <summary>The tenant's head (one branch). <see cref="Version"/> makes head moves compare-and-swap.</summary>
    [BsonIgnoreExtraElements]
    public sealed class WorkspaceHeadEntity
    {
        /// <summary><c>&lt;tenantId&gt;:main</c>.</summary>
        [BsonId] public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string? CommitId { get; set; }
        public long Version { get; set; }
        public DateTime UpdatedAt { get; set; }
        /// <summary>Not stored: the commit the stored head named when it is no longer stored (<c>WorkspaceDrafts.HeadAsync</c>).</summary>
        [BsonIgnore] public string? MissingCommitId { get; set; }
    }

    /// <summary>A user's working copy: changes not committed yet, on top of <see cref="BaseCommitId"/>.</summary>
    [BsonIgnoreExtraElements]
    public sealed class WorkingCopyEntity
    {
        /// <summary><c>&lt;tenantId&gt;:&lt;userId&gt;</c>.</summary>
        [BsonId] public string Id { get; set; } = string.Empty;
        public string TenantId { get; set; } = string.Empty;
        public string UserId { get; set; } = string.Empty;
        public string? BaseCommitId { get; set; }
        public List<WorkspaceFileRef> Files { get; set; } = [];
        /// <summary>Paths left with conflict markers by the last merge; a commit is refused while any still has them.</summary>
        public List<string> Conflicts { get; set; } = [];
        /// <summary>The three sides of each conflict of the last merge (for the side-by-side view); cleared with the conflict.</summary>
        public List<WorkspaceConflictSide> ConflictSides { get; set; } = [];
        /// <summary>The base commit of the last merge that left conflicts (the "base" side), or null.</summary>
        public string? ConflictBaseCommitId { get; set; }
        /// <summary>Grows with every save; a save names the version it was made on (optimistic concurrency).</summary>
        public long Version { get; set; }
        public DateTime UpdatedAt { get; set; }
        /// <summary>Not stored: why the draft was started or moved because a commit was missing (<c>WorkspaceDrafts</c> codes), or null.</summary>
        [BsonIgnore] public string? Notice { get; set; }
    }
}
