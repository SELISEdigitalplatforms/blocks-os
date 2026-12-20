using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Transfer
{
    /// <summary>The files of an export: workspace files by path, the lockfile (or null) and the manifest.</summary>
    public sealed record TransferBundle(IReadOnlyDictionary<string, string> Files, string? Lockfile, TransferManifest Manifest);

    /// <summary>
    /// Writes and reads export zips. Reading treats the zip as untrusted: size and file count limits, no unsafe or
    /// unknown paths (zip-slip, links, absolute paths, backslashes), per-file limits read from the data (not the header),
    /// UTF-8 text only, no duplicate or case-only clashing paths, and a manifest of a known format. Nothing is executed.
    /// </summary>
    public static class TransferZip
    {
        public const int Format = 1;
        public const string ManifestFile = "blocks-export.json";
        public const string LockfileName = "package-lock.json";
        public const long MaxZipBytes = 20L * 1024 * 1024;
        public const int MaxEntries = 500;
        public const int MaxNames = 200;
        private const int MaxManifestBytes = 64 * 1024;
        /// <summary>All files together, unpacked: guards against a zip bomb.</summary>
        private const long MaxUnpackedBytes = 32L * 1024 * 1024;
        private const int UnixFileTypeMask = 0xF000;
        private const int UnixSymlink = 0xA000;
        private const string BadManifest = "The manifest (blocks-export.json) of this zip is not valid. Make the zip again with Export.";

        private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        private static readonly JsonSerializerOptions ManifestJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

        /// <summary>A zip with the files (path order), the lockfile when given, and the manifest.</summary>
        public static byte[] Write(IReadOnlyDictionary<string, string> files, string? lockfile, TransferManifest manifest)
        {
            ArgumentNullException.ThrowIfNull(files);
            ArgumentNullException.ThrowIfNull(manifest);
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (path, content) in files.OrderBy(f => f.Key, StringComparer.Ordinal)) Add(zip, path, content, manifest.CreatedAt);
                if (lockfile is not null) Add(zip, LockfileName, lockfile, manifest.CreatedAt);
                Add(zip, ManifestFile, JsonSerializer.Serialize(manifest, ManifestJson), manifest.CreatedAt);
            }
            return buffer.ToArray();
        }

        private static void Add(ZipArchive zip, string path, string content, DateTime at)
        {
            var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
            entry.LastWriteTime = new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc));
            using var stream = entry.Open();
            var bytes = StrictUtf8.GetBytes(content);
            stream.Write(bytes, 0, bytes.Length);
        }

        /// <summary>Reads an uploaded zip; 400 (413 when too large) with the reason a person can act on.</summary>
        public static TransferBundle Read(Stream zip, long length)
        {
            ArgumentNullException.ThrowIfNull(zip);
            if (length <= 0) throw FunctionAppException.BadRequest("The file is empty.");
            if (length > MaxZipBytes) throw new FunctionAppException(413, FunctionAppCodes.TooLarge, "The zip is larger than 20 MB.");
            ZipArchive archive;
            try
            {
                archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
            }
            catch (InvalidDataException)
            {
                throw FunctionAppException.BadRequest("This file is not a zip. Choose a zip made with Export.");
            }
            using (archive)
            {
                return ReadEntries(archive);
            }
        }

        private static TransferBundle ReadEntries(ZipArchive archive)
        {
            var entries = archive.Entries.Where(e => !IsFolder(e)).ToList();
            if (entries.Count > MaxEntries) throw FunctionAppException.BadRequest($"The zip holds more than {MaxEntries} files.");
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string? lockfile = null;
            string? manifest = null;
            long unpacked = 0;
            foreach (var entry in archive.Entries)
            {
                var path = entry.FullName;
                RequireSafe(path, entry);
                if (IsFolder(entry)) continue;
                if (seen.TryGetValue(path, out var other))
                {
                    throw FunctionAppException.BadRequest(other == path
                        ? $"'{Shown(path)}' is in the zip twice."
                        : $"'{Shown(other)}' and '{Shown(path)}' differ only in letter case. Rename one of them.");
                }
                seen[path] = path;
                var text = ReadText(entry, path, LimitOf(path), ref unpacked);
                if (path == ManifestFile) manifest = text;
                else if (path == LockfileName) lockfile = text;
                else files[path] = text;
            }
            var parsed = ParseManifest(manifest);
            if (files.Count == 0) throw FunctionAppException.BadRequest("The zip has no files to import.");
            return new TransferBundle(files, lockfile, parsed);
        }

        private static bool IsFolder(ZipArchiveEntry entry) => entry.FullName.EndsWith('/') && entry.Length == 0;

        /// <summary>Zip-slip and friends: no '..', '.', absolute, drive, backslash, control characters or links; then only workspace paths.</summary>
        private static void RequireSafe(string path, ZipArchiveEntry entry)
        {
            var name = path.TrimEnd('/');
            var unsafePath = name.Length == 0 || name.StartsWith('/') || name.Contains('\\', StringComparison.Ordinal) || name.Contains(':', StringComparison.Ordinal)
                || name.Any(char.IsControl) || name.Split('/').Any(part => part is "" or "." or "..");
            if (unsafePath) throw FunctionAppException.BadRequest($"Unsafe path in the zip: '{Shown(path)}'. Only files inside the project are allowed.");
            if (((entry.ExternalAttributes >> 16) & UnixFileTypeMask) == UnixSymlink)
                throw FunctionAppException.BadRequest($"'{Shown(path)}' is a link. Links are not allowed in an export.");
            if (IsFolder(entry) || path is ManifestFile or LockfileName || WorkspacePathRules.Problem(path) is null) return;
            throw FunctionAppException.BadRequest(
                $"'{Shown(path)}' is not allowed in an export (only functions/, middleware/, lib/, init.ts, package.json, {LockfileName} and .blocks/ settings).");
        }

        private static int LimitOf(string path) => path switch
        {
            ManifestFile => MaxManifestBytes,
            LockfileName => FunctionAppLockfileService.MaxLockfileChars,
            _ => WorkspacePathRules.MaxFileBytes,
        };

        /// <summary>Reads at most <paramref name="limit"/> bytes from the data itself (a header can lie about the size).</summary>
        private static string ReadText(ZipArchiveEntry entry, string path, int limit, ref long unpacked)
        {
            byte[] bytes;
            try
            {
                using var stream = entry.Open();
                using var copy = new MemoryStream();
                var chunk = new byte[81920];
                int read;
                while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    copy.Write(chunk, 0, read);
                    if (copy.Length > limit) throw FunctionAppException.BadRequest($"'{Shown(path)}' is larger than {limit / 1024} KiB.");
                }
                bytes = copy.ToArray();
            }
            catch (InvalidDataException)
            {
                throw FunctionAppException.BadRequest($"'{Shown(path)}' cannot be unpacked. The zip is damaged.");
            }
            unpacked += bytes.Length;
            if (unpacked > MaxUnpackedBytes) throw new FunctionAppException(413, FunctionAppCodes.TooLarge, "The files of the zip are too large together.");
            try
            {
                return StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                throw FunctionAppException.BadRequest($"'{Shown(path)}' is not UTF-8 text.");
            }
        }

        private static TransferManifest ParseManifest(string? text)
        {
            if (text is null) throw FunctionAppException.BadRequest($"Not an export: {ManifestFile} is missing. Make the zip with Export.");
            JsonObject manifest;
            try
            {
                manifest = JsonNode.Parse(text) as JsonObject ?? throw new JsonException();
            }
            catch (JsonException)
            {
                throw FunctionAppException.BadRequest(BadManifest);
            }
            var format = IntOf(manifest["format"]) ?? throw FunctionAppException.BadRequest(BadManifest);
            if (format > Format) throw FunctionAppException.BadRequest($"This zip was made by a newer version (format {format}). Update this project's platform or export again from an older one.");
            if (format != Format) throw FunctionAppException.BadRequest(BadManifest);
            var configNames = NamesOf(manifest["configNames"]);
            var secretNames = NamesOf(manifest["secretNames"]);
            return new TransferManifest(format, TextOf(manifest["projectName"]) ?? string.Empty, TextOf(manifest["source"]) ?? string.Empty,
                IntOf(manifest["version"]), TextOf(manifest["commitId"]), DateTime.UtcNow, configNames, secretNames);
        }

        private static List<string> NamesOf(JsonNode? node)
        {
            if (node is null) return [];
            if (node is not JsonArray list || list.Count > MaxNames) throw FunctionAppException.BadRequest(BadManifest);
            var names = list.Select(TextOf).ToList();
            if (names.Any(n => !FunctionAppSettingsService.IsName(n))) throw FunctionAppException.BadRequest(BadManifest);
            return [.. names.Select(n => n!).Distinct(StringComparer.Ordinal)];
        }

        private static int? IntOf(JsonNode? node)
            => node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<int>(out var number) ? number : null;

        private static string? TextOf(JsonNode? node)
        {
            if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.String) return null;
            var text = value.GetValue<string>();
            return text.Length <= 200 ? text : text[..200];
        }

        /// <summary>A path as it can be shown in a message: printable and short.</summary>
        private static string Shown(string path)
        {
            var clean = new string([.. path.Select(c => char.IsControl(c) ? '?' : c)]);
            return clean.Length <= 120 ? clean : clean[..120] + "...";
        }
    }
}
