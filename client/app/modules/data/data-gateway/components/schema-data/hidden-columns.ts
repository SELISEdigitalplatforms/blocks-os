/** The record without the keys the query needed but the user's projection left out (a forced `ItemId`). */
export function withoutHidden(
  item: Record<string, unknown>,
  hidden?: ReadonlySet<string>,
): Record<string, unknown> {
  if (!hidden || hidden.size === 0) return item;
  return Object.fromEntries(Object.entries(item).filter(([key]) => !hidden.has(key)));
}
