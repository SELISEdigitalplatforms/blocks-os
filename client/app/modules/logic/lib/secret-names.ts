/**
 * Ids of the variables whose name is shared with at least one other variable (compared
 * case-insensitively, ignoring surrounding spaces). Pickers show the id beside these names only,
 * so two same-named variables can be told apart while unique names stay uncluttered.
 */
export const duplicateNameIds = (variables: { id: string; name: string }[]): Set<string> => {
  const byName = new Map<string, string[]>();
  for (const variable of variables) {
    const key = variable.name.trim().toLowerCase();
    byName.set(key, [...(byName.get(key) ?? []), variable.id]);
  }
  return new Set([...byName.values()].filter((ids) => ids.length > 1).flat());
};

const SHORT_ID_LENGTH = 8;

/** A variable id cut down to fit beside its name; the full id belongs in a `title`. */
export const shortId = (id: string) =>
  id.length > SHORT_ID_LENGTH ? `${id.slice(0, SHORT_ID_LENGTH)}…` : id;
