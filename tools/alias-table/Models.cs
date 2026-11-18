namespace AliasTable;

/// <summary>One endpoint of the parity snapshot (<c>server/tests/Api.Tests/Parity/snapshot/&lt;area&gt;.json</c>).</summary>
public sealed record SnapshotEndpoint(string Area, string Method, string Template, bool Anonymous, string Source = "");

/// <summary>One path rule of an old host's ingress. <paramref name="Path"/> is a prefix, as in a Kubernetes Ingress.</summary>
public sealed record IngressPath(string Path, bool WebSocket = false, string? BackendService = null);

/// <summary>
/// An old Api host's ingress. <paramref name="Area"/> is the area the old service became (os, data, logic,
/// localization, monitor; the mailbox host is logic). <paramref name="Settings"/> are the nginx limits found on its
/// ingress. <paramref name="Mailbox"/>: the host of logic's MailBoxSyncService (SES). <paramref name="Warnings"/>:
/// things in the ingress that change paths and need a human look.
/// </summary>
public sealed record IngressDefinition(
    string Host,
    string Area,
    IReadOnlyList<IngressPath> Paths,
    IngressSettings? Settings = null,
    bool Mailbox = false,
    IReadOnlyList<string>? Warnings = null);

/// <summary>Limits an ingress sets; null means the ingress does not set it (the controller default applies).</summary>
public sealed record IngressSettings(
    long? ProxyBodySizeBytes = null,
    int? ReadTimeoutSeconds = null,
    int? SendTimeoutSeconds = null,
    int? ConnectTimeoutSeconds = null,
    bool? ProxyBufferingOff = null,
    bool WebSocketServices = false,
    bool? ProxyRequestBufferingOff = null);

/// <summary>
/// One alias on an old host: requests whose path starts with <paramref name="PathPrefix"/> go to
/// <paramref name="Target"/> (the prefix is replaced), <c>Host</c> header kept. <paramref name="Permanent"/>: outside
/// systems store this path, so the alias stays after the old services are shut down (design §10.2 step 7).
/// <paramref name="Step"/>: the rollout step that applies it (<c>docs/rollout.md</c>): <c>3c</c> for the heartbeat ping
/// paths and every rule of the monitor host (they move with the heartbeat checker), <c>3b</c> for the rest. Until 3c, a
/// <c>3c</c> rule's path keeps the host's old backend.
/// </summary>
public sealed record AliasRule(string Host, string PathPrefix, string Target, bool WebSocket, bool Permanent = false, string Step = "3b");
