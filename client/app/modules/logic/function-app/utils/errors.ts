/** What a refused Function App call says: HTTP status, the stable code and the safe message (`{ code, message }`). */
export interface IFunctionAppErrorInfo {
  status: number | null;
  code: string | null;
  message: string | null;
  /** Commit refused with merge conflicts: the paths that now hold conflict markers. */
  conflicts: string[] | null;
}

const text = (value: unknown) => (typeof value === "string" && value ? value : null);

export const errorInfo = (error: unknown): IFunctionAppErrorInfo => {
  const shape = (error ?? {}) as { status?: unknown; errors?: unknown; message?: unknown };
  const errors = (shape.errors && typeof shape.errors === "object" ? shape.errors : {}) as Record<string, unknown>;
  const conflicts = Array.isArray(errors.conflicts)
    ? errors.conflicts.filter((item): item is string => typeof item === "string")
    : null;
  return {
    status: typeof shape.status === "number" ? shape.status : null,
    code: text(errors.code),
    message: text(errors.message) ?? text(errors.general) ?? text(shape.message),
    conflicts: errors.committed === false && conflicts ? conflicts : null,
  };
};

/** A save, delete or restore refused because the working copy changed since it was loaded (409 FN_CONFLICT). */
export const isStaleVersion = (error: unknown) => {
  const info = errorInfo(error);
  return info.status === 409 && info.conflicts === null && info.code !== "FN_MERGE_CONFLICT";
};
