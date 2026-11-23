/** What older editors saved on a Data Action node: the project slug and the gateway URL. The server reads neither. */
const LEGACY_KEYS = ["projectShortKey", "apiBaseUrl"] as const;

type NodeLike = { type?: unknown; parameters?: Record<string, unknown> | null };

/** True when a stored Data Action node still carries `projectShortKey` or `apiBaseUrl`. */
export const hasLegacyDataActionKeys = (node: NodeLike): boolean =>
  node.type === "dataAction" && !!node.parameters && LEGACY_KEYS.some((key) => key in node.parameters!);

/**
 * Drops `projectShortKey` and `apiBaseUrl` from a Data Action node, so they are not saved or exported again.
 * Pure: any other node, or a Data Action node without them, comes back unchanged (the same object).
 */
export const stripDataActionLegacyKeys = <T extends NodeLike>(node: T): T => {
  if (!hasLegacyDataActionKeys(node)) return node;

  const { projectShortKey: _slug, apiBaseUrl: _url, ...rest } = node.parameters!;
  return { ...node, parameters: rest };
};
