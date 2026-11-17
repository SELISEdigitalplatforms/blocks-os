namespace AliasTable;

/// <summary>One endpoint of the parity snapshot (<c>server/tests/Api.Tests/Parity/snapshot/&lt;area&gt;.json</c>).</summary>
public sealed record SnapshotEndpoint(string Area, string Method, string Template, bool Anonymous);

/// <summary>One path rule of an old host's ingress. <paramref name="Path"/> is a prefix, as in a Kubernetes Ingress.</summary>
public sealed record IngressPath(string Path, bool WebSocket = false);

/// <summary>
/// An old Api host's ingress. <paramref name="Area"/> is the area the old service became (os, data, logic,
/// localization, monitor; the mailbox host is logic). <paramref name="Settings"/> are the nginx limits found on its
/// ingress.
/// </summary>
public sealed record IngressDefinition(string Host, string Area, IReadOnlyList<IngressPath> Paths, IngressSettings? Settings = null);

/// <summary>Limits an ingress sets; null means the ingress does not set it (the controller default applies).</summary>
public sealed record IngressSettings(
    long? ProxyBodySizeBytes = null,
    int? ReadTimeoutSeconds = null,
    int? SendTimeoutSeconds = null,
    int? ConnectTimeoutSeconds = null,
    bool? ProxyBufferingOff = null,
    bool WebSocketServices = false);

/// <summary>
/// One alias on an old host: requests whose path starts with <paramref name="PathPrefix"/> go to
/// <paramref name="Target"/> (the prefix is replaced), <c>Host</c> header kept. <paramref name="Permanent"/>: outside
/// systems store this path, so the alias stays after the old services are shut down (design §10.2 step 7).
/// </summary>
public sealed record AliasRule(string Host, string PathPrefix, string Target, bool WebSocket, bool Permanent = false);
