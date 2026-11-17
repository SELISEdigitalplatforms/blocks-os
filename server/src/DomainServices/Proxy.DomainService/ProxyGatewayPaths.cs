namespace Proxy.DomainService
{
    /// <summary>
    /// Where the proxy gateway is served (design §7.1: logic's <c>~/api/proxy/gateway/{slug}/{**path}</c> is
    /// <c>/api/logic/proxy/gateway/...</c> in the merged Api), and the path text callers see.
    /// </summary>
    public static class ProxyGatewayPaths
    {
        /// <summary>
        /// The served path: what a client call's request path starts with once the legacy rewrite has run, and so what
        /// every execution row records, whether the call came from a client, a workflow step or the console's test.
        /// </summary>
        public const string Prefix = "/api/logic/proxy/gateway";

        /// <summary>
        /// The client-facing route in text returned to callers (the proxy's <c>path</c> in its details, error bodies):
        /// unchanged, so response bodies do not change. It still works: on the os host through the legacy rewrite, on
        /// the old logic host through its alias.
        /// </summary>
        public const string CallerPrefix = "/api/proxy/gateway";

        /// <summary>The recorded request path of a call to <paramref name="slug"/> with the captured <paramref name="pathSuffix"/>.</summary>
        public static string RequestPath(string slug, string? pathSuffix) =>
            string.IsNullOrEmpty(pathSuffix)
                ? $"{Prefix}/{slug}"
                : $"{Prefix}/{slug}/{pathSuffix.TrimStart('/')}";
    }
}
