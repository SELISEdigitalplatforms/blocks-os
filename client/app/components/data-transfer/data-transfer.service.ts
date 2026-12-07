/** The `{ code, values }` body of a refused request (the HTTP client keeps it as `error.errors`). */
export const transferErrorBody = (
  error: unknown,
): { code: string; values?: Record<string, unknown> } | null => {
  const body = (error as { errors?: { code?: unknown; values?: unknown } } | null)?.errors;
  if (typeof body?.code !== "string") return null;
  const values =
    body.values && typeof body.values === "object"
      ? (body.values as Record<string, unknown>)
      : undefined;
  return { code: body.code, values };
};
